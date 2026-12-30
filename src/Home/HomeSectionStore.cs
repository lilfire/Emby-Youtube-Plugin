using MediaBrowser.Controller.Entities;
using System.Globalization;
using System.Text.Json;

namespace Emby.YouTubePlugin;

internal static class HomeSectionStore
{
    private const string LatestMediaBlockFilterDirectoryName =
        "youtube-home-latest-media-block-filters";
    private static readonly JsonSerializerOptions FilterJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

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
                    FilterJsonOptions)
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
            PluginLog.Write(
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
                JsonSerializer.Serialize(state, FilterJsonOptions));
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            PluginLog.Write(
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

    private static string? GetLatestMediaBlockFilterPath(User user) =>
        string.IsNullOrWhiteSpace(Plugin.DataPath)
            ? null
            : Path.Combine(
                Plugin.DataPath,
                LatestMediaBlockFilterDirectoryName,
                user.InternalId.ToString(CultureInfo.InvariantCulture) + ".json");
}
