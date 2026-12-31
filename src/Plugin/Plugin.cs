using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace Emby.YouTubePlugin
{
    public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IHasThumbImage
    {
        internal static readonly string BuildVersion = typeof(Plugin).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "";

        public override string Name => "YouTube";
        public override string Description => $"YouTube channel integration for Emby using the YouTube Data API v3. (v{BuildVersion.Split('+')[0]})";
        public override Guid Id => Guid.Parse("B2C3D4E5-F6A7-4B5C-9D0E-1F2A3B4C5D6E");

        public static Plugin? Instance { get; private set; }
        public static string? LibraryDbPath { get; private set; }
        public static string? CachePath { get; private set; }
        public static string? DataPath { get; private set; }
        public static string? SystemConfigurationFilePath { get; private set; }
        public static IApplicationHost? AppHost { get; private set; }
        internal static ILogger? PluginLogger { get; private set; }

        public Plugin(
            IApplicationPaths applicationPaths,
            IXmlSerializer xmlSerializer) : base(applicationPaths, xmlSerializer)
        {
            Instance = this;
            InitializePaths(applicationPaths);
            QuotaTracker.Initialize(applicationPaths.DataPath, () => Options);
        }

        // Pulls a service out of Emby's IoC container via reflection. Emby
        // doesn't give us a typed Resolve<T> on IApplicationHost directly, so
        // we call it through the concrete type at runtime.
        internal static T? ResolveService<T>(IApplicationHost? host = null) where T : class
        {
            host ??= AppHost;
            if (host == null) return null;
            try
            {
                var resolve = host.GetType()
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "Resolve" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
                return resolve?.MakeGenericMethod(typeof(T)).Invoke(host, null) as T;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[YT] ResolveService<{typeof(T).Name}> failed: {ex.Message}");
                return null;
            }
        }

        internal static void InitializeApplicationHost(IApplicationHost applicationHost)
        {
            AppHost = applicationHost;
            TryInitLogger(applicationHost);
        }

        private static void TryInitLogger(IApplicationHost applicationHost)
        {
            if (PluginLogger != null)
                return;

            var factory = ResolveService<ILoggerFactory>(applicationHost);
            PluginLogger = factory?.CreateLogger("YouTubePlugin");
            if (PluginLogger == null)
                System.Diagnostics.Debug.WriteLine("[YT] ILoggerFactory not available; falling back to Debug.WriteLine");
        }

        public PluginConfiguration Options => Configuration;

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public IEnumerable<PluginPageInfo> GetPages() => ConfigurationPages();

        internal static IEnumerable<PluginPageInfo> ConfigurationPages()
        {
            const string admin = "YouTubeConfiguration";
            const string personal = "YouTubePersonalSettings";
            const string resources = "Emby.YouTubePlugin.Configuration.";

            // Emby can reuse a cache validator across configuration resources.
            // Give each HTML/JS pair its own URL. MappingChecks verifies the content hashes.
            foreach (var (page, suffix) in new[] { (admin, "_d31f71cc9a"), (personal, "_9be0551059") })
            {
                yield return new PluginPageInfo
                {
                    Name = page + suffix,
                    EmbeddedResourcePath = resources + page + ".html",
                    DisplayName = "YouTube",
                    MenuIcon = "ondemand_video",
                    EnableInMainMenu = page == admin,
                    EnableInUserMenu = page == personal
                };
                yield return new PluginPageInfo
                {
                    Name = page + suffix + "js",
                    EmbeddedResourcePath = resources + page + ".js"
                };
            }

            // Keep previously published settings links working as bookmarks.
            foreach (var (page, suffix) in new[] {
                (admin, "_3f84a9996c"), (personal, "_2a1a38c343"),
                (admin, "_fff8370e1b"), (personal, "_125f99d24d"),
                (admin, "_3363ce93db"), (personal, "_d7de51cb3c"),
                (personal, "_4ae2fad4d2"),
                (admin, "_3ade871069"), (personal, "_43d6e034d6"),
                (admin, "_e7e2e7aaba"), (personal, "_435c1f58c5"),
                (personal, "_5fba6ca19c"),
                (personal, "_8376aebd83"),
                (personal, "_ee46cb6e95"),
                (admin, "_1763052b1b")
            })
                yield return new PluginPageInfo { Name = page + suffix, EmbeddedResourcePath = resources + page + ".html" };

            // Existing bookmarks and already open clients still use the original paths.
            foreach (var page in new[] { admin, personal })
            {
                yield return new PluginPageInfo { Name = page, EmbeddedResourcePath = resources + page + ".html" };
                yield return new PluginPageInfo { Name = page + "js", EmbeddedResourcePath = resources + page + ".js" };
            }
        }

        private bool? _lastLatestOnHome;

        public override void SaveConfiguration()
        {
            NormalizeConfiguration(Configuration);

            // Only a change to a content-affecting field (the exact set
            // ComputeConfigHash covers) warrants cache invalidation and a
            // channel refresh. The configuration page auto-saves on every edit,
            // so a re-save with no content change or a poll interval change
            // must not invalidate caches and burn the tracked
            // YouTube API quota on a needless refresh. Same gate the poll loop's
            // RefreshOnConfigChange already uses.
            var contentChanged = !string.Equals(
                PluginEntryPoint.ComputeConfigHash(Configuration),
                PluginEntryPoint.LastConfigHash,
                StringComparison.Ordinal);

            base.SaveConfiguration();

            // Update the shared config hash so the polling loop doesn't
            // re-detect this same change and fire a duplicate refresh.
            try { PluginEntryPoint.MarkConfigSaved(Configuration); }
            catch (Exception ex) { PluginLog.Write($"[YT] MarkConfigSaved failed: {ex.Message}"); }

            // A layout-only change must not invalidate the YouTube API cache.
            if (contentChanged || _lastLatestOnHome != Configuration.ShowLatestYouTubeOnHome)
            {
                _lastLatestOnHome = Configuration.ShowLatestYouTubeOnHome;
                PluginEntryPoint.RequestHomeSectionSync("configuration save", TimeSpan.FromSeconds(1));
            }
            if (!contentChanged)
                return;

            try { YouTubeApi.InvalidateAllCache(); }
            catch (Exception ex) { PluginLog.Write($"[YT] Cache invalidation after settings save failed: {ex.Message}"); }

            // Kick off a channel refresh right away so users see their changes
            // immediately. Serialized via ChannelRefreshInvoker so a flurry of
            // saves doesn't fan out into parallel scans.
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try { await ChannelRefreshInvoker.TriggerRefreshAsync(ChannelRefreshInvoker.ContentRefreshDepth).ConfigureAwait(false); }
                catch (Exception ex) { PluginLog.Write($"[YT] Immediate refresh after save failed: {ex.Message}"); }
            });
        }

        public override PluginInfo GetPluginInfo()
        {
            var info = base.GetPluginInfo();
            var assemblyDir = Path.GetDirectoryName(AssemblyFilePath) ?? string.Empty;
            var thumbPath = Path.Combine(assemblyDir, "thumb.png");

            if (File.Exists(thumbPath))
            {
                var imageTag = File.GetLastWriteTimeUtc(thumbPath)
                    .Ticks
                    .ToString(CultureInfo.InvariantCulture);

                SetStringPropertyIfExists(info, "ImageTag", imageTag);

                var pngBytes = File.ReadAllBytes(thumbPath);
                var imageDataUrl = "data:image/png;base64," + Convert.ToBase64String(pngBytes);
                SetStringPropertyIfExists(info, "ImageUrl", imageDataUrl);
            }

            return info;
        }

        public Stream GetThumbImage()
        {
            var type = GetType();
            var stream = type.Assembly.GetManifestResourceStream(type.Namespace + ".thumb.png");
            return stream ?? new MemoryStream();
        }

        private static void InitializePaths(IApplicationPaths applicationPaths)
        {
            try
            {
                DataPath = applicationPaths.DataPath;
                SystemConfigurationFilePath = applicationPaths.SystemConfigurationFilePath;
                var candidate = Path.Combine(applicationPaths.DataPath, "library.db");
                if (File.Exists(candidate))
                    LibraryDbPath = candidate;

                var cacheDir = Path.Combine(applicationPaths.DataPath, "youtube-cache");
                Directory.CreateDirectory(cacheDir);
                CachePath = cacheDir;
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Failed to initialize plugin paths: {ex.Message}");
            }
        }

        private static void NormalizeConfiguration(PluginConfiguration config)
        {
            config.ApiKey = (config.ApiKey ?? string.Empty).Trim();
            config.SavedItems = (config.SavedItems ?? string.Empty).Trim();
            config.WatchLaterPlaylist = (config.WatchLaterPlaylist ?? string.Empty).Trim();
            config.TrendingRegion = (config.TrendingRegion ?? string.Empty).Trim().ToUpperInvariant();
            if (config.TrendingRegion.Length > 0 && !IsRegionCodeShape(config.TrendingRegion))
                config.TrendingRegion = string.Empty;
            config.TrendingCategory = (config.TrendingCategory ?? string.Empty).Trim();
            if (config.TrendingCategory == "0")
                config.TrendingCategory = string.Empty;
            config.ChannelSortBy = NormalizeSort(config.ChannelSortBy);
            config.MaxChannelVideos = Math.Clamp(config.MaxChannelVideos, 1, 150);
            config.MaxSearchVideos = Math.Clamp(config.MaxSearchVideos, 1, 150);
            config.WatchLaterPollMinutes = Math.Clamp(config.WatchLaterPollMinutes, 1, 60);
        }

        private static string NormalizeSort(string? sortBy)
        {
            return (sortBy ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "date" => "date",
                "newest" => "date",
                "viewcount" => "viewCount",
                "popular" => "viewCount",
                "rating" => "rating",
                "relevance" => "relevance",
                _ => "date"
            };
        }

        private static bool IsRegionCodeShape(string value) =>
            value.Length == 2
            && value[0] is >= 'A' and <= 'Z'
            && value[1] is >= 'A' and <= 'Z';

        private static void SetStringPropertyIfExists(object target, string propertyName, string value)
        {
            var property = target.GetType().GetProperty(
                propertyName,
                BindingFlags.Public | BindingFlags.Instance);

            if (property?.CanWrite == true && property.PropertyType == typeof(string))
            {
                property.SetValue(target, value);
            }
        }
    }
}
