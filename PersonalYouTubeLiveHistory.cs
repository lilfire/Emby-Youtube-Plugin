using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Classification only: remembering a native provider token or stream ID
// never grants access. Raw private references stay denied after restart,
// even when their native row and the in-memory consumer lease are gone.
internal sealed class PersonalYouTubeLiveHistory
{
    internal enum ReferenceKind { Open = 1, Live = 2 }
    internal sealed record Entry(ReferenceKind Kind, string Digest);
    private sealed record Document(int Version, Entry[] Entries);
    private static readonly ConcurrentDictionary<string, object> Gates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string _root, _path, _marker;
    private readonly object _gate;
    internal PersonalYouTubeLiveHistory(string directory)
    {
        _root = Path.GetFullPath(directory);
        _path = Path.Combine(_root, "live-reference-history.json");
        _marker = _path + ".required";
        _gate = Gates.GetOrAdd(_path, _ => new());
    }
    private static string Digest(ReferenceKind kind, string reference)
    {
        if (kind is not (ReferenceKind.Open or ReferenceKind.Live)
            || string.IsNullOrWhiteSpace(reference) || reference.Length > 16384)
            throw new InvalidDataException("Invalid live reference.");
        // Native registries/providers may compare IDs without case. Deny
        // equivalent historical spellings even if a particular provider is
        // more restrictive; casing can never revive a private reference.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((int)kind + "\0" + reference.ToUpperInvariant())));
    }
    private Document Load()
    {
        PersonalYouTubeSyncLedger.NoLinks(_path); PersonalYouTubeSyncLedger.NoLinks(_marker);
        if (!File.Exists(_path))
        {
            if (File.Exists(_marker)) throw new InvalidDataException("Required live history unavailable.");
            return new(1, Array.Empty<Entry>());
        }
        var bytes = File.ReadAllBytes(_path);
        if (!File.Exists(_marker) || File.ReadAllText(_marker) != Convert.ToHexString(SHA256.HashData(bytes)))
            throw new InvalidDataException("Live history integrity mismatch.");
        Document document;
        try { document = JsonSerializer.Deserialize<Document>(bytes) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid live history."); }
        if (document.Version != 1 || document.Entries == null || document.Entries.Any(entry => entry == null
            || entry.Kind is not (ReferenceKind.Open or ReferenceKind.Live)
            || entry.Digest is not { Length: 64 } || !entry.Digest.All(Uri.IsHexDigit))
            || document.Entries.Distinct().Count() != document.Entries.Length)
            throw new InvalidDataException("Invalid live history identities.");
        return document;
    }
    private static void DurableWrite(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes); file.Flush(true);
    }
    private static void Replace(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { DurableWrite(temporary, bytes); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal void Remember(ReferenceKind kind, string reference)
    {
        var entry = new Entry(kind, Digest(kind, reference));
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load();
            if (document.Entries.Contains(entry)) return;
            PersonalYouTubeSyncLedger.NoLinks(_root); Directory.CreateDirectory(_root);
            PersonalYouTubeSyncLedger.NoLinks(_root);
            // Commit the obligation before the first history file. An
            // interrupted write must never make remembered private IDs public.
            if (!File.Exists(_marker)) DurableWrite(_marker, new byte[] { 1 });
            var bytes = JsonSerializer.SerializeToUtf8Bytes(document with { Entries = document.Entries.Append(entry).ToArray() });
            Replace(_path, bytes);
            Replace(_marker, Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(bytes))));
        }
    }
    internal bool Contains(ReferenceKind kind, string reference)
    {
        var digest = Digest(kind, reference);
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries.Any(entry => entry.Kind == kind && entry.Digest == digest);
    }
    internal int Count { get { using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries.Length; } }
}
