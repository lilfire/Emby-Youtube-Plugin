using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Original-content attestations written by Publisher before activation, using
// the digest produced by VideoBuffer. A later Sync operation may not establish
// trust merely by hashing whatever currently occupies a registered source path.
internal sealed class PersonalYouTubeSourceAttestations
{
    internal sealed record Entry(Guid Owner, Guid Collection, Guid Generation, long SourceId,
        Guid SourceGuid, string Path, long Length, string Sha256);
    private sealed record Document(int Version, Entry[] Entries);
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _root, _path, _marker; private readonly object _gate;
    private static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal PersonalYouTubeSourceAttestations(string directory)
    {
        _root = System.IO.Path.GetFullPath(directory);
        _path = System.IO.Path.Combine(_root, "original-content-attestations.json"); _marker = _path + ".required";
        _gate = Gates.GetOrAdd(_path, _ => new());
    }
    private void Validate(Entry entry)
    {
        if (entry == null || entry.Owner == Guid.Empty || entry.Collection == Guid.Empty || entry.Generation == Guid.Empty
            || entry.SourceId <= 0 || entry.SourceGuid == Guid.Empty || entry.Length <= 0 || entry.Sha256 is not { Length: 64 }
            || !entry.Sha256.All(Uri.IsHexDigit) || !System.IO.Path.IsPathFullyQualified(entry.Path))
            throw new InvalidDataException("Invalid original-content identity.");
        var expected = System.IO.Path.Combine(_root, "media", entry.Owner.ToString("N"),
            entry.Collection.ToString("N"), entry.Generation.ToString("N")) + System.IO.Path.DirectorySeparatorChar;
        if (!System.IO.Path.GetFullPath(entry.Path).StartsWith(expected, Comparison))
            throw new InvalidDataException("Invalid original-content location.");
    }
    private Document Load()
    {
        PersonalYouTubeSyncLedger.NoLinks(_path); PersonalYouTubeSyncLedger.NoLinks(_marker);
        if (!File.Exists(_path))
        {
            if (File.Exists(_marker)) throw new InvalidDataException("Required original-content attestations unavailable.");
            return new(1, Array.Empty<Entry>());
        }
        var bytes = File.ReadAllBytes(_path);
        if (!File.Exists(_marker) || File.ReadAllText(_marker) != Convert.ToHexString(SHA256.HashData(bytes)))
            throw new InvalidDataException("Original-content integrity mismatch.");
        Document document;
        try { document = JsonSerializer.Deserialize<Document>(bytes) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid original-content attestations."); }
        if (document.Version != 1 || document.Entries == null) throw new InvalidDataException("Invalid original-content version.");
        foreach (var entry in document.Entries) Validate(entry);
        if (document.Entries.Select(entry => entry.SourceId).Distinct().Count() != document.Entries.Length
            || document.Entries.Select(entry => entry.SourceGuid).Distinct().Count() != document.Entries.Length)
            throw new InvalidDataException("Conflicting original-content identities.");
        return document;
    }
    internal Entry? Find(long sourceId) { using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries.SingleOrDefault(entry => entry.SourceId == sourceId); }
    internal Entry? FindPath(string path)
    {
        var canonical = System.IO.Path.GetFullPath(path);
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries.SingleOrDefault(entry =>
            string.Equals(System.IO.Path.GetFullPath(entry.Path), canonical, Comparison));
    }
    internal void Register(IEnumerable<Entry> entries) => RegisterCancellable(entries, CancellationToken.None);
    internal void RegisterCancellable(IEnumerable<Entry> entries, CancellationToken token)
    {
        var additions = entries.ToArray();
        foreach (var entry in additions)
        {
            Validate(entry); PersonalYouTubeSyncLedger.NoLinks(entry.Path);
            using var input = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length != entry.Length || new PersonalYouTubeTransferLease.MediaBudget(token).Digest(input) != entry.Sha256)
                throw new InvalidDataException("Published original-content mismatch.");
        }
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate, token))
        {
            var document = Load(); var next = document.Entries.ToList();
            foreach (var entry in additions)
            {
                var prior = next.Where(value => value.SourceId == entry.SourceId || value.SourceGuid == entry.SourceGuid).ToArray();
                if (prior.Any(value => value != entry)) throw new InvalidDataException("Historical original-content conflict.");
                if (prior.Length == 0) next.Add(entry);
            }
            PersonalYouTubeSyncLedger.NoLinks(_root); Directory.CreateDirectory(_root);
            if (!File.Exists(_marker)) Write(_marker, new byte[] { 1 }, false);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next.ToArray()));
            Write(_path, bytes, true); Write(_marker, System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(bytes))), true);
        }
    }
    private static void Write(string path, byte[] bytes, bool replace)
    {
        var temporary = replace ? path + "." + Guid.NewGuid().ToString("N") + ".tmp" : path;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            if (replace) File.Move(temporary, path, true);
        }
        finally { if (replace && File.Exists(temporary)) File.Delete(temporary); }
    }
}
