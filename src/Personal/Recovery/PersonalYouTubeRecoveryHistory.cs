using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// This authority lives outside the Emby backup. Only the newest committed
// profile can grant access. A restored older revision is treated as deleted
// until the owner creates a new generation through the ordinary profile API.
internal sealed class PersonalYouTubeRecoveryHistory
{
    private sealed record Revision(Guid Owner, Guid Collection, Guid Generation, long Number, string State);
    private static readonly ConcurrentDictionary<string, PersonalYouTubeRecoveryHistory> Instances =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> Required = new(Instances.Comparer);
    private readonly string _directory;
    private readonly string _marker;
    private readonly string _externalMarker;

    private PersonalYouTubeRecoveryHistory(string root, string storage)
    {
        var identity = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
        _directory = Path.Combine(storage, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
        _marker = Path.Combine(root, "recovery-history.id");
        _externalMarker = Path.Combine(_directory, "installation.id");
    }

    internal static void Attach(string directory, string? storage = null)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        Required[root] = 1;
        storage ??= Environment.GetEnvironmentVariable("EMBY_YOUTUBE_HISTORY_ROOT");
        if (string.IsNullOrWhiteSpace(storage))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) throw new InvalidDataException("Personal recovery history location unavailable.");
            storage = Path.Combine(local, "Emby.YouTubePlugin", "recovery-history");
        }
        if (!Path.IsPathFullyQualified(storage)) throw new InvalidDataException("Absolute recovery history location required.");
        storage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storage));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var server = Path.GetDirectoryName(Path.GetDirectoryName(root)!)!;
        if (storage.Equals(server, comparison) || storage.StartsWith(server + Path.DirectorySeparatorChar, comparison))
            throw new InvalidDataException("Recovery history must be outside the server backup.");
        var history = new PersonalYouTubeRecoveryHistory(root, storage);
        PersonalYouTubeSyncLedger.NoLinks(root);
        PersonalYouTubeSyncLedger.NoLinks(history._directory);
        var writer = PersonalYouTubeStorage.For(root);
        writer.Attach();
        Directory.CreateDirectory(history._directory);
        PersonalYouTubeStorage.RestrictTree(history._directory);
        if (!File.Exists(history._marker) && !File.Exists(history._externalMarker))
        {
            // Enroll the validated profiles once, before the native gates
            // accept requests. A missing external copy cannot re-enroll them.
            var store = new PersonalYouTubeStore(root);
            foreach (var path in Directory.EnumerateFiles(root, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var owner)) continue;
                try { history.Record(store.ReadForEnrollment(owner)); }
                catch (InvalidDataException) { /* A damaged profile stays quarantined. */ }
            }
            var id = Guid.NewGuid().ToByteArray();
            Write(history._externalMarker, id);
            Write(history._marker, id);
        }
        else if (!File.Exists(history._marker) && File.Exists(history._externalMarker))
        {
            // A pre-upgrade backup has no local marker. Keep the existing
            // external authority and never import its restored profiles.
            Write(history._marker, File.ReadAllBytes(history._externalMarker));
        }
        history.ValidateInstallation();
        Instances[root] = history;
        new PersonalYouTubeStore(root).RotateIfRequested();
    }

    internal static PersonalYouTubeRecoveryHistory? For(string directory)
    {
        if (Instances.TryGetValue(Path.TrimEndingDirectorySeparator(directory), out var history)) return history;
        if (Required.ContainsKey(Path.TrimEndingDirectorySeparator(directory)) || File.Exists(Path.Combine(directory, "recovery-history.id")))
            throw new InvalidDataException("Personal recovery history is not attached.");
        return null;
    }

    private void ValidateInstallation()
    {
        PersonalYouTubeSyncLedger.NoLinks(_marker);
        PersonalYouTubeSyncLedger.NoLinks(_externalMarker);
        if (!File.Exists(_marker) || !File.Exists(_externalMarker))
            throw new InvalidDataException("Personal recovery history unavailable.");
        var id = File.ReadAllBytes(_marker);
        if (id.Length != 16 || !id.SequenceEqual(File.ReadAllBytes(_externalMarker)))
            throw new InvalidDataException("Personal recovery history identity mismatch.");
    }

    private string PathFor(Guid owner) => Path.Combine(_directory, owner.ToString("N") + ".json");
    private static Revision Current(PersonalYouTubeStore.View view)
        => new(view.OwnerUserId, view.CollectionId, view.GenerationId, view.Revision, view.State);

    internal void Record(PersonalYouTubeStore.View view)
    {
        var path = PathFor(view.OwnerUserId);
        PersonalYouTubeSyncLedger.NoLinks(path);
        Write(path, JsonSerializer.SerializeToUtf8Bytes(Current(view)));
    }

    internal bool IsCurrent(PersonalYouTubeStore.View view)
    {
        ValidateInstallation();
        var path = PathFor(view.OwnerUserId);
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (!File.Exists(path)) throw new InvalidDataException("Owner recovery history unavailable.");
        Revision? saved;
        try { saved = JsonSerializer.Deserialize<Revision>(File.ReadAllBytes(path)); }
        catch (JsonException) { throw new InvalidDataException("Invalid owner recovery history."); }
        if (saved == null || saved.Owner != view.OwnerUserId || saved.Collection != view.CollectionId
            || saved.Generation == Guid.Empty || saved.Number <= 0 || saved.State is not ("Draft" or "Deleted"))
            throw new InvalidDataException("Invalid owner recovery history.");
        return saved == Current(view);
    }

    private static void Write(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = PersonalYouTubeStorage.Create(temp))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
