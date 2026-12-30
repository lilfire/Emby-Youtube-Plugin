using System.Diagnostics;
using System.Globalization;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    private static bool SubtitleManifest(Frame frame) => frame.Dto.GetType().FullName
        is "Emby.Server.MediaEncoding.Api.Hls.GetSubtitlePlaylist" or "Emby.Server.MediaEncoding.Api.Hls.GetLiveSubtitlePlaylist";

    // These private sources are finite, publisher-attested MP4s. For an
    // embedded text track, provide one protected WebVTT segment covering the
    // entire timeline. No external subtitle or native cache path is accepted.
    private static long EmbeddedTrack(Frame frame, int index)
    {
        if (index < 0 || !frame.Allowed() || frame.Source == null) throw Missing();
        var item = _library!.GetItemById(frame.ItemId);
        if (item is not Video || item.RunTimeTicks is not long ticks || ticks <= 0
            || !SamePath(item.Path, frame.Source.Path)) throw Missing();
        var selected = item.GetMediaStreams().SingleOrDefault(stream => stream.Index == index);
        if (selected == null || selected.Type != MediaStreamType.Subtitle || selected.IsExternal
            || !string.IsNullOrEmpty(selected.Path) || selected.Codec is not ("mov_text" or "webvtt" or "subrip")) throw Missing();
        return ticks;
    }

    private static Task<object> SubtitlePlaylist(Frame frame)
    {
        frame.Boundary = "EmbeddedSubtitlePlaylist";
        if (Get(frame.Dto, "CurrentSubtitleStreamIndex") is not int index) throw Missing();
        if (frame.Dto.GetType().Name == "GetLiveSubtitlePlaylist")
        {
            // A live subtitle request must join a real protected HLS session
            // on this credential, item and generation. A supplied ID is not
            // authority to read a native job by its filename.
            var session = HlsReferences.Values.Select(r => r.Session).FirstOrDefault(s =>
                s.Lease?.Consumer == frame.Consumer && s.Credential.Same(frame.Credential)
                && s.Source == frame.Source && s.Current()) ?? throw Missing();
            frame.HlsSession = session;
            frame.Lease = session.Lease;
        }
        var ticks = EmbeddedTrack(frame, index);
        frame.CaptionIndex = index;
        var duration = TimeSpan.FromTicks(ticks).TotalSeconds;
        var culture = CultureInfo.InvariantCulture;
        var playlist = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:" + Math.Ceiling(duration).ToString(culture)
            + "\n#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:" + duration.ToString("0.######", culture)
            + ",\nhls1/subs/0.vtt?CurrentSubtitleStreamIndex=" + index.ToString(culture)
            + "&PlaySessionId=" + frame.Consumer + "\n#EXT-X-ENDLIST\n";
        return Task.FromResult<object>(_results!.GetResult(frame.Request, Encoding.UTF8.GetBytes(playlist),
            "application/vnd.apple.mpegurl", new Dictionary<string,string> { ["Cache-Control"] = "no-store, private" }));
    }

    private static async Task<object> CaptionResult(Frame frame)
    {
        frame.Boundary = "EmbeddedSubtitleConversion";
        var index = frame.CaptionIndex ?? throw Missing();
        EmbeddedTrack(frame, index);
        var source = frame.Source ?? throw Missing();
        var encoder = Plugin.ResolveService<IFfmpegManager>()?.FfmpegConfiguration?.EncoderPath ?? throw Missing();
        if (!Path.IsPathFullyQualified(encoder) || !File.Exists(encoder)) throw Missing();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(frame.Request.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        using var input = PersonalYouTubeVideoSource.Freeze(_directory!, frame.Credential.UserId, source.SourceId,
            source.Path, frame.Allowed, token, frame.Request);
        using var process = new Process { StartInfo = new ProcessStartInfo(encoder) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
        foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file,pipe", "-f", "mov",
            "-i", input.NativePath, "-map", "0:" + index.ToString(CultureInfo.InvariantCulture), "-vn", "-an",
            "-c:s", "webvtt", "-f", "webvtt", "pipe:1" }) process.StartInfo.ArgumentList.Add(arg);
        if (!input.MetadataCurrent() || !process.Start()) throw Missing();
        using var content = new MemoryStream();
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            var read = ReadCaption(process.StandardOutput.BaseStream, content, token);
            var finish = Task.WhenAll(read, errors, process.WaitForExitAsync(token));
            while (!finish.IsCompleted)
            {
                if (!input.MetadataCurrent() || read.IsFaulted) throw Missing();
                await Task.WhenAny(finish, Task.Delay(100, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            await finish.ConfigureAwait(false);
            if (process.ExitCode != 0 || !input.MetadataCurrent()) throw Missing();
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        var bytes = content.ToArray();
        if (bytes.Length < 7 || !Encoding.UTF8.GetString(bytes, 0, 6).Equals("WEBVTT", StringComparison.Ordinal)) throw Missing();
        EmbeddedTrack(frame, index);
        return HlsBody(frame, bytes, "text/vtt; charset=utf-8");
    }

    private static async Task ReadCaption(Stream source, Stream output, CancellationToken token)
    {
        var buffer = new byte[65536];
        while (true)
        {
            var count = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0) break;
            if (output.Length + count > PersonalYouTubeAssetAttestations.MaxAssetBytes) throw Missing();
            output.Write(buffer, 0, count);
        }
    }
}
