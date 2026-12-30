using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.Net;
using MediaBrowser.Common;
using MediaBrowser.Model.Events;

namespace Emby.YouTubePlugin
{
    public class PluginEntryPoint : IServerEntryPoint
    {
        private readonly YouTubeHomeSectionManager _homeSectionManager;
        private readonly YouTubeFolderWatchStateSynchronizer _folderWatchState;
        private readonly YouTubeCaptionOffGuard _captionOffGuard;
        private readonly IUserManager _userManager;
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly CancellationToken _lifetimeToken;
        private readonly ManualResetEventSlim _pollIdle = new(initialState: true);
        private readonly ILibraryManager? _libraryManager;
        private PersonalYouTubeJobs? _personalJobs;
        private Timer? _pollTimer;
        private readonly YouTubeUploadWatcher _uploads = new();
        private int _pollRunning;
        private int _currentPollMinutes;
        private int _disposed;
        private int _bootstrapHashChecked;
        private static PluginEntryPoint? _current;
        private readonly ResumeSeekCoordinator _resume;
        private readonly PlaylistPollingService _playlists = new();
        private readonly YouTubeImageRepairService _repairs;
        private readonly PersonalYouTubeBootstrap _personal;

        // Static so Plugin.SaveConfiguration can update the hash directly when
        // settings are saved through the UI. Otherwise the next poll would
        // re-detect the same change and trigger a duplicate refresh.
        internal static string LastConfigHash = "";

        private static string ConfigHashPath =>
            Path.Combine(Plugin.DataPath ?? Path.GetTempPath(), "youtube-config-hash.txt");

        public PluginEntryPoint(
            IApplicationHost applicationHost,
            ISessionManager sessionManager,
            ILibraryManager libraryManager,
            IUserDataManager userDataManager,
            IUserManager userManager,
            IUserViewManager userViewManager,
            IChannelManager channelManager,
            MediaBrowser.Model.Tasks.ITaskManager taskManager,
            IHttpServer httpServer,
            IAuthorizationContext authorization,
            IHttpResultFactory personalResults,
            MediaBrowser.Controller.Security.IAuthenticationRepository authentications)
        {
            Plugin.InitializeApplicationHost(applicationHost);
            _libraryManager = libraryManager;
            _userManager = userManager;
            _lifetimeToken = _lifetimeCts.Token;
            _resume = new ResumeSeekCoordinator(sessionManager, userDataManager);
            _repairs = new YouTubeImageRepairService(libraryManager, _lifetimeToken);
            _personal = new PersonalYouTubeBootstrap(userManager, httpServer, authorization, personalResults, authentications);
            _homeSectionManager = new YouTubeHomeSectionManager(userManager, userViewManager, channelManager);
            _folderWatchState = new YouTubeFolderWatchStateSynchronizer(libraryManager, userDataManager, userManager, tasks: taskManager, channels: channelManager);
            _captionOffGuard = new YouTubeCaptionOffGuard(sessionManager);
            PersonalYouTubeItemListGate.InitializeChannels(channelManager, applicationHost.SystemId);
            ChannelRefreshInvoker.Initialize(channelManager);
        }

        public void Run()
        {
            _current = this;
            EmbeddedDependencyLoader.Register();
            _personalJobs = _personal.Start(_libraryManager);
            YouTubeWatchStateScan.Initialize(Plugin.DataPath);
            _folderWatchState.Start();
            PluginUpgradeService.Run();

            // Capture PlaybackInfo before PlaybackStart so resume and
            // "play from beginning" can be told apart reliably.
            PlaybackIntentInterceptor.Install();
            DashboardYouTubePlayerInterceptor.Install();
            YouTubeChannel.LoadShortsProbeCache();
            _resume.LoadCheckpoints();
            _playlists.Load();
            _repairs.Start();
            _resume.Attach();
            _captionOffGuard.Start();

            try
            {
                if (File.Exists(ConfigHashPath))
                    LastConfigHash = File.ReadAllText(ConfigHashPath).Trim();
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] Failed to read config hash: {ex.Message}");
            }

            _currentPollMinutes = Math.Clamp(
                Plugin.Instance?.Options.WatchLaterPollMinutes ?? 3,
                1,
                60);
            _pollTimer = new Timer(
                PollTick,
                null,
                TimeSpan.FromSeconds(10),
                TimeSpan.FromMinutes(_currentPollMinutes));

            _userManager.UserCreated += OnHomeSectionUserChanged;
            _userManager.UserPolicyUpdated += OnHomeSectionUserChanged;
            QueueHomeSectionSync("plugin startup", TimeSpan.FromSeconds(15));
        }

        private void OnHomeSectionUserChanged(
            object? sender,
            GenericEventArgs<User> eventArgs)
        {
            // UserPolicyUpdated is raised before Emby finishes persisting its
            // item-share rows. A short delay makes GetUserViews observe the new
            // channel access instead of immediately reading the old shares.
            QueueHomeSectionSync("user access changed", TimeSpan.FromSeconds(2));
        }

        internal static void RequestHomeSectionSync(
            string reason,
            TimeSpan? delay = null)
        {
            _current?.QueueHomeSectionSync(reason, delay ?? TimeSpan.Zero);
        }

        internal static void RequestFolderWatchStateSync() => _current?._folderWatchState.RequestAll();

        internal static Channel? DefaultLatestRoot(User user, CancellationToken token) =>
            _current?._homeSectionManager.DefaultLatestRoot(user, token);

