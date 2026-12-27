using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Durable provenance for private native Sync outputs. Records survive removal
// of the native job/item. This store does not grant access: the caller must
// also validate the current authenticated owner, source and generation.
internal sealed class PersonalYouTubeSyncLedger
{
    internal sealed record Identity(Guid Owner, Guid Collection, Guid Generation,
        long SourceId, Guid SourceGuid, long JobId, long JobItemId, string Target, string Profile,
        string SourcePath, long SourceLength, string SourceSha256);
    internal sealed record Output(string Path, long Length, string Sha256, bool Original);
    internal sealed record Entry(Identity Identity, string Directory, string State, Output[] Outputs, string? CleanupPath = null, string? DirectoryToken = null, string? DirectoryIdentity = null);
    private const string OwnershipFile = ".private-youtube-sync-owner";
    private sealed record Document(int Version, Entry[] Entries);
    private static readonly ConcurrentDictionary<string, object> Gates = new(Comparer);
    private static long _windowsReplaceRetries, _windowsReplaceTimeouts;
    internal static long WindowsReplaceRetries => Interlocked.Read(ref _windowsReplaceRetries);
    internal static long WindowsReplaceTimeouts => Interlocked.Read(ref _windowsReplaceTimeouts);
    private static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private readonly string _root, _path, _marker, _syncRoot;
    private readonly object _gate;
    internal PersonalYouTubeSyncLedger(string directory, string syncRoot)
    {
        _root = Path.GetFullPath(directory); _syncRoot = Path.GetFullPath(syncRoot);
        _path = Path.Combine(_root, "sync-provenance.json"); _marker = _path + ".required";
        _gate = Gates.GetOrAdd(_path, _ => new());
    }
    private static bool HashValid(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    // Cleanup of a quarantined job must not hold the provenance document
    // while reading all its files. Serialize retries for the same job only.
    private static readonly object[] CleanupGates = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    private string ItemDirectory(Identity identity) => Path.Combine(_syncRoot,
        identity.JobId.ToString(CultureInfo.InvariantCulture), identity.JobItemId.ToString(CultureInfo.InvariantCulture));
    private static bool Inside(string root, string path) => Path.GetFullPath(path).StartsWith(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, Comparison);
    // Check all existing ancestors, including the configured root itself.
    internal static void NoLinks(string path)
    {
        for (var cursor = Path.GetFullPath(path); !string.IsNullOrEmpty(cursor); cursor = Path.GetDirectoryName(cursor))
        {
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked Sync location.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    private void Validate(Entry entry)
    {
        var id = entry.Identity;
        if (id == null || id.Owner == Guid.Empty || id.Collection == Guid.Empty || id.Generation == Guid.Empty
            || id.SourceId <= 0 || id.SourceGuid == Guid.Empty || id.JobId <= 0 || id.JobItemId <= 0
            || string.IsNullOrWhiteSpace(id.Target) || string.IsNullOrWhiteSpace(id.Profile)
            || !Path.IsPathFullyQualified(id.SourcePath) || id.SourceLength < 0 || !HashValid(id.SourceSha256)
            || !Comparer.Equals(entry.Directory, ItemDirectory(id))
            || entry.State is not ("Preparing" or "Ready" or "Revoked" or "Purging" or "Purged") || entry.Outputs == null
            || entry.DirectoryToken is not { Length: 32 } || !entry.DirectoryToken.All(Uri.IsHexDigit)
            || entry.DirectoryIdentity != null && !PersonalYouTubeDirectoryIdentity.Valid(entry.DirectoryIdentity)
            || entry.Outputs.Length > 0 && entry.DirectoryIdentity == null
            || entry.CleanupPath != null && (!Inside(_syncRoot, entry.CleanupPath)
                || !Comparer.Equals(Path.GetDirectoryName(entry.CleanupPath), _syncRoot)
                || !Path.GetFileName(entry.CleanupPath).StartsWith($".private-{id.JobId}-{id.JobItemId}-", StringComparison.Ordinal))
            || entry.State == "Purging" && entry.CleanupPath == null
            || entry.Outputs.Any(output => output == null || output.Length < 0 || !HashValid(output.Sha256)
                || !Path.IsPathFullyQualified(output.Path)
                || (output.Original ? !Comparer.Equals(output.Path, id.SourcePath)
                    || output.Length != id.SourceLength || output.Sha256 != id.SourceSha256 : !Inside(entry.Directory, output.Path)))
            || entry.Outputs.Select(output => output.Path).Distinct(Comparer).Count() != entry.Outputs.Length
            || entry.State == "Ready" && entry.Outputs.Length == 0)
            throw new InvalidDataException("Invalid Sync provenance.");
    }
    private Document Load()
    {
        NoLinks(_path); NoLinks(_marker);
        if (!File.Exists(_path))
        {
            if (File.Exists(_marker)) throw new InvalidDataException("Required Sync provenance missing.");
            return new(1, Array.Empty<Entry>());
        }
        if (!File.Exists(_marker)) throw new InvalidDataException("Sync provenance marker missing.");
        var bytes = File.ReadAllBytes(_path);
        if (File.ReadAllText(_marker) != Convert.ToHexString(SHA256.HashData(bytes)))
            throw new InvalidDataException("Sync provenance integrity mismatch.");
        Document document;
        try { document = JsonSerializer.Deserialize<Document>(bytes) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid Sync provenance document."); }
        if (document.Version != 1 || document.Entries == null || document.Entries.Any(entry => entry == null || entry.Identity == null))
            throw new InvalidDataException("Invalid Sync provenance identities.");
        foreach (var entry in document.Entries) Validate(entry);
        if (document.Entries.Select(entry => entry.Identity.JobItemId).Distinct().Count() != document.Entries.Length)
            throw new InvalidDataException("Duplicate Sync provenance identities.");
        return document;
    }
    private void Save(Document document)
    {
        NoLinks(_root); Directory.CreateDirectory(_root); NoLinks(_root);
        if (!File.Exists(_marker)) DurableWrite(_marker, new byte[] { 1 });
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        Replace(_path, bytes); Replace(_marker, System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(bytes))));
    }
    private static void DurableWrite(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes); file.Flush(true);
    }
    private static void Replace(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            DurableWrite(temporary, bytes);
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                NoLinks(path); NoLinks(temporary);
                try { File.Move(temporary, path, true); break; }
                catch (Exception error) when (OperatingSystem.IsWindows()
                    && error is IOException or UnauthorizedAccessException
                    && (error.HResult & 0xffff) is 5 or 32 or 33
                    && File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) == 0)
                {
                    // Windows can report ACCESS_DENIED as well as a sharing
                    // violation when a short read handle denies replacement.
                    // Keep the verified temporary and retry the same rename;
                    // never delete the destination or relax file permissions.
                    if (waited.Elapsed >= TimeSpan.FromSeconds(1))
                    { Interlocked.Increment(ref _windowsReplaceTimeouts); throw; }
                    Interlocked.Increment(ref _windowsReplaceRetries);
                    Thread.Sleep(10);
                }
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal Entry[] Read() { using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries; }
    internal Entry? Find(long jobItemId) => Read().SingleOrDefault(entry => entry.Identity.JobItemId == jobItemId);
    // Commit intent before any native conversion or file creation. Historical
    // identities are never rebound, even after cleanup and native DB deletion.
    internal Entry Begin(Identity identity, CancellationToken token = default)
    {
        var entry = new Entry(identity, ItemDirectory(identity), "Preparing", Array.Empty<Output>(), DirectoryToken: Guid.NewGuid().ToString("N"));
        Validate(entry);
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate, token))
        {
            var document = Load();
            var prior = document.Entries.SingleOrDefault(value => value.Identity.JobItemId == identity.JobItemId);
            if (prior != null)
            {
                if (prior.Identity != identity || prior.State is "Revoked" or "Purging" or "Purged")
                    throw new InvalidDataException("Historical Sync identity conflict.");
                if (!OwnsDirectory(prior, prior.Directory)) throw new InvalidDataException("Sync directory ownership changed.");
                return prior;
            }
            NoLinks(entry.Directory);
            if (Directory.Exists(entry.Directory) && Directory.EnumerateFileSystemEntries(entry.Directory).Any())
                throw new InvalidDataException("Unowned pre-existing Sync output.");
            Save(document with { Entries = document.Entries.Append(entry).ToArray() });
            Directory.CreateDirectory(entry.Directory); NoLinks(entry.Directory);
            var directoryIdentity = PersonalYouTubeDirectoryIdentity.Read(entry.Directory);
            if (Directory.EnumerateFileSystemEntries(entry.Directory).Any()) throw new InvalidDataException("Unowned Sync directory content appeared.");
            DurableWrite(Path.Combine(entry.Directory, OwnershipFile), System.Text.Encoding.ASCII.GetBytes(entry.DirectoryToken!));
            if (PersonalYouTubeDirectoryIdentity.Read(entry.Directory) != directoryIdentity) throw new InvalidDataException("Sync directory changed during creation.");
            entry = entry with { DirectoryIdentity = directoryIdentity };
            // The intent precedes directory creation. Bind its concrete object
            // durably before returning control to any native/private producer.
            Save(document with { Entries = document.Entries.Append(entry).ToArray() });
            return entry;
        }
    }
    private static bool OwnsDirectory(Entry entry, string path)
    {
        if (entry.DirectoryIdentity == null || PersonalYouTubeDirectoryIdentity.Read(path) != entry.DirectoryIdentity) return false;
        var marker = Path.Combine(path, OwnershipFile); NoLinks(marker);
        if (!File.Exists(marker)) return false;
        using var file = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != 32) return false;
        using var reader = new StreamReader(file, System.Text.Encoding.ASCII);
        return string.Equals(reader.ReadToEnd(), entry.DirectoryToken, StringComparison.Ordinal)
            && PersonalYouTubeDirectoryIdentity.Read(path) == entry.DirectoryIdentity;
    }
    internal Entry Attest(long jobItemId, IEnumerable<(string Path, bool Original)> paths, CancellationToken token = default)
    {
        Entry Preparing()
        {
            using var admission = PersonalYouTubeTransferLease.EnterMonitor(_gate, token);
            var entry = Load().Entries.Single(value => value.Identity.JobItemId == jobItemId);
            if (entry.State != "Preparing") throw new InvalidDataException("Sync output is not awaiting attestation.");
            if (!OwnsDirectory(entry, entry.Directory)) throw new InvalidDataException("Sync directory ownership changed.");
            return entry;
        }
        var current = Preparing();
        var budget = new PersonalYouTubeTransferLease.MediaBudget(token);
        var outputs = new List<Output>();
        foreach (var value in paths)
        {
            budget.Check();
            var path = Path.GetFullPath(value.Path);
            if (value.Original ? !Comparer.Equals(path, current.Identity.SourcePath) : !Inside(current.Directory, path))
                throw new InvalidDataException("Unexpected Sync output path.");
            NoLinks(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            outputs.Add(new(path, file.Length, budget.Digest(file), value.Original));
        }
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate, token))
        {
            var document = Load(); var entry = document.Entries.Single(value => value.Identity.JobItemId == jobItemId);
            if (!SameEntry(current, entry) || !OwnsDirectory(entry, entry.Directory))
                throw new InvalidDataException("Sync output changed during attestation.");
            budget.Check();
            var next = entry with { State = "Ready", Outputs = outputs.ToArray() }; Validate(next);
            Save(document with { Entries = document.Entries.Select(value => value == entry ? next : value).ToArray() });
            return next;
        }
    }
    private static bool SameEntry(Entry a, Entry b)
        => a with { Outputs = b.Outputs } == b && a.Outputs.SequenceEqual(b.Outputs);
    internal void Revoke(Func<Identity, bool> predicate)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load();
            Save(document with { Entries = document.Entries.Select(entry => entry.State is not ("Purged" or "Purging") && predicate(entry.Identity)
                ? entry with { State = "Revoked" } : entry).ToArray() });
        }
    }
    // Native writers must be cancelled/joined before cleanup. No native DB
    // lookup is needed here; an intent owns exactly its recorded job-item dir.
    // Preflight the entire subtree so a nested link cannot cause partial purge.
    internal bool Purge(long jobItemId)
    {
        using var cleanup = PersonalYouTubeTransferLease.EnterMonitor(CleanupGates[(int)(jobItemId & 63)]);
        Entry entry;
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load(); entry = document.Entries.Single(value => value.Identity.JobItemId == jobItemId);
            if (entry.State == "Purged") return true;
            if (entry.State is not ("Revoked" or "Purging")) throw new InvalidOperationException("Revoke before Sync cleanup.");
            NoLinks(entry.Directory);
            if (Directory.Exists(entry.Directory) && !OwnsDirectory(entry, entry.Directory)) return false;
            if (entry.State == "Revoked")
            {
                var next = entry with { State = "Purging", CleanupPath = Path.Combine(_syncRoot,
                    $".private-{entry.Identity.JobId}-{entry.Identity.JobItemId}-{Guid.NewGuid():N}") };
                document = document with { Entries = document.Entries.Select(value => value == entry ? next : value).ToArray() };
                // Persist the quarantine location before rename, so a process
                // crash cannot orphan the moved directory outside the journal.
                Save(document); entry = next;
            }
        }
        var budget = new PersonalYouTubeTransferLease.MediaBudget(CancellationToken.None);
        {
            var cleanupPath = entry.CleanupPath!; NoLinks(cleanupPath);
            if (Directory.Exists(entry.Directory))
            {
                if (Directory.Exists(cleanupPath)) return false; // A native writer recreated its old directory.
                Directory.Move(entry.Directory, cleanupPath);
            }
            NoLinks(cleanupPath);
            if (Directory.Exists(cleanupPath))
            {
                if (!OwnsDirectory(entry, cleanupPath)) return false;
                var files = new List<string>(); var directories = new List<string>();
                void Inspect(string directory)
                {
                    NoLinks(directory);
                    foreach (var child in Directory.EnumerateFileSystemEntries(directory))
                    {
                        budget.Check();
                        NoLinks(child);
                        if (!Inside(cleanupPath, child)) throw new InvalidDataException("Unexpected Sync cleanup location.");
                        if (Directory.Exists(child)) { Inspect(child); directories.Add(child); }
                        else files.Add(child);
                    }
                }
                Inspect(cleanupPath);
                // A completed job only owns its attested output set. An
                // unrelated file added later is preserved with the quarantine.
                if (entry.Outputs.Length > 0)
                {
                    var expected = entry.Outputs.Where(output => !output.Original).Select(output =>
                        Path.Combine(cleanupPath, Path.GetRelativePath(entry.Directory, output.Path))).ToHashSet(Comparer);
                    expected.Add(Path.Combine(cleanupPath, OwnershipFile));
                    if (files.Any(file => !expected.Contains(file))) return false;
                }
                // Do not remove an attested output replaced by different bytes.
                foreach (var output in entry.Outputs.Where(output => !output.Original))
                {
                    var quarantined = Path.Combine(cleanupPath, Path.GetRelativePath(entry.Directory, output.Path));
                    if (!File.Exists(quarantined)) continue;
                    using var file = new FileStream(quarantined, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (file.Length != output.Length || budget.Digest(file) != output.Sha256) return false;
                }
                foreach (var file in files) { NoLinks(file); File.Delete(file); }
                foreach (var directory in directories) { NoLinks(directory); Directory.Delete(directory); }
                NoLinks(cleanupPath); Directory.Delete(cleanupPath);
            }
        }
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load(); var recorded = document.Entries.Single(value => value.Identity.JobItemId == jobItemId);
            if (!SameEntry(entry, recorded) || Directory.Exists(entry.Directory) || Directory.Exists(entry.CleanupPath!)) return false;
            var purged = entry with { State = "Purged" };
            Save(document with { Entries = document.Entries.Select(value => value == recorded ? purged : value).ToArray() });
            return true;
        }
    }
    // Freeze checked bytes into an unlinked-on-close spool. Hashing a file and
    // then serving that mutable file would permit Linux in-place replacement.
    internal Stream OpenVerified(long jobItemId, string path, Func<Identity, bool> allowed)
    {
        var entry = Find(jobItemId) ?? throw new InvalidDataException("Unknown Sync provenance.");
        var output = entry.Outputs.SingleOrDefault(value => Comparer.Equals(value.Path, Path.GetFullPath(path)));
        bool Current() => Find(jobItemId) is { State: "Ready" } current && current.Identity == entry.Identity
            && OwnsDirectory(current, current.Directory) && allowed(entry.Identity);
        if (entry.State != "Ready" || output == null || !Current()) throw new UnauthorizedAccessException("Sync output unavailable.");
        NoLinks(output.Path);
        var spoolRoot = Path.Combine(_root, "sync-readers"); NoLinks(spoolRoot); Directory.CreateDirectory(spoolRoot); NoLinks(spoolRoot);
        var spool = new FileStream(Path.Combine(spoolRoot, Guid.NewGuid().ToString("N")), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        try
        {
            // POSIX keeps the open descriptor valid after unlink. Remove its
            // name before writing private bytes so SIGKILL cannot leave a spool.
            // Windows DeleteOnClose is enforced by the kernel for the handle.
            if (!OperatingSystem.IsWindows()) File.Delete(spool.Name);
            using (var source = new FileStream(output.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                if (source.Length != output.Length) throw new InvalidDataException("Sync output length changed.");
                var buffer = new byte[65536]; int count; long total = 0;
                while ((count = source.Read(buffer)) > 0)
                {
                    if (!Current()) throw new UnauthorizedAccessException("Sync output revoked.");
                    total = checked(total + count);
                    if (total > output.Length) throw new InvalidDataException("Sync output grew.");
                    hash.AppendData(buffer, 0, count); spool.Write(buffer, 0, count);
                }
                if (total != output.Length || Convert.ToHexString(hash.GetHashAndReset()) != output.Sha256)
                    throw new InvalidDataException("Sync output content changed.");
            }
            if (!Current()) throw new UnauthorizedAccessException("Sync output revoked.");
            spool.Position = 0; return new RevocableStream(spool, Current);
        }
        catch { spool.Dispose(); throw; }
    }
    private sealed class RevocableStream : Stream
    {
        private readonly Stream _inner; private readonly Func<bool> _allowed;
        internal RevocableStream(Stream inner, Func<bool> allowed) { _inner = inner; _allowed = allowed; }
        private void Check() { if (!_allowed()) throw new UnauthorizedAccessException("Sync output revoked."); }
        public override int Read(byte[] buffer, int offset, int count) { Check(); return _inner.Read(buffer, offset, Math.Min(count, 65536)); }
        public override int Read(Span<byte> buffer) { Check(); return _inner.Read(buffer[..Math.Min(buffer.Length, 65536)]); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        { Check(); return _inner.ReadAsync(buffer[..Math.Min(buffer.Length, 65536)], token); }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
            => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set { Check(); _inner.Position = value; } }
        public override long Seek(long offset, SeekOrigin origin) { Check(); return _inner.Seek(offset, origin); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
