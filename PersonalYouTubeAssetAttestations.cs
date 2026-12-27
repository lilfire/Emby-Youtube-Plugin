using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Content attestations for private derived assets (resized images, extracted or
// converted subtitles). An attestation is written only right after the native
// producer created the file inside an authorized private request. A cache hit
// is used only when its bytes still match; anything else is regenerated. The
// records also identify which physical cache files an owner/generation owns.
internal sealed class PersonalYouTubeAssetAttestations
{
    internal sealed record Entry(string Path, string Kind, string Root, Guid Owner, Guid Generation, long ItemId,
        long Length, string Sha256, string SourcePath, long SourceLength, long SourceTicks, DateTimeOffset Created);
    private sealed class Document { public int Version { get; set; } = 1; public List<Entry> Entries { get; set; } = new(); }
    internal const long MaxAssetBytes = 64L * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, object> Gates = new(Comparer);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Productions = new(Comparer);
    private static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private readonly string _path;
    private readonly object _gate;
    internal PersonalYouTubeAssetAttestations(string directory)
    {
        var root = System.IO.Path.GetFullPath(directory);
        _path = System.IO.Path.Combine(root, "asset-attestations.json");
        _gate = Gates.GetOrAdd(root, _ => new object());
    }
    private Document Load()
    {
        if (!File.Exists(_path)) return new();
        try { return JsonSerializer.Deserialize<Document>(File.ReadAllText(_path)) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid asset attestation store."); }
    }
    private void Save(Document document)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(JsonSerializer.SerializeToUtf8Bytes(document)); file.Flush(true); }
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal Entry? Find(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries.LastOrDefault(entry => string.Equals(entry.Path, full, Comparison));
    }
    internal void Put(Entry entry)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load();
            document.Entries.RemoveAll(existing => string.Equals(existing.Path, entry.Path, Comparison));
            document.Entries.Add(entry); Save(document);
        }
    }
    internal void Remove(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load();
            if (document.Entries.RemoveAll(entry => string.Equals(entry.Path, full, Comparison)) > 0) Save(document);
        }
    }
    internal sealed record PurgeResult(int Deleted, int Missing, int Replaced);
    // Delete only files this store attested for the owner, under the recorded
    // native cache root, and only while their bytes are still the attested ones.
    internal PurgeResult Purge(Guid owner, Func<Entry, bool> select)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var document = Load(); int deleted = 0, missing = 0, replaced = 0;
            foreach (var entry in document.Entries.Where(entry => entry.Owner == owner && select(entry)).ToArray())
            {
                if (Inside(entry.Root, entry.Path) && File.Exists(entry.Path)
                    && (File.GetAttributes(entry.Path) & FileAttributes.ReparsePoint) == 0)
                {
                    if (Matches(entry, entry.Path)) { File.Delete(entry.Path); deleted++; }
                    else replaced++;
                }
                else missing++;
                document.Entries.Remove(entry);
            }
            Save(document);
            return new(deleted, missing, replaced);
        }
    }
    internal static bool Inside(string root, string path)
    {
        var parent = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)) + System.IO.Path.DirectorySeparatorChar;
        return System.IO.Path.GetFullPath(path).StartsWith(parent, Comparison);
    }
    private static bool Matches(Entry entry, string path)
    {
        var info = new FileInfo(path);
        if (info.Length != entry.Length || info.Length > MaxAssetBytes) return false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return PersonalYouTubeAssetAttestations.Sha(stream) == entry.Sha256;
    }
    internal static string Sha(Stream stream) { using var sha = SHA256.Create(); return Convert.ToHexString(sha.ComputeHash(stream)); }
    internal static (long Length, long Ticks)? Fingerprint(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
    }
    // Serialize production of one cache path between private requests so a
    // concurrent request cannot remove or attest another request's output.
    internal static SemaphoreSlim Production(string path) => Productions.GetOrAdd(System.IO.Path.GetFullPath(path), _ => new SemaphoreSlim(1, 1));
}