        private void QueueHomeSectionSync(string reason, TimeSpan delay)
        {
            var cancellationToken = _lifetimeToken;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                    await _homeSectionManager.SyncAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Normal during plugin unload.
                }
                catch (Exception ex)
                {
                    YouTubeChannel.LogPublic(
                        $"[YT] Home row sync ({reason}) failed: {ex.Message}");
                }
            });
        }

        // Called from Plugin.SaveConfiguration so a settings save updates the
        // hash and the running poll interval in one shot. Returns the new hash.
        internal static string MarkConfigSaved(PluginConfiguration config)
        {
            var hash = ComputeConfigHash(config);
            LastConfigHash = hash;
            TrySaveConfigHash(hash);
            _current?.AdjustPollIntervalToConfig(config);
            return hash;
        }

        private void PollTick(object? state)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            if (Interlocked.Exchange(ref _pollRunning, 1) == 1)
                return;

            _pollIdle.Reset();
            if (Volatile.Read(ref _disposed) != 0)
            {
                _pollIdle.Set();
                Interlocked.Exchange(ref _pollRunning, 0);
                return;
            }

            _ = PollTickAsync(_lifetimeToken);
        }

        private async Task PollTickAsync(CancellationToken ct)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var config = Plugin.Instance?.Options;
                if (config == null) return;

                var apiKey = (config.ApiKey ?? "").Trim();
                var watchLaterRaw = (config.WatchLaterPlaylist ?? "").Trim();

                AdjustPollIntervalToConfig(config);

                // Catches the case where the plugin was redeployed without
                // going through SaveConfiguration (e.g. someone edited the XML
                // on disk). We only do this once per process so the poll loop
                // stays focused on playlist change detection.
                if (Interlocked.CompareExchange(ref _bootstrapHashChecked, 1, 0) == 0)
                    await RefreshOnConfigChange(apiKey, config, ct).ConfigureAwait(false);

                await _playlists.PollAsync(apiKey, watchLaterRaw, ct).ConfigureAwait(false);
                await _uploads.PollAsync(config, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Normal during plugin unload or reload.
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] Poll tick failed: {ex.Message}");
            }
            finally
            {
                _pollIdle.Set();
                Interlocked.Exchange(ref _pollRunning, 0);
            }
        }

        private void AdjustPollIntervalToConfig(PluginConfiguration config)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var configured = Math.Clamp(config.WatchLaterPollMinutes, 1, 60);
            if (configured == _currentPollMinutes) return;

            try
            {
                _pollTimer?.Change(TimeSpan.FromMinutes(configured), TimeSpan.FromMinutes(configured));
                _currentPollMinutes = configured;
                YouTubeChannel.LogPublic($"[YT] Auto-refreshed playlist interval updated to {configured} min");
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] Failed to adjust poll interval: {ex.Message}");
            }
        }

        private async Task RefreshOnConfigChange(
            string apiKey,
            PluginConfiguration config,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var currentHash = ComputeConfigHash(config);
            var configChanged = !string.Equals(currentHash, LastConfigHash, StringComparison.Ordinal);

            if (!configChanged)
                return;

            LastConfigHash = currentHash;
            TrySaveConfigHash(currentHash);

            if (string.IsNullOrEmpty(apiKey))
                return;

            ct.ThrowIfCancellationRequested();
            try { YouTubeApi.InvalidateAllCache(); }
            catch (Exception ex) { YouTubeChannel.LogPublic($"[YT] Cache invalidation failed: {ex.Message}"); }

            ct.ThrowIfCancellationRequested();
            await ChannelRefreshInvoker.TriggerRefreshAsync(ChannelRefreshInvoker.ContentRefreshDepth).ConfigureAwait(false);
        }

        private static void TrySaveConfigHash(string currentHash)
        {
            try
            {
                var dir = Path.GetDirectoryName(ConfigHashPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(ConfigHashPath, currentHash);
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] Failed to save config hash: {ex.Message}");
            }
        }

        internal static string ComputeConfigHash(PluginConfiguration c)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var blob = string.Join("|", new[]
            {
                (c.ApiKey ?? "").Trim(),
                (c.SavedItems ?? "").Trim(),
                (c.WatchLaterPlaylist ?? "").Trim(),
                c.ShowRootFoldersAtTopLevel ? "1" : "0",
                c.ShowTrending ? "1" : "0",
                c.ShowCategories ? "1" : "0",
                // Keep the old hash slot so only indexes that excluded Shorts
                // need a content refresh on startup. Personal choices never change it.
                "1",
                (c.TrendingRegion ?? "").Trim(),
                (c.TrendingCategory ?? "").Trim(),
                c.ShowLikeCount ? "1" : "0",
                c.ShowCommentCount ? "1" : "0",
                (c.ChannelSortBy ?? "").Trim(),
                c.MaxChannelVideos.ToString(),
                c.MaxSearchVideos.ToString(),
            });
            return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(blob)));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _personalJobs?.Dispose();
            _resume.Dispose();
            _lifetimeCts.Cancel();
            _captionOffGuard.Dispose();
            if (ReferenceEquals(_current, this))
                _current = null;
            _repairs.Dispose();
            _userManager.UserCreated -= OnHomeSectionUserChanged;
            _userManager.UserPolicyUpdated -= OnHomeSectionUserChanged;
            _folderWatchState.Dispose();

            _pollTimer?.Dispose();
            var pollStopped = _pollIdle.Wait(TimeSpan.FromSeconds(15));
            if (!pollStopped)
                YouTubeChannel.LogPublic("[YT] Playlist poll did not stop within 15 seconds during plugin unload.");
            _playlists.Save();
            if (pollStopped)
                _lifetimeCts.Dispose();
            DashboardYouTubePlayerInterceptor.Uninstall();
            PlaybackIntentInterceptor.Uninstall();
        }
    }
}
