using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.YouTubePlugin
{
    public partial class YouTubeChannel
    {
        private static async Task<ChannelItemResult> BuildRootItemsAsync(
            string apiKey, PluginConfiguration config, CancellationToken ct)
        {
            var items = new List<ChannelItemInfo>();

            await AddWatchLaterFoldersAsync(items, apiKey, config, ct).ConfigureAwait(false);

            if (config.ShowTrending)
                items.Add(Folder("🔥 Trending", "trending_x_all", FolderIcons.Trending));

            if (config.ShowCategories)
                items.Add(Folder("📂 Categories", "categories_x_root", FolderIcons.Categories));

            await AddSavedContentFoldersAsync(items, apiKey, config, ct).ConfigureAwait(false);

            Log($"[YT] Root level: returning {items.Count} items");
            return ToResult(items);
        }

        private static async Task AddWatchLaterFoldersAsync(
            List<ChannelItemInfo> items, string apiKey, PluginConfiguration config, CancellationToken ct)
        {
            var playlistIds = SplitConfiguredItems(config.WatchLaterPlaylist)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            for (var index = 0; index < playlistIds.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var playlistId = playlistIds[index];
                if (IsPrivateWatchLaterPlaylistId(playlistId))
                {
                    Log($"[YT] Skipping unsupported private Watch Later playlist: {playlistId}");
                    continue;
                }
                if (!IsSupportedPublicPlaylistId(playlistId))
                {
                    Log($"[YT] Skipping unsupported auto-refreshed playlist ID: {playlistId}");
                    continue;
                }

                var details = await YouTubeApi.GetPlaylistDetailsAsync(apiKey, playlistId, ct)
                    .ConfigureAwait(false);
                if (details.lookupSucceeded && details.videoCount <= 0)
                {
                    Log($"[YT] Skipping empty auto-refreshed playlist folder: {playlistId}");
                    continue;
                }

                var displayName = playlistIds.Count == 1
                    ? "\u2B50 " + (details.name ?? "Auto-refreshed playlist")
                    : "\u2B50 " + (details.name ?? $"Auto-refreshed playlist {index + 1}");

                items.Add(Folder(
                    displayName,
                    $"playlist{FolderSeparator}{playlistId}",
                    details.thumb ?? FolderIcons.WatchLater));
            }
        }

        private static async Task AddSavedContentFoldersAsync(
            List<ChannelItemInfo> items, string apiKey, PluginConfiguration config, CancellationToken ct)
        {
            foreach (var term in SplitConfiguredItems(config.SavedItems))
            {
                ct.ThrowIfCancellationRequested();

                if (IsSupportedHandle(term))
                {
                    Log($"[YT] Loading handle: {term}");
                    var details = await YouTubeApi.GetChannelDetailsAsync(apiKey, term, true, ct)
                        .ConfigureAwait(false);
                    Log($"[YT] Handle {term} resolved to id={details.id}, name={details.name}");
                    items.Add(Folder(
                        details.name ?? term,
                        $"channel{FolderSeparator}{details.id ?? term}",
                        details.thumb));
                }
                else if (IsSupportedChannelId(term))
                {
                    var details = await YouTubeApi.GetChannelDetailsAsync(apiKey, term, false, ct)
                        .ConfigureAwait(false);
                    items.Add(Folder(
                        details.name ?? "Channel",
                        $"channel{FolderSeparator}{term}",
                        details.thumb));
                }
                else if (IsPrivateWatchLaterPlaylistId(term))
                {
                    Log($"[YT] Skipping unsupported private Watch Later playlist: {term}");
                }
                else if (IsSupportedPublicPlaylistId(term))
                {
                    var details = await YouTubeApi.GetPlaylistDetailsAsync(apiKey, term, ct)
                        .ConfigureAwait(false);
                    if (details.lookupSucceeded && details.videoCount <= 0)
                    {
                        Log($"[YT] Skipping empty saved playlist folder: {term}");
                        continue;
                    }

                    items.Add(Folder(
                        details.name ?? "Playlist",
                        $"playlist{FolderSeparator}{term}",
                        details.thumb));
                }
                else if (HasReservedResourcePrefix(term))
                {
                    Log($"[YT] Skipping malformed or unsupported configured YouTube ID: {term}");
                }
                else
                {
                    items.Add(Folder(
                        $"Search: {term}",
                        $"search{FolderSeparator}{term}",
                        FolderIcons.Search));
                }
            }
        }

        private static IEnumerable<string> SplitConfiguredItems(string? value) =>
            (value ?? string.Empty)
                .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0);

        internal static bool UsesSharedSearch(PluginConfiguration config) =>
            SplitConfiguredItems(config.SavedItems).Any(term =>
                IsSupportedHandle(term) || IsSupportedChannelId(term)
                    ? config.ChannelSortBy is "viewCount" or "rating" or "relevance"
                    : !IsSupportedPublicPlaylistId(term) && !IsPrivateWatchLaterPlaylistId(term) && !HasReservedResourcePrefix(term));

        internal static bool HasConfiguredSavedChannels(string? value) =>
            SplitConfiguredItems(value)
                .Any(term => IsSupportedHandle(term) || IsSupportedChannelId(term));

        internal static bool IsSavedChannelRootExternalId(string? externalId) =>
            !string.IsNullOrEmpty(externalId)
            && externalId.StartsWith($"channel{FolderSeparator}", StringComparison.Ordinal);

        // The provider also contains searches, playlists, categories and Trending.
        // Only saved channels (direct videos or one level of media folders)
        // contribute to Latest YouTube. The native query still scopes the provider.
        internal static ILookup<long, long> LatestVideoParents(BaseItem[] items,
            IReadOnlyDictionary<long, BaseItem> byId, IReadOnlySet<long> denied)
        {
            var parents = new List<(long Provider, long Folder)>();
            foreach (var folder in items.OfType<Folder>())
            {
                if (denied.Contains(folder.InternalId)
                    || !YouTubeFolderWatchStateSynchronizer.IsManagedFolder(folder)) continue;
                BaseItem root = folder;
                if (!IsSavedChannelRootExternalId(folder.ExternalId))
                {
                    if (!byId.TryGetValue(folder.ParentId, out var parent)
                        || !IsSavedChannelRootExternalId(parent.ExternalId)
                        || !YouTubeFolderWatchStateSynchronizer.IsManagedFolder(parent)) continue;
                    root = parent;
                }
                if (!denied.Contains(root.InternalId) && !denied.Contains(root.ParentId))
                    parents.Add((root.ParentId, folder.InternalId));
            }
            return parents.ToLookup(pair => pair.Provider, pair => pair.Folder);
        }

        internal static void RestrictLatestVideos(InternalItemsQuery query, ILookup<long, long> parents)
        {
            // Leave Home's folder discovery and DTO lookups alone. Apply this
            // additional constraint before Emby sorts by DateCreated and pages.
            if (query.IsFolder != false || query.AncestorIds is not { Length: 1 }) return;
            var allowed = parents[query.AncestorIds[0]];
            var ids = query.ParentIds is { Length: > 0 } requested
                ? requested.Intersect(allowed).ToArray() : allowed.ToArray();
            // An empty native filter means "all".
            query.ParentIds = ids.Length == 0 ? new long[] { -1 } : ids;
            query.GroupBySeriesPresentationUniqueKey = false;
        }

        // Emby creates all saved folders first, then fills them one at a time.
        // Leave those folders available to the channel scanner. Only client
        // lists hide a folder until its first video is present in this revision.
        internal static long[] FindEmptyChannelFolders(BaseItem[] items, IReadOnlyDictionary<long, BaseItem> byId,
            IReadOnlySet<long>? hidden = null)
        {
            var pending = items.OfType<Folder>()
                .Where(folder => YouTubeFolderWatchStateSynchronizer.IsManagedExternalId(folder.ExternalId)
                    && YouTubeFolderWatchStateSynchronizer.IsManagedFolder(folder))
                .Select(folder => folder.InternalId).ToHashSet();
            if (pending.Count == 0) return Array.Empty<long>();

            foreach (var video in items.OfType<Video>())
            {
                if (hidden?.Contains(video.InternalId) == true) continue;
                if (!pending.Remove(video.ParentId)) continue;
                // The supported hierarchy is channel -> video, or
                // channel -> Videos/Shorts/Live -> video.
                var parent = byId[video.ParentId];
                if (!IsSavedChannelRootExternalId(parent.ExternalId))
                    pending.Remove(parent.ParentId);
                if (pending.Count == 0) break;
            }
            return pending.ToArray();
        }

        // Emby indexes shared channels once for everyone. Use the persisted
        // plugin markers, never folder titles, durations or another provider's IDs.
        internal static HashSet<long> FindSharedShorts(BaseItem[] items)
        {
            var folders = items.OfType<Folder>().Where(folder =>
                folder.ExternalId?.StartsWith("channelshorts_x_", StringComparison.Ordinal) == true
                && YouTubeFolderWatchStateSynchronizer.IsManagedFolder(folder))
                .Select(folder => folder.InternalId).ToHashSet();
            var hidden = new HashSet<long>(folders);
            foreach (var item in items)
            {
                if (folders.Contains(item.ParentId) || item is Video
                    && item.ExternalId?.StartsWith(ReelPrefix, StringComparison.Ordinal) == true
                    && YouTubeImageProvider.TryGetVideoId(item) != null)
                    hidden.Add(item.InternalId);
            }
            return hidden;
        }

        internal static long[] SharedShortsExclusions(BaseItem[] items, IReadOnlyDictionary<long, BaseItem> byId)
        {
            var hidden = FindSharedShorts(items);
            if (hidden.Count == 0) return Array.Empty<long>();
            hidden.UnionWith(FindEmptyChannelFolders(items, byId, hidden));
            return hidden.ToArray();
        }

        private static ChannelItemInfo Folder(string name, string id, string? imageUrl) =>
            new()
            {
                Name = name,
                Id = id,
                Type = ChannelItemType.Folder,
                FolderType = ChannelFolderType.Container,
                MediaType = ChannelMediaType.Video,
                ImageUrl = imageUrl,
                ProviderIds = new ProviderIdDictionary
                {
                    [YouTubeFolderWatchStateSynchronizer.ProviderKey] = YouTubeFolderWatchStateSynchronizer.ProviderValue
                }
            };

        private static async Task<ChannelItemResult> BuildChannelSubfoldersAsync(
            string apiKey, PluginConfiguration config, string term, CancellationToken ct)
        {
            var items = new List<ChannelItemInfo>();
            var channelThumb = (string?)null;
            var resolvedChannelId = term;

            try
            {
                var details = await YouTubeApi.GetChannelDetailsAsync(
                    apiKey, term, term.StartsWith(HandlePrefix), ct)
                    .ConfigureAwait(false);
                channelThumb = details.thumb;
                if (!string.IsNullOrEmpty(details.id))
                    resolvedChannelId = details.id!;
                else YouTubeWatchStateScan.MarkIncomplete();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log($"[YT] Channel details lookup failed for {term}: {ex.Message}");
                YouTubeWatchStateScan.MarkIncomplete();
            }

            var includeShorts = config.ShortsEnabled
                && await ChannelHasShortsAsync(apiKey, resolvedChannelId, ct).ConfigureAwait(false);
            var includeLive = await ChannelHasLiveAsync(apiKey, resolvedChannelId, ct).ConfigureAwait(false);

            // If the channel would only have a single "Videos" subfolder, skip the
            // wrapper level and return the videos directly so users don't have to
            // click through an empty parent folder containing one child.
            if (!includeShorts && !includeLive)
            {
                return await LoadMediaFolderAsync(apiKey, config, "channelvideos", resolvedChannelId, ct)
                    .ConfigureAwait(false);
            }

            items.Add(Folder("📺 Videos", $"channelvideos{FolderSeparator}{resolvedChannelId}", channelThumb ?? FolderIcons.Videos));

            if (includeShorts)
                items.Add(Folder("⚡ Shorts", $"channelshorts{FolderSeparator}{resolvedChannelId}", channelThumb ?? FolderIcons.Shorts));

            if (includeLive)
            {
                items.Add(Folder(
                    "🔴 Live & Upcoming",
                    $"channellive{FolderSeparator}{resolvedChannelId}",
                    channelThumb ?? FolderIcons.Live));
            }

            return ToResult(items);
        }

        private static async Task<ChannelItemResult> LoadCategoryRootAsync(
            string apiKey, PluginConfiguration config, CancellationToken ct)
        {
            var configuredRegion = string.IsNullOrWhiteSpace(config.TrendingRegion)
                ? "US"
                : config.TrendingRegion.Trim();
            var region = await YouTubeApi.ResolveContentRegionAsync(
                apiKey,
                configuredRegion,
                "US",
                ct).ConfigureAwait(false) ?? "US";

            var candidates = await GetAssignableCategoriesAsync(apiKey, region, ct)
                .ConfigureAwait(false);
            var nonEmpty = await ProbeNonEmptyCategoriesAsync(apiKey, region, candidates, config.ShortsEnabled, ct)
                .ConfigureAwait(false);

            var items = candidates
                .Where(c => nonEmpty.ContainsKey(c.id))
                .Select(c => Folder(c.name, $"category{FolderSeparator}{c.id}", FolderIcons.ForCategory(c.id)))
                .ToList();

            return items.Count == 0
                ? Msg(items, "No categories available.")
                : ToResult(items);
        }

        private static async Task<List<(string id, string name)>> GetAssignableCategoriesAsync(
            string apiKey, string region, CancellationToken ct)
        {
            using var catDoc = await YouTubeApi.GetVideoCategoriesAsync(apiKey, region, ct)
                .ConfigureAwait(false);
            var candidates = new List<(string id, string name)>();
            if (catDoc == null
                || !catDoc.RootElement.TryGetProperty("items", out var catItems)
                || catItems.ValueKind != JsonValueKind.Array)
                return candidates;

            foreach (var category in catItems.EnumerateArray())
            {
                var id = YouTubeApi.GetString(category, "id");
                var name = YouTubeApi.GetNestedString(category, "snippet", "title");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) continue;
                if (category.TryGetProperty("snippet", out var snippet)
                    && snippet.TryGetProperty("assignable", out var assignable)
                    && assignable.ValueKind == JsonValueKind.False) continue;
                candidates.Add((id, NormalizeCategoryName(name)));
            }

            return candidates;
        }

        private static string NormalizeCategoryName(string name)
        {
            return string.Equals(name, "Autos & Vehicles", StringComparison.OrdinalIgnoreCase)
                ? "Cars & Vehicles"
                : name;
        }

        private static async Task<ConcurrentDictionary<string, byte>> ProbeNonEmptyCategoriesAsync(
            string apiKey,
            string region,
            List<(string id, string name)> candidates,
            bool showShorts,
            CancellationToken ct)
        {
            var nonEmpty = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            using var probeSem = new SemaphoreSlim(6, 6);
            var probes = candidates.Select(async category =>
            {
                await probeSem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var doc = await YouTubeApi.GetTrendingAsync(apiKey, region, category.id, ct)
                        .ConfigureAwait(false);
                    if (doc == null) return;

                    var videos = ExtractTrendingVideos(doc, region);
                    if (videos.Count == 0) return;

                    // When Shorts are off, run the same local URL probe we use
                    // when actually opening the folder. Otherwise a category
                    // that's all Shorts would show up here but be empty inside.
                    if (!showShorts)
                    {
                        try
                        {
                            await ApplyShortsProbeUpgradeAsync(
                                    videos,
                                    ct,
                                    removeUnknown: true)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch { /* probe can fail, no big deal */ }
                        videos.RemoveAll(v => v.Id.StartsWith(ReelPrefix, StringComparison.Ordinal));
                    }

                    if (videos.Count > 0)
                        nonEmpty.TryAdd(category.id, 1);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"[YT] Category probe failed for {category.id}: {ex.Message}");
                }
                finally
                {
                    probeSem.Release();
                }
            });

            try { await Task.WhenAll(probes).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log($"[YT] Category probes failed: {ex.Message}"); }

            return nonEmpty;
        }

        private static bool AnyTrendingVideoSurvives(JsonDocument doc, bool showShorts)
        {
            foreach (var video in ExtractTrendingVideos(doc))
            {
                if (!showShorts && video.Id.StartsWith(ReelPrefix, StringComparison.Ordinal)) continue;
                return true;
            }

            return false;
        }
    }
}
