using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Querying;
using System.Globalization;
using System.Text.Json;
using static Emby.YouTubePlugin.HomeSectionLayout;

namespace Emby.YouTubePlugin;

internal static class HomeSectionStore
{
    private const string AggregateBackupDirectoryName = "youtube-home-aggregate-backups";
    private const string LatestMediaBlockFilterDirectoryName =
        "youtube-home-latest-media-block-filters";
    private static readonly JsonSerializerOptions BackupJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    internal sealed class AggregateBackup
    {
        public string SectionId { get; set; } = string.Empty;
        public string SectionJson { get; set; } = string.Empty;
        public int OriginalIndex { get; set; } = -1;
        public DateTime SavedAtUtc { get; set; }
    }

    internal sealed class LatestMediaBlockFilterState
    {
        public int Version { get; set; } = 1;
        public List<LatestMediaBlockFilterEntry> Entries { get; set; } = new();
    }

    internal sealed class LatestMediaBlockFilterEntry
    {
        public string SectionId { get; set; } = string.Empty;
        public List<string> AddedExcludedFolderIds { get; set; } = new();
        public DateTime SavedAtUtc { get; set; }
    }

    internal static bool MatchesAggregateSnapshot(
        ContentSection section,
        AggregateBackup backup)
    {
        try
        {
            return string.Equals(
                JsonSerializer.Serialize(section, section.GetType(), BackupJsonOptions),
                backup.SectionJson,
                StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryLoadLatestMediaBlockFilterState(
        User user,
        out LatestMediaBlockFilterState state)
    {
        state = new LatestMediaBlockFilterState();
        var path = GetLatestMediaBlockFilterPath(user);
        if (path == null)
            return false;
        if (!File.Exists(path))
            return true;

        try
        {
            state = JsonSerializer.Deserialize<LatestMediaBlockFilterState>(
                    File.ReadAllText(path),
                    BackupJsonOptions)
                ?? throw new InvalidDataException("Filter state is empty.");
            if (state.Version != 1 || state.Entries == null)
                throw new InvalidDataException("Filter state has an unsupported shape.");

            var sectionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in state.Entries)
            {
                if (entry == null
                    || string.IsNullOrWhiteSpace(entry.SectionId)
                    || entry.AddedExcludedFolderIds == null
                    || entry.AddedExcludedFolderIds.Count == 0
                    || entry.AddedExcludedFolderIds.Any(string.IsNullOrWhiteSpace)
                    || !sectionIds.Add(entry.SectionId)
                    || entry.AddedExcludedFolderIds
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count() != entry.AddedExcludedFolderIds.Count)
                {
                    throw new InvalidDataException(
                        "Filter state contains an incomplete or duplicate entry.");
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            state = new LatestMediaBlockFilterState();
            YouTubeChannel.LogPublic(
                $"[YT] Automatic latest-media filter state for user {user.Name} "
                + $"could not be read; no block will be changed ({ex.Message}).");
            return false;
        }
    }

    internal static bool TrySaveLatestMediaBlockFilterState(
        User user,
        LatestMediaBlockFilterState state)
    {
        var path = GetLatestMediaBlockFilterPath(user);
        if (path == null)
            return false;

        string? tempPath = null;
        try
        {
            if (state.Entries.Count == 0)
            {
                File.Delete(path);
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(state, BackupJsonOptions));
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            YouTubeChannel.LogPublic(
                $"[YT] Automatic latest-media filter state for user {user.Name} "
                + $"could not be saved; the operation was stopped ({ex.Message}).");
            return false;
        }
        finally
        {
            try { if (tempPath != null && File.Exists(tempPath)) File.Delete(tempPath); }
            catch { }
        }
    }

    internal static bool TryLoadAggregateBackup(
        User user,
        out AggregateBackup? backup,
        out ContentSection? section)
    {
        backup = null;
        section = null;
        var path = GetAggregateBackupPath(user);
        if (path == null)
            return false;
        if (!File.Exists(path))
            return true;

        try
        {
            backup = JsonSerializer.Deserialize<AggregateBackup>(
                File.ReadAllText(path),
                BackupJsonOptions);
            if (backup == null
                || string.IsNullOrWhiteSpace(backup.SectionId)
                || string.IsNullOrWhiteSpace(backup.SectionJson)
                || backup.OriginalIndex < 0)
            {
                throw new InvalidDataException("Backup file is incomplete.");
            }

            section = JsonSerializer.Deserialize(
                backup.SectionJson,
                typeof(ContentSection),
                BackupJsonOptions) as ContentSection;
            if (section == null
                || !string.Equals(section.Id, backup.SectionId, StringComparison.OrdinalIgnoreCase)
                || !HasLegacyAggregateShape(section))
            {
                throw new InvalidDataException("Backup section failed its identity/shape guard.");
            }
            return true;
        }
        catch (Exception ex)
        {
            backup = null;
            section = null;
            YouTubeChannel.LogPublic(
                $"[YT] Aggregate backup for user {user.Name} could not be read; "
                + $"no row will be suppressed or restored ({ex.Message}).");
            return false;
        }
    }

    internal static bool TryStoreAggregateBackup(User user, ContentSection section, int originalIndex)
    {
        var path = GetAggregateBackupPath(user);
        if (path == null)
            return false;

        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
                throw new IOException("A backup already exists and will not be overwritten.");

            var backup = new AggregateBackup
            {
                SectionId = section.Id,
                SectionJson = JsonSerializer.Serialize(
                    section,
                    section.GetType(),
                    BackupJsonOptions),
                OriginalIndex = originalIndex,
                SavedAtUtc = DateTime.UtcNow
            };
            tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(backup, BackupJsonOptions));
            File.Move(tempPath, path);
            return true;
        }
        catch (Exception ex)
        {
            YouTubeChannel.LogPublic(
                $"[YT] Legacy aggregate row was not suppressed: backup failed ({ex.Message}).");
            return false;
        }
        finally
        {
            try { if (tempPath != null && File.Exists(tempPath)) File.Delete(tempPath); }
            catch { }
        }
    }

    internal static void TryRemoveAggregateBackup(User user)
    {
        var path = GetAggregateBackupPath(user);
        if (path == null)
            return;
        try { File.Delete(path); }
        catch (Exception ex)
        {
            YouTubeChannel.LogPublic(
                $"[YT] Restored aggregate backup marker could not be removed for user "
                + $"{user.Name} ({ex.Message}).");
        }
    }

    private static string? GetAggregateBackupPath(User user) =>
        string.IsNullOrWhiteSpace(Plugin.DataPath)
            ? null
            : Path.Combine(
                Plugin.DataPath,
                AggregateBackupDirectoryName,
                user.InternalId.ToString(CultureInfo.InvariantCulture) + ".json");

    private static string? GetLatestMediaBlockFilterPath(User user) =>
        string.IsNullOrWhiteSpace(Plugin.DataPath)
            ? null
            : Path.Combine(
                Plugin.DataPath,
                LatestMediaBlockFilterDirectoryName,
                user.InternalId.ToString(CultureInfo.InvariantCulture) + ".json");
}
