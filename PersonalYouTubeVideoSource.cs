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

    internal static Task<StreamHandler> Open(string directory, Guid owner, long sourceId, string path,
        long offset, long count, Func<bool> allowed, CancellationToken cancel, IRequest request)
    {
        cancel.ThrowIfCancellationRequested();
        var root = Roots.GetOrAdd(Path.GetFullPath(directory), key => new Lazy<Root>(() => new(key))).Value;
        var proof = root.Originals.Find(sourceId) ?? throw new InvalidDataException("Published original attestation missing.");
        bool Current()
        {
            cancel.ThrowIfCancellationRequested();
            return allowed() && proof.Owner == owner && SamePath(path, proof.Path) && root.Originals.Find(sourceId) == proof;
        }
        if (!Current() || offset < 0 || offset > proof.Length) throw new UnauthorizedAccessException("Original source unavailable.");
        var id = Interlocked.Increment(ref root.Sequence);
        var identity = new PersonalYouTubeSyncLedger.Identity(owner, proof.Collection, proof.Generation,
            sourceId, proof.SourceGuid, id, id, owner.ToString("N"), "NativeStaticVideo",
            proof.Path, proof.Length, proof.Sha256);
        var entry = root.Ledger.Begin(identity);
        PersonalYouTubeSyncInput? frozen = null;
        Stream? stream = null;
        try
        {
            frozen = PersonalYouTubeSyncInput.Create(proof.Path, proof.Length, proof.Sha256,
                Path.Combine(entry.Directory, ".private-inputs"), Current);
            var outputs = new List<(string Path, bool Original)> { (proof.Path, true) };
            if (OperatingSystem.IsWindows()) outputs.Add((frozen.NativePath, false));
            root.Ledger.Attest(id, outputs);
            if (!Current()) throw new UnauthorizedAccessException("Original source revoked.");
            stream = frozen.OpenRead(); stream.Position = offset;
            var size = count > 0 ? Math.Min(count, proof.Length - offset) : proof.Length - offset;
            var reader = new Reader(stream, frozen, root, id, size,
                () => Current() && root.Ledger.Find(id) is { State: "Ready" } current && current.Identity == identity,
                () => { try { PersonalYouTubeItemListGate.DiscardPrivateResult(null, request.Response); } catch { } });
            stream = null; frozen = null;
            return Task.FromResult(new StreamHandler { Stream = reader, Length = size, TotalLength = proof.Length });
        }
        catch
        {
            stream?.Dispose(); frozen?.Dispose();
            Cleanup(root, id);
            throw;
        }
    }
    private static void Cleanup(Root root, long id)
    {
        try { root.Ledger.Revoke(identity => identity.JobItemId == id); root.Ledger.Purge(id); root.CleanupFailure = ""; }
        catch (Exception error) { root.CleanupFailure = error.GetType().Name; }
    }
    private sealed class Reader : Stream
    {
        private readonly Stream _stream;
        private readonly PersonalYouTubeSyncInput _input;
        private readonly Root _root;
        private readonly long _id, _length;
        private readonly Func<bool> _allowed;
        private readonly Action _denied;
        private long _position;
        private int _disposed;
        internal Reader(Stream stream, PersonalYouTubeSyncInput input, Root root, long id, long length, Func<bool> allowed, Action denied)
        { _stream = stream; _input = input; _root = root; _id = id; _length = length; _allowed = allowed; _denied = denied; }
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
        public override int Read(byte[] buffer, int offset, int count)
        {
            Check();
            var read = _stream.Read(buffer, offset, (int)Math.Min(65536, Math.Min(count, _length - _position)));
            Check(); _position += read; return read;
        }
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
                try { _stream.Dispose(); _input.Dispose(); }
                finally { Cleanup(_root, _id); }
            }
            base.Dispose(disposing);
        }
    }
}
