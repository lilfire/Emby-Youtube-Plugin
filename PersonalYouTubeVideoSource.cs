using System.Collections.Concurrent;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

// The publisher's attestation is the trust anchor, never a digest first
// established by a download request. Native static factories read an immutable
// checked object, with current owner/source authority checked for every block.
internal static class PersonalYouTubeVideoSource
{
    private sealed class Root
    {
        internal readonly PersonalYouTubeSyncLedger Ledger;
        internal readonly PersonalYouTubeSourceAttestations Originals;
        internal long Sequence;
        internal string CleanupFailure = "";
        internal Root(string directory)
        {
            Originals = new(directory);
            Ledger = new(Path.Combine(directory, "video-provenance"),
                Path.Combine(new PersonalYouTubePublicationJournal(directory).InternalCacheRoots()[1], "static-video"));
            var old = Ledger.Read();
            Sequence = old.Select(entry => entry.Identity.JobItemId).DefaultIfEmpty().Max();
            Ledger.Revoke(_ => true);
            foreach (var entry in Ledger.Read().Where(entry => entry.State != "Purged")) Ledger.Purge(entry.Identity.JobItemId);
        }
    }
    private static readonly ConcurrentDictionary<string, Lazy<Root>> Roots = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static PersonalYouTubeStaticSourceGate.IFileSnapshot Freeze(string directory, Guid owner, long sourceId, string path,
        Func<bool> allowed, CancellationToken cancel, IRequest request)
    {
        cancel.ThrowIfCancellationRequested();
        var root = Roots.GetOrAdd(Path.GetFullPath(directory), key => new Lazy<Root>(() => new(key))).Value;
        var proof = root.Originals.Find(sourceId) ?? throw new InvalidDataException("Published original attestation missing.");
        bool Current()
        {
            cancel.ThrowIfCancellationRequested();
            return allowed() && proof.Owner == owner && SamePath(path, proof.Path) && root.Originals.Find(sourceId) == proof;
        }
        if (!Current()) throw new UnauthorizedAccessException("Original source unavailable.");
        var id = Interlocked.Increment(ref root.Sequence);
        var identity = new PersonalYouTubeSyncLedger.Identity(owner, proof.Collection, proof.Generation,
            sourceId, proof.SourceGuid, id, id, owner.ToString("N"), "NativeStaticVideo",
            proof.Path, proof.Length, proof.Sha256);
        var entry = root.Ledger.Begin(identity, cancel);
        PersonalYouTubeSyncInput? frozen = null;
        try
        {
            frozen = PersonalYouTubeSyncInput.Create(proof.Path, proof.Length, proof.Sha256,
                Path.Combine(entry.Directory, ".private-inputs"), Current, cancel);
            var outputs = new List<(string Path, bool Original)> { (proof.Path, true) };
            if (OperatingSystem.IsWindows()) outputs.Add((frozen.NativePath, false));
            root.Ledger.Attest(id, outputs, cancel);
            if (!Current()) throw new UnauthorizedAccessException("Original source revoked.");
            var bound = new Bound(frozen, root, id, proof.Length, identity,
                Current,
                () => { try { PersonalYouTubeItemListGate.DiscardPrivateResult(null, request.Response); } catch { } });
            frozen = null;
            return bound;
        }
        catch
        {
            frozen?.Dispose();
            Cleanup(root, id);
            throw;
        }
    }
    private static bool Cleanup(Root root, long id)
    {
        try { root.Ledger.Revoke(identity => identity.JobItemId == id); var purged = root.Ledger.Purge(id); root.CleanupFailure = purged ? "" : "PendingCleanup"; return purged; }
        catch (Exception error) { root.CleanupFailure = error.GetType().Name; return false; }
    }
    private sealed class Bound : PersonalYouTubeStaticSourceGate.IFileSnapshot
    {
        private readonly PersonalYouTubeSyncInput _input;
        private readonly Root _root;
        private readonly long _id;
        private readonly PersonalYouTubeSyncLedger.Identity _identity;
        private readonly Func<bool> _current;
        private readonly Action _denied;
        private readonly object _gate = new();
        private readonly HashSet<Stream> _readers = new();
        private volatile bool _closed, _purged;
        public string NativePath { get; }
        public long Length { get; }
        public Guid CacheKey { get; }
        internal Bound(PersonalYouTubeSyncInput input, Root root, long id, long length,
            PersonalYouTubeSyncLedger.Identity identity, Func<bool> current, Action denied)
        {
            _input = input; _root = root; _id = id; Length = length; _identity = identity; _current = current; _denied = denied;
            NativePath = input.NativePath;
            var key = System.Text.Encoding.UTF8.GetBytes(string.Join("|", identity.Owner, identity.Collection, identity.Generation,
                identity.SourceId, identity.SourceGuid, identity.SourceSha256));
            CacheKey = new Guid(System.Security.Cryptography.SHA256.HashData(key).AsSpan(0, 16));
        }
        public bool MetadataCurrent() => _current() && (_purged
            || _root.Ledger.Find(_id) is { State: "Ready" } entry && entry.Identity == _identity);
        private bool ReadCurrent() => !_closed && MetadataCurrent();
        public Task<StreamHandler> Open(long offset, long count, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (PersonalYouTubeTransferLease.EnterMonitor(_gate, cancel))
            {
                if (!ReadCurrent() || offset < 0 || offset > Length) throw new ResourceNotFoundException("Media source not found.");
                var stream = _input.OpenRead(cancel);
                try
                {
                    if (stream.Length != Length) throw new InvalidDataException("Frozen source length changed.");
                    stream.Position = offset;
                    var size = count > 0 ? Math.Min(count, Length - offset) : Length - offset;
                    var reader = new Reader(stream, _root, _id, size, ReadCurrent, _denied, () => ReleaseReader(stream));
                    _readers.Add(stream);
                    return Task.FromResult(new StreamHandler { Stream = reader, Length = size, TotalLength = Length });
                }
                catch { stream.Dispose(); throw; }
            }
        }
        private void ReleaseReader(Stream stream)
        {
            lock (_gate)
            {
                if (_readers.Remove(stream) && _closed && _readers.Count == 0) _purged = Cleanup(_root, _id);
            }
        }
        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                // Native known-length writers do not consistently dispose
                // every factory-opened handler. The completed/denied writer
                // owns the end of this snapshot and all its read handles.
                try { foreach (var stream in _readers) stream.Dispose(); _readers.Clear(); }
                finally { try { _input.Dispose(); } finally { _purged = Cleanup(_root, _id); } }
            }
        }
    }
    private sealed class Reader : Stream
    {
        private readonly Stream _stream;
        private readonly Root _root;
        private readonly long _id, _length;
        private readonly Func<bool> _allowed;
        private readonly Action _denied;
        private readonly Action _release;
        private long _position;
        private int _disposed;
        internal Reader(Stream stream, Root root, long id, long length, Func<bool> allowed, Action denied, Action release)
        { _stream = stream; _root = root; _id = id; _length = length; _allowed = allowed; _denied = denied; _release = release; }
        private void Check()
        {
            try
            {
                if (Volatile.Read(ref _disposed) != 0 || !_allowed()) throw new ResourceNotFoundException("Media source not found.");
            }
            catch
            {
                _denied();
                throw new ResourceNotFoundException("Media source not found.");
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public override int Read(byte[] buffer, int offset, int count)
        {
            Check();
            var read = _stream.Read(buffer, offset, (int)Math.Min(65536, Math.Min(count, _length - _position)));
            Check(); _position += read; return read;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check();
            var read = await _stream.ReadAsync(buffer[..(int)Math.Min(65536, Math.Min(buffer.Length, _length - _position))], cancellationToken).ConfigureAwait(false);
            Check(); _position += read; return read;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { _stream.Dispose(); }
                finally { _release(); }
            }
            base.Dispose(disposing);
        }
    }
}
