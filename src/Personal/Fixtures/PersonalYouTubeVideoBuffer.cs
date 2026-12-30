using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Emby.YouTubePlugin;

// Server-internal staging only. A buffered file is not a published native item.
internal sealed class PersonalYouTubeVideoBuffer
{
    internal sealed record BufferedVideo(Guid OwnerUserId, Guid CollectionId, Guid GenerationId,
        long Revision, string VideoId, string Path, long Bytes, string SHA256);
    private readonly string _directory, _downloader, _ffmpeg, _javascript;
    private readonly PersonalYouTubeStore _profiles;
    internal TimeSpan DownloadLimit { get; set; } = TimeSpan.FromMinutes(15);
    internal TimeSpan ProbeLimit { get; set; } = TimeSpan.FromMinutes(5);
    internal PersonalYouTubeVideoBuffer(string directory, string downloader, string ffmpeg, string javascript)
    {
        _directory = System.IO.Path.GetFullPath(directory);
        _profiles = new(_directory);
        _downloader = System.IO.Path.GetFullPath(downloader);
        _ffmpeg = System.IO.Path.GetFullPath(ffmpeg);
        _javascript = System.IO.Path.GetFullPath(javascript);
    }

    // YouTube sometimes refuses one set of media addresses (HTTP 403) and
    // accepts the next. Every attempt looks the video up again in an empty
    // staging directory; all attempts share one time limit.
    internal TimeSpan[] RetryDelays { get; set; } = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8) };
    private sealed class RetryableFailure : Exception
    {
        internal string Code { get; }
        internal RetryableFailure(string code) : base(code) { Code = code; }
    }
    private System.Diagnostics.ProcessStartInfo DownloadCommand(string stage, string videoId, long maxBytes)
        // Never inherit downloader config, browser cookies, shared caches,
        // user filenames or API keys. All executable paths are server-owned.
        => PersonalYouTubeToolProcess.Command(_directory, _downloader, new[] { "--ignore-config", "--no-playlist", "--no-cache-dir", "--no-progress",
            "--js-runtimes", "node:" + _javascript, "--ffmpeg-location", _ffmpeg,
            "--format", "bestvideo[ext=mp4][vcodec^=avc1]+bestaudio[ext=m4a]/best[ext=mp4]",
            "--merge-output-format", "mp4", "--max-filesize", maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--socket-timeout", "20", "--retries", "1", "--output", System.IO.Path.Combine(stage, videoId + ".%(ext)s"),
            "https://www.youtube.com/watch?v=" + videoId });

    internal async Task<BufferedVideo> DownloadAsync(PersonalYouTubeStore.Prepared snapshot,
        PersonalYouTubeCatalog.Page page, string videoId, long maxBytes, CancellationToken cancellationToken)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 0; ; attempt++)
        {
            string code;
            try { return await DownloadOnceAsync(snapshot, page, videoId, maxBytes, DownloadLimit - clock.Elapsed, cancellationToken).ConfigureAwait(false); }
            catch (RetryableFailure failure) { code = failure.Code; }
            if (attempt >= RetryDelays.Length || clock.Elapsed + RetryDelays[attempt] >= DownloadLimit) throw new PersonalYouTubeJobFailure(code);
            await Task.Delay(RetryDelays[attempt], cancellationToken).ConfigureAwait(false);
        }
    }
    private async Task<BufferedVideo> DownloadOnceAsync(PersonalYouTubeStore.Prepared snapshot,
        PersonalYouTubeCatalog.Page page, string videoId, long maxBytes, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        if (maxBytes is < 1024 or > 4L * 1024 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (!_profiles.IsCurrent(snapshot) || page.OwnerUserId != snapshot.OwnerUserId
            || page.CollectionId != snapshot.CollectionId || page.GenerationId != snapshot.GenerationId
            || page.Revision != snapshot.Revision || page.KeyRevision != snapshot.KeyRevision
            || !snapshot.Channels.Contains(page.ChannelId, StringComparer.Ordinal)
            || !Regex.IsMatch(videoId, @"\A[A-Za-z0-9_-]{11}\z") || !page.Videos.Any(video => video.Id == videoId))
            throw new InvalidOperationException("Personal YouTube download source unavailable.");
        foreach (var tool in new[] { _downloader, _ffmpeg, _javascript })
            if (!File.Exists(tool)) throw new PersonalYouTubeJobFailure("MediaToolsUnavailable");

        var stage = System.IO.Path.Combine(_directory, "buffer", snapshot.OwnerUserId.ToString("N"),
            snapshot.CollectionId.ToString("N"), snapshot.GenerationId.ToString("N"), Guid.NewGuid().ToString("N"));
        PersonalYouTubeStorage.CreateDirectory(stage);
        var retained = false;
        try
        {
            var result = await PersonalYouTubeToolProcess.RunAsync(_directory, DownloadCommand(stage, videoId, maxBytes), timeLimit, () =>
                {
                    if (!_profiles.IsCurrent(snapshot)) throw new InvalidOperationException("Personal YouTube profile changed during download.");
                    if (StagedBytes(stage) > maxBytes) throw new PersonalYouTubeJobFailure("VideoTooLarge");
                    if (PersonalYouTubeStorageBudget.FreeBytes(_directory) == 0) throw new PersonalYouTubeJobFailure("StorageFull");
                }, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                var code = FailureCode(result.Error);
                if (code == "YouTubeUnavailable" || code == "YouTubeDownloadBlocked" && result.Error.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase))
                    throw new RetryableFailure(code);
                throw new PersonalYouTubeJobFailure(code);
            }
            var path = System.IO.Path.Combine(stage, videoId + ".mp4");
            // yt-dlp reports a skipped oversized download as success.
            if (!File.Exists(path)) throw new PersonalYouTubeJobFailure(
                (result.Output + result.Error).Contains("larger than max-filesize", StringComparison.OrdinalIgnoreCase) ? "VideoTooLarge" : FailureCode(result.Error));
            PersonalYouTubeStorage.Restrict(path, false);
            if (new FileInfo(path).Length > maxBytes) throw new PersonalYouTubeJobFailure("VideoTooLarge");
            await ValidateAsync(path, cancellationToken).ConfigureAwait(false);
            using var input = File.OpenRead(path);
            using var sha = SHA256.Create();
            var hash = Convert.ToHexString(await sha.ComputeHashAsync(input, cancellationToken).ConfigureAwait(false));
            if (!_profiles.IsCurrent(snapshot)) throw new InvalidOperationException("Personal YouTube profile changed during download.");
            retained = true;
            return new(snapshot.OwnerUserId, snapshot.CollectionId, snapshot.GenerationId, snapshot.Revision,
                videoId, path, input.Length, hash);
        }
        finally
        {
            if (!retained && Directory.Exists(stage))
            {
                // The randomly generated target stays within this owner's staging
                // tree. Reject links before recursively deleting task-owned files.
                if (!System.IO.Path.GetFullPath(stage).StartsWith(_directory + System.IO.Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                    || (File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0
                    || Directory.EnumerateFileSystemEntries(stage, "*", SearchOption.AllDirectories)
                        .Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                    throw new InvalidDataException("Unsafe personal YouTube staging cleanup.");
                Directory.Delete(stage, recursive: true);
            }
        }
    }
    // The downloader renames and removes its own parts during this poll.
    private static long StagedBytes(string stage)
    {
        long total = 0;
        foreach (var file in new DirectoryInfo(stage).EnumerateFiles())
            try { total = checked(total + file.Length); } catch (FileNotFoundException) { }
        return total;
    }
    // The file name and a hash do not make bytes playable. Read the complete
    // container and decode a short part of its streams before publication.
    private async Task ValidateAsync(string path, CancellationToken cancellationToken)
    {
        var probe = await PersonalYouTubeToolProcess.RunAsync(_directory, _ffmpeg, new[] { "-nostdin", "-hide_banner", "-nostats", "-xerror", "-i", path,
            "-map", "0:v", "-map", "0:a?", "-t", "5", "-f", "null", "-",
            "-map", "0:v", "-map", "0:a?", "-c", "copy", "-f", "null", "-" }, ProbeLimit, null, cancellationToken).ConfigureAwait(false);
        var source = probe.Error.IndexOf("Input #0, ", StringComparison.Ordinal);
        var end = source < 0 ? -1 : probe.Error.IndexOf("Stream mapping:", source, StringComparison.Ordinal);
        var header = end < 0 ? "" : probe.Error[source..end];
        // Only the input section is trusted; titles inside a file are one
        // metadata value per line and never start with this stream prefix.
        var streams = Regex.Matches(header, @"^  Stream #0:[0-9]+[^\r\n:]*: (Video|Audio): ([a-z0-9_]+)", RegexOptions.Multiline)
            .Select(match => (Kind: match.Groups[1].Value, Codec: match.Groups[2].Value)).ToArray();
        if (probe.ExitCode != 0 || !Regex.IsMatch(header, @"\AInput #0, (?:[a-z0-9]+,)*mp4[, ]")
            || streams.Count(stream => stream.Kind == "Video") != 1
            || streams.Any(stream => stream.Codec is not ("h264" or "aac")))
            throw new PersonalYouTubeJobFailure("VideoFormatUnsupported");
    }
    // Fixed codes only. The tool's own text is never stored or returned.
    internal static string FailureCode(string error)
    {
        bool Has(params string[] values) => values.Any(value => error.Contains(value, StringComparison.OrdinalIgnoreCase));
        if (Has("No space left on device", "not enough space on the disk")) return "StorageFull";
        if (Has("not a bot", "HTTP Error 429", "Too Many Requests", "rate-limited")) return "YouTubeDownloadBlocked";
        if (Has("Private video", "Sign in to confirm your age", "members-only", "Join this channel", "requires payment", "login required", "age-restricted", "Use --cookies"))
            return "VideoLoginRequired";
        if (Has("live event will begin", "Premieres in", "Premiere will begin", "This live event has ended", "live stream recording is not available")) return "VideoNotReady";
        if (Has("Requested format is not available", "No video formats found", "Only images are available", "DRM protected")) return "VideoFormatUnsupported";
        if (Has("Video unavailable", "This video is unavailable", "has been removed", "no longer available", "account associated with this video has been terminated", "available in your country", "video is not available"))
            return "VideoUnavailable";
        if (Has("getaddrinfo", "Name or service not known", "name resolution", "timed out", "Connection refused", "Connection reset", "Network is unreachable",
            "Failed to establish a new connection", "unreachable host", "Temporary failure", "HTTP Error 5", "Unable to connect")) return "YouTubeUnavailable";
        if (Has("HTTP Error 403")) return "YouTubeDownloadBlocked";
        return "VideoDownloadFailed";
    }
    internal void Release(BufferedVideo video)
    {
        var root = System.IO.Path.Combine(_directory, "buffer", video.OwnerUserId.ToString("N"),
            video.CollectionId.ToString("N"), video.GenerationId.ToString("N"));
        var task = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(video.Path))!;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!System.IO.Path.GetDirectoryName(task)!.Equals(root, comparison)
            || !Guid.TryParseExact(System.IO.Path.GetFileName(task), "N", out _)
            || System.IO.Path.GetFileName(video.Path) != video.VideoId + ".mp4"
            || (Directory.Exists(task) && (File.GetAttributes(task) & FileAttributes.ReparsePoint) != 0)
            || (File.Exists(video.Path) && (File.GetAttributes(video.Path) & FileAttributes.ReparsePoint) != 0))
            throw new InvalidDataException("Unsafe personal buffered file release.");
        if (File.Exists(video.Path)) File.Delete(video.Path);
        if (Directory.Exists(task) && !Directory.EnumerateFileSystemEntries(task).Any()) Directory.Delete(task);
    }
}
