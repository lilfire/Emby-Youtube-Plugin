using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.YouTubePlugin
{
    // Emby Server 4.10.0.x (beta) regressed POST /Plugins/{guid}/Configuration:
    // its handler throws System.FormatException "Unrecognized Guid format" in
    // Emby.Api.PluginService.Post(UpdatePluginConfiguration) and returns HTTP 500
    // for EVERY plugin (confirmed against YouTube and TheIntroDB, both with valid
    // GUIDs). Reads still work; only saving is broken. This custom endpoint lets
    // the configuration page persist settings without touching Emby's broken
    // route, so settings remain saveable on the beta. The page auto-saves to it.
    [Route("/YouTubePlugin/SaveConfiguration", "POST", Summary = "Saves YouTube plugin configuration directly, bypassing Emby 4.10's broken PluginService endpoint.")]
    [Authenticated(Roles = "Admin")]
    public class SaveYouTubeConfiguration : IRequiresRequestStream, IReturn<SaveYouTubeConfigurationResult>
    {
        public Stream RequestStream { get; set; } = null!;
    }

    public class SaveYouTubeConfigurationResult
    {
        public bool Saved { get; set; }
    }

    [Route("/YouTubePlugin/Regions", "GET", Summary = "Returns content regions currently supported by YouTube.")]
    [Authenticated(Roles = "Admin")]
    public class GetYouTubeRegions : IReturn<GetYouTubeRegionsResult>
    {
    }

    public sealed class YouTubeRegionInfo
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    public sealed class GetYouTubeRegionsResult
    {
        public bool LookupSucceeded { get; set; }
        public List<YouTubeRegionInfo> Regions { get; set; } = new();
    }

    [Route("/YouTubePlugin/SharedTitles", "GET")]
    [Authenticated(Roles = "Admin")]
    public sealed class GetSharedYouTubeTitles : IReturn<object> { }

    [Route("/YouTubePlugin/Quota", "GET")]
    [Authenticated(Roles = "Admin")]
    public sealed class GetYouTubeQuota : IReturn<object> { }

    public sealed class YouTubeConfigSaveService : IService, IRequiresRequest
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        // Auto-save can fire saves in quick succession (and from multiple
        // dashboard tabs). Serialize the mutate-then-persist so two requests
        // can't interleave field writes on the single live Configuration.
        private static readonly object SaveLock = new();

        public IRequest Request { get; set; } = null!;

        public object Get(GetYouTubeQuota request)
        {
            Request.Response.AddHeader("Cache-Control", "no-store, private");
            return QuotaTracker.AdminView();
        }

        private readonly ILibraryManager _library;
        private readonly IChannelManager _channels;

        public YouTubeConfigSaveService(ILibraryManager library, IChannelManager channels)
        {
            _library = library;
            _channels = channels;
        }

        // Only reuse direct, indexed children of the registered shared provider.
        // Opening settings must not trigger lookups for each saved item.
        public object Get(GetSharedYouTubeTitles request)
        {
            var titles = new Dictionary<string, string>(StringComparer.Ordinal);
            var options = Plugin.Instance?.Options;
            var configured = ((options?.SavedItems ?? "") + "," + options?.WatchLaterPlaylist)
                .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.Ordinal);
            var roots = _library.GetItemList(new InternalItemsQuery { Recursive = true, IncludeItemTypes = new[] { "Channel" } });
            foreach (var root in roots.OfType<Channel>().Where(c => YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channels, c)))
            {
                var children = _library.GetItemList(new InternalItemsQuery { ParentIds = new[] { root.InternalId }, Recursive = false, IsFolder = true });
                foreach (var child in children)
                {
                    var external = child.ExternalId;
                    if (string.IsNullOrWhiteSpace(external) || string.IsNullOrWhiteSpace(child.Name)) continue;
                    var parts = external.Split("_x_", 2);
                    if (parts.Length == 2 && parts[0] is "channel" or "playlist" && configured.Contains(parts[1])
                        && child.Name is not ("Channel" or "Playlist")) titles[parts[1]] = child.Name;
                }
            }
            return new { Titles = titles };
        }

        public async Task<object> Get(GetYouTubeRegions request)
        {
            var apiKey = (Plugin.Instance?.Options.ApiKey ?? string.Empty).Trim();
            if (apiKey.Length == 0)
                return new GetYouTubeRegionsResult();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            JsonDocument? doc;
            try
            {
                doc = await YouTubeApi.GetI18nRegionsAsync(apiKey, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return new GetYouTubeRegionsResult();
            }
            using (doc)
            {
                if (doc == null
                    || !doc.RootElement.TryGetProperty("items", out var items)
                    || items.ValueKind != JsonValueKind.Array)
                {
                    return new GetYouTubeRegionsResult();
                }

                var regions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in items.EnumerateArray())
                {
                    var code = YouTubeApi.GetString(item, "id")
                               ?? YouTubeApi.GetNestedString(item, "snippet", "gl");
                    var name = YouTubeApi.GetNestedString(item, "snippet", "name");
                    if (code is not { Length: 2 }
                        || !code.All(character =>
                            character is >= 'A' and <= 'Z'
                            || character is >= 'a' and <= 'z')
                        || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    regions[code.ToUpperInvariant()] = name.Trim();
                }

                return new GetYouTubeRegionsResult
                {
                    LookupSucceeded = regions.Count > 0,
                    Regions = regions
                        .Select(pair => new YouTubeRegionInfo { Code = pair.Key, Name = pair.Value })
                        .OrderBy(region => region.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList()
                };
            }
        }

        public async Task<object> Post(SaveYouTubeConfiguration request)
        {
            var plugin = Plugin.Instance;
            if (plugin == null)
                throw new InvalidOperationException("YouTube plugin is not initialized.");

            // Read the body asynchronously: Emby 4.10's Kestrel host runs with
            // AllowSynchronousIO=false, so a synchronous stream read throws
            // "Synchronous operations are disallowed". The read is awaited
            // BEFORE the lock so no await sits inside the lock body.
            var dto = await ReadDtoAsync(request).ConfigureAwait(false);
            if (dto == null)
                throw new ArgumentException("Empty or invalid YouTube configuration payload.");

            lock (SaveLock)
            {
                var config = plugin.Options;

                // Validate the merged snapshot before mutating the live configuration.
                dto.Quota?.Validate();
                if (dto.PersonalYouTubeDownloaderPath != null
                    || dto.PersonalYouTubeFfmpegPath != null || dto.PersonalYouTubeNodePath != null
                    || dto.PersonalYouTubeMaxVideos.HasValue || dto.PersonalYouTubeMaxVideoBytes.HasValue
                    || dto.PersonalYouTubeMaxCollectionBytes.HasValue || dto.PersonalYouTubeMaxStorageBytes.HasValue)
                    PersonalYouTubeConfigurationValidation.Validate(
                        dto.PersonalYouTubeAlphaEnabled ?? config.PersonalYouTubeAlphaEnabled,
                        dto.PersonalYouTubeDownloaderPath ?? config.PersonalYouTubeDownloaderPath,
                        dto.PersonalYouTubeFfmpegPath ?? config.PersonalYouTubeFfmpegPath,
                        dto.PersonalYouTubeNodePath ?? config.PersonalYouTubeNodePath,
                        dto.PersonalYouTubeMaxVideos ?? config.PersonalYouTubeMaxVideos,
                        dto.PersonalYouTubeMaxVideoBytes ?? config.PersonalYouTubeMaxVideoBytes,
                        dto.PersonalYouTubeMaxCollectionBytes ?? config.PersonalYouTubeMaxCollectionBytes,
                        dto.PersonalYouTubeMaxStorageBytes ?? config.PersonalYouTubeMaxStorageBytes);

                // Only overwrite fields the page actually sent. Strings/numbers/bools
                // are nullable on the DTO so a partial payload can't wipe other values.
                if (dto.ApiKey != null) config.ApiKey = dto.ApiKey;
                if (dto.Quota != null) config.Quota = dto.Quota;
                if (dto.SavedItems != null) config.SavedItems = dto.SavedItems;
                if (dto.WatchLaterPlaylist != null) config.WatchLaterPlaylist = dto.WatchLaterPlaylist;
                if (dto.ShowTrending.HasValue) config.ShowTrending = dto.ShowTrending.Value;
                if (dto.ShowCategories.HasValue) config.ShowCategories = dto.ShowCategories.Value;
                if (dto.ShowRootFoldersAtTopLevel.HasValue) config.ShowRootFoldersAtTopLevel = dto.ShowRootFoldersAtTopLevel.Value;
                if (dto.ShowLatestYouTubeOnHome.HasValue) config.ShowLatestYouTubeOnHome = dto.ShowLatestYouTubeOnHome.Value;
                if (dto.ShowShorts.HasValue) config.ShowShorts = dto.ShowShorts.Value;
                if (dto.HideShorts.HasValue) config.HideShorts = dto.HideShorts.Value;
                if (dto.TrendingRegion != null) config.TrendingRegion = dto.TrendingRegion;
                if (dto.TrendingCategory != null) config.TrendingCategory = dto.TrendingCategory;
                if (dto.ShowLikeCount.HasValue) config.ShowLikeCount = dto.ShowLikeCount.Value;
                if (dto.ShowCommentCount.HasValue) config.ShowCommentCount = dto.ShowCommentCount.Value;
                if (dto.ChannelSortBy != null) config.ChannelSortBy = dto.ChannelSortBy;
                if (dto.MaxChannelVideos.HasValue) config.MaxChannelVideos = dto.MaxChannelVideos.Value;
                if (dto.MaxSearchVideos.HasValue) config.MaxSearchVideos = dto.MaxSearchVideos.Value;
                if (dto.WatchLaterPollMinutes.HasValue) config.WatchLaterPollMinutes = dto.WatchLaterPollMinutes.Value;
                if (dto.Donate != null) config.Donate = dto.Donate;
                if (dto.PersonalYouTubeAlphaEnabled.HasValue) config.PersonalYouTubeAlphaEnabled = dto.PersonalYouTubeAlphaEnabled.Value;
                if (dto.PersonalYouTubeDownloaderPath != null) config.PersonalYouTubeDownloaderPath = dto.PersonalYouTubeDownloaderPath;
                if (dto.PersonalYouTubeFfmpegPath != null) config.PersonalYouTubeFfmpegPath = dto.PersonalYouTubeFfmpegPath;
                if (dto.PersonalYouTubeNodePath != null) config.PersonalYouTubeNodePath = dto.PersonalYouTubeNodePath;
                if (dto.PersonalYouTubeMaxVideos.HasValue) config.PersonalYouTubeMaxVideos = dto.PersonalYouTubeMaxVideos.Value;
                if (dto.PersonalYouTubeMaxVideoBytes.HasValue) config.PersonalYouTubeMaxVideoBytes = dto.PersonalYouTubeMaxVideoBytes.Value;
                if (dto.PersonalYouTubeMaxCollectionBytes.HasValue) config.PersonalYouTubeMaxCollectionBytes = dto.PersonalYouTubeMaxCollectionBytes.Value;
                if (dto.PersonalYouTubeMaxStorageBytes.HasValue) config.PersonalYouTubeMaxStorageBytes = dto.PersonalYouTubeMaxStorageBytes.Value;

                // Reuse the plugin's own override: it normalizes/clamps the values,
                // persists to disk, and — only when a content field actually
                // changed — invalidates caches and kicks a channel refresh.
                plugin.SaveConfiguration();
            }

            YouTubeChannel.LogPublic("[YT] Configuration saved via plugin endpoint (Emby 4.10 PluginService 500 bypass).");
            return new SaveYouTubeConfigurationResult { Saved = true };
        }

        private static async Task<ConfigDto?> ReadDtoAsync(SaveYouTubeConfiguration request)
        {
            if (request.RequestStream == null)
                return null;

            // leaveOpen: the request body stream is owned by Emby's pipeline;
            // disposing it here could double-dispose on some server builds.
            using var reader = new StreamReader(
                request.RequestStream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 1024,
                leaveOpen: true);
            var json = await reader.ReadToEndAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                return JsonSerializer.Deserialize<ConfigDto>(json, JsonOptions);
            }
            catch (JsonException)
            {
                throw new ArgumentException("Malformed YouTube configuration payload.");
            }
        }

        private sealed class ConfigDto
        {
            public string? ApiKey { get; set; }
            public QuotaSettings? Quota { get; set; }
            public string? SavedItems { get; set; }
            public string? WatchLaterPlaylist { get; set; }
            public bool? ShowTrending { get; set; }
            public bool? ShowCategories { get; set; }
            public bool? ShowRootFoldersAtTopLevel { get; set; }
            public bool? ShowLatestYouTubeOnHome { get; set; }
            public bool? ShowShorts { get; set; }
            public bool? HideShorts { get; set; }
            public string? TrendingRegion { get; set; }
            public string? TrendingCategory { get; set; }
            public bool? ShowLikeCount { get; set; }
            public bool? ShowCommentCount { get; set; }
            public string? ChannelSortBy { get; set; }
            public int? MaxChannelVideos { get; set; }
            public int? MaxSearchVideos { get; set; }
            public int? WatchLaterPollMinutes { get; set; }
            public string? Donate { get; set; }
            public bool? PersonalYouTubeAlphaEnabled { get; set; }
            public string? PersonalYouTubeDownloaderPath { get; set; }
            public string? PersonalYouTubeFfmpegPath { get; set; }
            public string? PersonalYouTubeNodePath { get; set; }
            public int? PersonalYouTubeMaxVideos { get; set; }
            public long? PersonalYouTubeMaxVideoBytes { get; set; }
            public long? PersonalYouTubeMaxCollectionBytes { get; set; }
            public long? PersonalYouTubeMaxStorageBytes { get; set; }
        }
    }
}
