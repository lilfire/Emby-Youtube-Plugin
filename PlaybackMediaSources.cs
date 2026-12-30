using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using static Emby.YouTubePlugin.PlaybackProperties;

namespace Emby.YouTubePlugin
{
    internal static class PlaybackMediaSources
    {
        private static readonly Regex YouTubeVideoIdRegex = new(
            @"(?:youtube\.com/watch\?v=|youtu\.be/|/vi/|[?&]v=)([A-Za-z0-9_-]{6,})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static int _legacyTabletSourceLogsRemaining = 12;

        internal static void StampYouTubeStartTime(
            object? response,
            long startTimeTicks,
            bool includePlayerHints = true)
        {
            var mediaSources = response?.GetType()
                .GetProperty("MediaSources", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(response) as IEnumerable;
            if (mediaSources == null)
                return;

            var changed = 0;
            var seconds = Math.Max(0, startTimeTicks / TimeSpan.TicksPerSecond);
            foreach (var mediaSource in mediaSources)
            {
                if (mediaSource == null)
                    continue;

                var pathProp = mediaSource.GetType()
                    .GetProperty("Path", BindingFlags.Instance | BindingFlags.Public);
                if (pathProp?.CanWrite != true)
                    continue;

                var path = pathProp.GetValue(mediaSource) as string;
                var stampedPath = PatchYouTubeUrl(
                    path,
                    seconds,
                    includePlayerHints);
                if (string.IsNullOrEmpty(stampedPath)
                    || string.Equals(path, stampedPath, StringComparison.Ordinal))
                {
                    continue;
                }

                pathProp.SetValue(mediaSource, stampedPath);
                SetNullableLongProperty(mediaSource, "ContainerStartTimeTicks", startTimeTicks);
                changed++;
            }

            if (changed > 0)
                YouTubeChannel.LogPublic($"[YT] PlaybackInfo media source stamped with YouTube start={seconds}s.");
        }

        private static void LogNativeAndroidTabletLegacySource(PlaybackInfoPatchContext context, string videoId)
        {
            if (_legacyTabletSourceLogsRemaining <= 0)
                return;

            _legacyTabletSourceLogsRemaining--;
            YouTubeChannel.LogPublic(
                $"[YT] PlaybackInfo using official YouTube watch source for native Android tablet. Video={videoId}, Item={context.ItemId}, Client={context.Client}, Device={context.DeviceName}, UA={Shorten(context.UserAgent, 160)}.");
        }

        internal static PlaybackInfoNormalizationResult Normalize(
            object? response,
            string? youTubeVideoId,
            PlaybackInfoPatchContext context)
        {
            var mediaSources = response?.GetType()
                .GetProperty("MediaSources", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(response) as IEnumerable;
            if (mediaSources == null)
                return new PlaybackInfoNormalizationResult(0, 0);

            var changed = 0;
            var nativeDirectPlayDisabled = 0;
            var androidTablet = DeviceClassifier.IsNativeAndroidTablet(context.IsLikelyNativeAndroid,
                context.Client, context.DeviceName, context.UserAgent);
            var androidTv = YouTubeChannel.IsAndroidTvClient(context.Client);
            foreach (var mediaSource in mediaSources)
            {
                if (mediaSource == null)
                    continue;

                var pathProp = mediaSource.GetType()
                    .GetProperty("Path", BindingFlags.Instance | BindingFlags.Public);
                var path = pathProp?.GetValue(mediaSource) as string;

                // The library item is the authoritative source of the video id.
                // Only when that lookup is unavailable do we fall back to a
                // YouTube URL still present on the media source. We never key off
                // a bare id so a non-YouTube item can't be misidentified.
                var videoId = youTubeVideoId;
                if (string.IsNullOrEmpty(videoId))
                {
                    videoId = ExtractYouTubeVideoId(path)
                              ?? ExtractYouTubeVideoId(GetStringProperty(mediaSource, "OriginalPath"))
                              ?? ExtractYouTubeVideoId(GetStringProperty(mediaSource, "DirectStreamUrl"));
                }

                if (string.IsNullOrEmpty(videoId))
                    continue;

                var mediaSourceChanged = false;

                // Rewrite the path to a clean watch URL so the web client's
                // YouTube player canPlayItem() matches and the embed gets the id.
                if (pathProp?.CanWrite == true)
                {
                    var normalizedPath = YouTubeChannel.GetYouTubeWatchUrl(videoId, playerHints: !androidTv);
                    if (!string.IsNullOrEmpty(normalizedPath)
                        && !string.Equals(path, normalizedPath, StringComparison.Ordinal))
                    {
                        pathProp.SetValue(mediaSource, normalizedPath);
                        if (androidTablet)
                            LogNativeAndroidTabletLegacySource(context, videoId);
                        mediaSourceChanged = true;
                    }
                }

                // Existing library items can carry a stored ~40 Mbps bitrate that
                // trips a client's bitrate cap (e.g. iPad web at 4 Mbps) into a
                // transcode it cannot perform for a YouTube watch page.
                if (androidTablet)
                {
                    mediaSourceChanged |= SetBoolProperty(mediaSource, "IsRemote", false);
                    mediaSourceChanged |= SetPropertyToNull(mediaSource, "Bitrate");
                    mediaSourceChanged |= SetPropertyToNull(mediaSource, "ContainerStartTimeTicks");
                }
                else
                {
                    mediaSourceChanged |= SetBoolProperty(mediaSource, "IsRemote", !androidTv);
                    mediaSourceChanged |= SetNumberProperty(mediaSource, "Bitrate", 1_000_000);
                }
                mediaSourceChanged |= SetBoolProperty(mediaSource, "SupportsProbing", false);
                mediaSourceChanged |= SetStringPropertyToNull(mediaSource, "ProbePath");
                mediaSourceChanged |= SetPropertyToNull(mediaSource, "ProbeProtocol");

                if (context.IsLikelyNativeTheater)
                {
                    // Native Theater clients without a browser engine treat Path
                    // as raw video. A YouTube watch URL is HTML, so advertising
                    // direct play here causes MPV/native playback to spin or fail.
                    mediaSourceChanged |= SetBoolProperty(mediaSource, "SupportsDirectPlay", false);
                    mediaSourceChanged |= SetStringPropertyToNull(mediaSource, "DirectStreamUrl");
                    nativeDirectPlayDisabled++;
                }
                else
                {
                    // Browser/webview clients need the source to remain selectable
                    // so their YouTube player can claim the item and embed it.
                    mediaSourceChanged |= SetBoolProperty(mediaSource, "SupportsDirectPlay", true);
                }

                mediaSourceChanged |= SetBoolProperty(mediaSource, "SupportsDirectStream", false);
                mediaSourceChanged |= SetBoolProperty(mediaSource, "SupportsTranscoding", false);
                mediaSourceChanged |= SetBoolProperty(mediaSource, "RequiresOpening", false);
                mediaSourceChanged |= SetBoolProperty(mediaSource, "RequiresClosing", false);
                mediaSourceChanged |= SetBoolProperty(mediaSource, "RequiresLooping", false);

                // YouTube captions are controlled by the official player. Do not
                // expose synthetic streams to Emby: stale virtual selections can
                // otherwise make the iframe turn captions back on.
                mediaSourceChanged |= ClearListProperty(mediaSource, "MediaStreams");
                mediaSourceChanged |= SetPropertyToNull(mediaSource, "DefaultAudioStream");
                mediaSourceChanged |= SetPropertyToNull(mediaSource, "DefaultAudioStreamIndex");
                mediaSourceChanged |= SetNumberProperty(
                    mediaSource,
                    "DefaultSubtitleStreamIndex",
                    -1);
                mediaSourceChanged |= SetPropertyToNull(mediaSource, "VideoStream");

                // Drop any transcode plan Emby attached before we forced direct play.
                mediaSourceChanged |= SetStringPropertyToNull(mediaSource, "TranscodingUrl");
                mediaSourceChanged |= SetStringPropertyToNull(mediaSource, "TranscodingSubProtocol");
                mediaSourceChanged |= SetStringPropertyToNull(mediaSource, "TranscodingContainer");

                if (mediaSourceChanged)
                    changed++;
            }

            return new PlaybackInfoNormalizationResult(changed, nativeDirectPlayDisabled);
        }

        private static string? ExtractYouTubeVideoId(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return null;

            var match = YouTubeVideoIdRegex.Match(value);
            return match.Success ? match.Groups[1].Value : null;
        }

        private static string? PatchYouTubeUrl(
            string? path,
            long? startSeconds,
            bool includePlayerHints = true)
        {
            if (string.IsNullOrWhiteSpace(path)
                || !Uri.TryCreate(path, UriKind.Absolute, out var uri)
                || !IsYouTubeHost(uri.Host))
            {
                return null;
            }

            var queryParts = uri.Query.TrimStart('?')
                .Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p =>
                {
                    var keyEnd = p.IndexOf('=');
                    var key = keyEnd >= 0 ? p.Substring(0, keyEnd) : p;
                    if (startSeconds.HasValue
                        && (string.Equals(key, "t", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(key, "start", StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }

                    if (string.Equals(key, "playsinline", StringComparison.OrdinalIgnoreCase))
                        return false;

                    if (string.Equals(key, "enablejsapi", StringComparison.OrdinalIgnoreCase))
                        return false;

                    return true;
                })
                .ToList();

            if (includePlayerHints)
            {
                queryParts.Add("playsinline=1");
                queryParts.Add("enablejsapi=1");
            }
            if (startSeconds.HasValue)
            {
                var secondsText = startSeconds.Value.ToString(CultureInfo.InvariantCulture);
                queryParts.Add($"t={secondsText}s");
                queryParts.Add($"start={secondsText}");
            }

            var builder = new UriBuilder(uri)
            {
                Query = string.Join("&", queryParts),
                Fragment = string.Empty
            };
            return builder.Uri.ToString();
        }

        private static bool IsYouTubeHost(string host) =>
            host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase);
    }
}
