namespace Emby.YouTubePlugin
{
    internal static class PluginUpgradeService
    {
        internal static void Run()
        {
            // If the plugin DLL was updated, wipe transient caches automatically
            // so users don't have to clear them by hand. Persistent plugin
            // state stays intact: config hash, quota, logs and resume
            // checkpoints are not cache files. Runs BEFORE LoadShortsProbeCache
            // so stale probe cache entries can't sneak back into memory.
            var upgradeRefreshQueued = WipeCachesIfPluginUpgraded();
            EnsureChannelSurfaceMigration(upgradeRefreshQueued);
        }

        private static string PluginVersionStampPath =>
            Path.Combine(Plugin.DataPath ?? Path.GetTempPath(), "youtube-plugin-version.txt");

        private const string PluginBuildRevision = "2.0.8.11-resume-player-lifecycle-20260908";

        // Wipes transient caches when the installed plugin version differs
        // from the one we recorded last time. Saves the user from having to
        // clear caches by hand after every upgrade. Library items are NOT
        // touched.
        private static string ChannelSurfaceStampPath =>
            Path.Combine(Plugin.DataPath ?? Path.GetTempPath(), "youtube-channel-surface-v4.txt");

        private const string ChannelSurfaceStamp = "youtube-channel-video-shorts-live-folders";

        private static bool WipeCachesIfPluginUpgraded()
        {
            try
            {
                var version = typeof(PluginEntryPoint).Assembly.GetName().Version?.ToString() ?? "0";
                var current = version + "|" + PluginBuildRevision;
                string? previous = null;
                var stampPath = PluginVersionStampPath;
                try
                {
                    if (File.Exists(stampPath))
                        previous = File.ReadAllText(stampPath).Trim();
                }
                catch { }

                if (string.Equals(previous, current, StringComparison.Ordinal))
                    return false;

                YouTubeChannel.LogPublic($"[YT] Plugin version changed ({previous ?? "<none>"} -> {current}); wiping caches.");

                var cacheDir = Plugin.CachePath;
                if (!string.IsNullOrEmpty(cacheDir) && Directory.Exists(cacheDir))
                {
                    try { Directory.Delete(cacheDir, recursive: true); }
                    catch (Exception ex) { YouTubeChannel.LogPublic($"[YT] Failed to delete cache dir: {ex.Message}"); }
                    try { Directory.CreateDirectory(cacheDir); } catch { }
                }

                var dataDir = Plugin.DataPath;
                if (!string.IsNullOrEmpty(dataDir) && Directory.Exists(dataDir))
                {
                    var legacyShortsProbe = Path.Combine(dataDir, "shorts-probe-cache.json");
                    try { if (File.Exists(legacyShortsProbe)) File.Delete(legacyShortsProbe); } catch { }
                }

                try { File.WriteAllText(stampPath, current); }
                catch (Exception ex) { YouTubeChannel.LogPublic($"[YT] Failed to write plugin version stamp: {ex.Message}"); }

                // Trigger a shallow channel refresh in the background so the
                // channel root updates after an upgrade. Wait long enough that
                // Emby's startup metadata queue has had a chance to settle.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMinutes(2)).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(Plugin.Instance?.Options.ApiKey))
                        {
                            YouTubeChannel.LogPublic("[YT] Skipping post-upgrade channel refresh; API key is not configured.");
                            return;
                        }

                        const int refreshDepth = ChannelRefreshInvoker.RootRefreshDepth;

                        YouTubeChannel.LogPublic(
                            $"[YT] Triggering post-upgrade channel refresh (depth {refreshDepth})");
                        // Yield to any channel scan Emby is already running near
                        // startup; an active scan already runs the new filtering code.
                        await ChannelRefreshInvoker.TriggerRefreshAsync(
                            refreshDepth, skipIfScanActive: true).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        YouTubeChannel.LogPublic($"[YT] Post-upgrade refresh failed: {ex.Message}");
                    }
                });
                return true;
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] WipeCachesIfPluginUpgraded failed: {ex.Message}");
                return false;
            }
        }

        private static void EnsureChannelSurfaceMigration(bool upgradeRefreshAlreadyQueued)
        {
            try
            {
                var stampPath = ChannelSurfaceStampPath;
                try
                {
                    if (File.Exists(stampPath)
                        && string.Equals(File.ReadAllText(stampPath).Trim(), ChannelSurfaceStamp, StringComparison.Ordinal))
                        return;
                }
                catch { }

                if (upgradeRefreshAlreadyQueued)
                {
                    TryWriteChannelSurfaceStamp(stampPath);
                    YouTubeChannel.LogPublic("[YT] Channel surface migration covered by post-upgrade refresh.");
                    return;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(75)).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(Plugin.Instance?.Options.ApiKey))
                        {
                            YouTubeChannel.LogPublic("[YT] Skipping channel surface refresh; API key is not configured.");
                            return;
                        }

                        YouTubeChannel.LogPublic("[YT] Triggering channel surface refresh");
                        await ChannelRefreshInvoker.TriggerRefreshAsync(skipIfScanActive: true).ConfigureAwait(false);
                        TryWriteChannelSurfaceStamp(stampPath);
                    }
                    catch (Exception ex)
                    {
                        YouTubeChannel.LogPublic($"[YT] Channel surface refresh failed: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] EnsureChannelSurfaceMigration failed: {ex.Message}");
            }
        }

        private static void TryWriteChannelSurfaceStamp(string stampPath)
        {
            try { File.WriteAllText(stampPath, ChannelSurfaceStamp); }
            catch (Exception ex) { YouTubeChannel.LogPublic($"[YT] Failed to write channel surface stamp: {ex.Message}"); }
        }
    }
}
