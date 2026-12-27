using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    internal sealed class FragmentGroup
    {
        internal readonly bool NeedsInit;
        internal FragmentGroup(bool needsInit) => NeedsInit = needsInit;
        internal int Started;
        internal readonly TaskCompletionSource<Conversion?> Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static void BindFragmentRequest(Frame frame, FragmentGroup group)
    {
        if (frame.Mode != "HlsBytes") throw Missing();
        var segment = Get(frame.Dto, "SegmentId") as string ?? "";
        var extension = Get(frame.Dto, "SegmentContainer") as string ?? "";
        if (!Regex.IsMatch(segment, @"\A(?:init|[0-9]{1,10})\z")
            || (group.NeedsInit ? extension is not ("mp4" or "m4s") : extension is not ("ts" or "aac") || segment == "init")) throw Missing();
        frame.FragmentName = "output_" + segment + "." + extension;
        frame.Fragments = group;
        frame.FragmentLeader = Interlocked.CompareExchange(ref group.Started, 1, 0) == 0;
        // Start at the beginning even if the client asks for the last segment
        // first. Independent seeks restart TS continuity counters and may
        // overlap audio or select a different keyframe. Share one encoding.
        if (frame.FragmentLeader) Set(frame.Dto, "SegmentId", group.NeedsInit ? "init" : "0");
    }

    // The adaptive variant declares boundaries from duration and interval,
    // before the encoder starts. Stream-copying a long GOP can leave several
    // declared segments without any file. Let the native video encoder place
    // independently decodable keyframes on those boundaries. Leave the
    // legacy playlist (derived from actual output), audio and public jobs alone.
    private static void PrepareAdaptiveVideo(object __0)
    {
        var frame = Current.Value;
        if (frame is not { NativeActive: true, Mode: "HlsBytes", FragmentLeader: true, Source: not null }
            || !HlsUri(frame.Request.RawUrl).AbsolutePath.Contains("/Videos/", StringComparison.OrdinalIgnoreCase)) return;
        if (!frame.Allowed()) throw Missing();
        Set(__0, "AllowVideoStreamCopy", false);
        Set(__0, "BreakOnNonKeyFrames", false);
    }

    private static async Task<object> FragmentResult(Frame frame)
    {
        var group = frame.Fragments ?? throw Missing();
        var parent = await group.Completed.Task.WaitAsync(TimeSpan.FromSeconds(30),
            frame.Request.CancellationToken).ConfigureAwait(false) ?? throw Missing();
        frame.Boundary = "FragmentAuthority";
        if (!frame.Allowed()) throw Missing();
        frame.Boundary = parent.Cancellation.IsCancellationRequested ? "FragmentCancelled" : "FragmentCurrent";
        if (!parent.Current()) throw Missing();
        frame.Boundary = "FragmentLease";
        if (!ReferenceEquals(parent.Lease, frame.Lease) || frame.FragmentName == null
            || (group.NeedsInit && parent.FragmentPlaylist == null)) throw Missing();
        frame.Boundary = "FragmentAttestation";
        var path = Path.Combine(parent.Directory, frame.FragmentName);
        if (_ledger!.Find(parent.Identity.JobItemId)?.Outputs.Any(x => SamePath(path, x.Path)) != true) throw Missing();
        frame.Converted = parent;
        frame.NativeOutput = path;
        frame.FragmentOutput = true;
        frame.Boundary = "FragmentReader";
        if (!frame.FragmentLeader) PrepareCachedHls(frame);
        return await CachedHlsResult(frame).ConfigureAwait(false);
    }

    private static bool IsPrivateAudioHls(object state)
    {
        var frame = Current.Value;
        return frame?.NativeActive == true && frame.Mode is "HlsBytes" or "HlsLive"
            && ReferenceEquals(frame.Converted?.NativeState, state) && frame.Source != null
            && Get(state, "IsVideoRequest") is false && Get(state, "SegmentContainer") is "mp4" or "m4s"
            && HlsUri(frame.Request.RawUrl).AbsolutePath.Contains("/Audio/", StringComparison.OrdinalIgnoreCase);
    }

    private static string HlsMediaType(Frame frame, string path, string original)
    {
        if (Path.GetExtension(path) == ".aac") return "audio/aac";
        if (Path.GetExtension(path) is not (".mp4" or ".m4s")) return original;
        return HlsUri(frame.Request.RawUrl).AbsolutePath.Contains("/Audio/", StringComparison.OrdinalIgnoreCase)
            ? "audio/mp4" : "video/mp4";
    }

    // For fMP4 Emby may omit the last callback even after FFmpeg exits with
    // code zero. Require the closed native VOD playlist, its init file and
    // an exact contiguous on-disk media set. Do not forward paths or arbitrary
    // directives from that file. The caller freezes and attests the set next.
    private static bool FinalizeFragmentPlaylist(Conversion conversion, HashSet<string> media, HashSet<string> completed)
    {
        const string init = "output_init.mp4";
        var directory = conversion.Directory;
        if (media.Count is 0 or > 8191 || !File.Exists(Path.Combine(directory, init))) return false;
        PersonalYouTubeSyncLedger.NoLinks(conversion.Path);
        using var file = new FileStream(conversion.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 1048576) throw Missing();
        var bytes = new byte[(int)file.Length];
        for (var offset = 0; offset < bytes.Length;)
        {
            int count = file.Read(bytes, offset, bytes.Length - offset);
            if (count == 0) throw Missing();
            offset += count;
        }
        if (file.ReadByte() != -1) throw Missing();
        var lines = new UTF8Encoding(false, true).GetString(bytes).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 5 || lines[0] != "#EXTM3U" || lines[^1] != "#EXT-X-ENDLIST") return false;
        if (lines.Count(line => Regex.IsMatch(line, @"\A#EXT-X-MAP:URI=""(?:[^""]*/)?output_init\.mp4""\z")) != 1) throw Missing();
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var culture = CultureInfo.InvariantCulture;
        var prefix = "hls/" + conversion.Identity.JobItemId.ToString(culture) + "/";
        var builder = new StringBuilder();
        long? first = null;
        double? duration = null;
        double longest = 0;
        string? last = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                if (duration.HasValue || !double.TryParse(line[8..].TrimEnd(','), NumberStyles.AllowDecimalPoint, culture, out var value)
                    || value is <= 0 or > 86400 || !double.IsFinite(value)) throw Missing();
                longest = Math.Max(value, longest);
                duration = value;
                continue;
            }
            if (line[0] == '#') continue;
            var name = line[(line.LastIndexOf('/')+1)..];
            var match = Regex.Match(name, @"\Aoutput_([0-9]{1,10})\.(?:mp4|m4s)\z");
            if (duration == null || !match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None, culture, out var index)) throw Missing();
            first ??= index;
            if (first + declared.Count != index || !declared.Add(name) || !media.Contains(name)) throw Missing();
            last = name;
            builder.Append("#EXTINF:").Append(duration.Value.ToString("0.######", culture)).Append(",\n")
                .Append(prefix).Append(name).Append('\n');
            duration = null;
        }
        if (last == null || duration.HasValue || !declared.SetEquals(media)) throw Missing();
        if (!completed.IsSubsetOf(media) || media.Any(name => name != last && !completed.Contains(name))) return false;
        foreach (var name in media.Append(init))
        {
            string path = Path.Combine(directory, name);
            PersonalYouTubeSyncLedger.NoLinks(path);
            if (new FileInfo(path).Length <= 0) return false;
        }
        conversion.FragmentPlaylist = "#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:" + Math.Ceiling(longest).ToString(culture)
            + "\n#EXT-X-MEDIA-SEQUENCE:" + first!.Value.ToString(culture)
            + "\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MAP:URI=\"" + prefix + init + "\"\n" + builder + "#EXT-X-ENDLIST\n";
        return true;
    }
}
