using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    private const string HlsReferenceParameter = "PersonalHlsReference";
    internal sealed class HlsSession
    {
        internal readonly Credential Credential;
        internal readonly PersonalYouTubeSourceAttestations.Entry Source;
        internal readonly object Gate = new();
        internal LiveLease? Lease;
        internal long LastUsed = DateTimeOffset.UtcNow.UtcTicks;
        internal HlsSession(Credential credential, PersonalYouTubeSourceAttestations.Entry source) { Credential = credential; Source = source; }
        internal bool Current() => DateTimeOffset.UtcNow.UtcTicks - Interlocked.Read(ref LastUsed) <= TimeSpan.FromMinutes(2).Ticks
            && SourceCurrent(Source, Credential) && (Lease == null || Lease.Current());
    }
    private sealed record HlsReference(HlsSession Session, string Target, Conversion? OutputOwner = null, string? OutputPath = null,
        FragmentGroup? Fragments = null, int? CaptionIndex = null);
    private static readonly ConcurrentDictionary<string, HlsReference> HlsReferences = new(StringComparer.Ordinal);
    private static bool HlsManifest(object dto) => dto.GetType().FullName is
        "Emby.Server.MediaEncoding.Api.Hls.GetMasterHlsVideoPlaylist"
        or "Emby.Server.MediaEncoding.Api.Hls.GetMasterHlsAudioPlaylist"
        or "Emby.Server.MediaEncoding.Api.Hls.GetVariantHlsVideoPlaylist"
        or "Emby.Server.MediaEncoding.Api.Hls.GetSubtitlePlaylist"
        or "Emby.Server.MediaEncoding.Api.Hls.GetLiveSubtitlePlaylist";
    private static bool HlsLive(object dto) => dto.GetType().FullName == "Emby.Server.MediaEncoding.Api.Hls.GetLiveHlsStream";
    private static bool HlsLegacy(object dto) => dto.GetType().FullName == "Emby.Server.MediaEncoding.Api.Hls.GetHlsVideoSegmentLegacy";
    private static bool HlsSegment(object dto) => dto.GetType().FullName is
        "Emby.Server.MediaEncoding.Api.Hls.GetHlsSegment" or "Emby.Server.MediaEncoding.Api.Hls.GetHlsVideoSegmentLegacy";
    private static bool HlsTransport(object dto) => HlsManifest(dto) || HlsSegment(dto) || HlsLive(dto);
    private static readonly Uri HlsOrigin = new("http://personal.invalid");
    private static Uri HlsUri(string value, string? basis = null)
    {
        var parent = basis == null ? HlsOrigin : new Uri(HlsOrigin, basis);
        var uri = new Uri(parent, value);
        // Private manifests contain local native references only. Never turn
        // a native external URI into a credential-bearing private offer.
        if (uri.Scheme != HlsOrigin.Scheme || uri.Authority != HlsOrigin.Authority
            || !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath.StartsWith("//", StringComparison.Ordinal)
            || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath.Contains('%')) throw Missing();
        return uri;
    }
    private static bool HlsAuthenticationKey(string key) => key.Equals("api_key", StringComparison.OrdinalIgnoreCase)
        || key.Equals("X-Emby-Token", StringComparison.OrdinalIgnoreCase);
    private static string HlsTarget(Uri uri)
    {
        var pairs = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)).Select(pair => (Key: WebUtility.UrlDecode(pair[0]),
                Value: WebUtility.UrlDecode(pair.Length == 2 ? pair[1] : "")))
            .Where(pair => !pair.Key.Equals(HlsReferenceParameter, StringComparison.OrdinalIgnoreCase)
                && !HlsAuthenticationKey(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).ThenBy(pair => pair.Value, StringComparer.Ordinal);
        return uri.AbsolutePath + "?" + string.Join("&", pairs.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
    }
    private static void ValidateHlsReference(Frame frame)
    {
        var token = frame.Request.QueryString[HlsReferenceParameter];
        if (string.IsNullOrEmpty(token))
        {
            // Segment requests must derive from a manifest for this exact
            // owner/device credential and publication generation.
            if (HlsSegment(frame.Dto)) throw Missing();
            return;
        }
        if (!HlsReferences.TryGetValue(token, out var reference) || !reference.Session.Current()
            || !reference.Session.Credential.Same(frame.Credential) || reference.Session.Source != frame.Source
            || reference.Target != HlsTarget(HlsUri(frame.Request.RawUrl))) throw Missing();
        frame.HlsSession = reference.Session;
        if (reference.CaptionIndex is int track)
        {
            if (frame.Mode != "HlsBytes" || Get(frame.Dto, "SegmentContainer") as string != "vtt"
                || Get(frame.Dto, "SegmentId") as string != "0") throw Missing();
            frame.CaptionIndex = track;
            frame.Lease = reference.Session.Lease;
        }
        if (reference.Fragments != null) BindFragmentRequest(frame, reference.Fragments);
        if (HlsLegacy(frame.Dto))
        {
            if (reference.OutputOwner?.Current() != true || reference.OutputPath == null) throw Missing();
            frame.Converted = reference.OutputOwner; frame.NativeOutput = reference.OutputPath;
        }
        Interlocked.Exchange(ref reference.Session.LastUsed, DateTimeOffset.UtcNow.UtcTicks);
    }
    private static LiveLease HlsLease(Frame frame)
    {
        var session = frame.HlsSession ?? throw Missing();
        using (PersonalYouTubeTransferLease.EnterMonitor(session.Gate, frame.Request.CancellationToken))
        {
            if (!session.Current()) throw Missing();
            return session.Lease ??= CreateFileLease(session.Source, session.Credential, frame.Consumer, frame.Request.CancellationToken);
        }
    }
    private static object CompleteHlsManifest(Frame frame, object result, string? nativePlaylist = null)
    {
        frame.Boundary = "HlsManifestShape";
        if (result.GetType().FullName != "Emby.Server.Implementations.HttpServer.StreamWriter"
            || result.GetType().GetField("SourceBytes", All)?.GetValue(result) is not ReadOnlyMemory<byte> bytes
            || frame.Source == null) throw Missing();
        // Native master-playlist HEAD has metadata but no playlist body to
        // rewrite. Issue no references; retain source authority on the writer.
        if (bytes.IsEmpty && frame.Mode == "HlsManifest" && frame.Request.Verb == "HEAD"
            && frame.Lease == null && frame.Converted == null && frame.Allowed()) return result;
        if (bytes.Length is <= 0 or > 1048576) throw Missing();
        var playlist = nativePlaylist ?? new UTF8Encoding(false, true).GetString(bytes.Span);
        if (!playlist.StartsWith("#EXTM3U", StringComparison.Ordinal)) throw Missing();
        var session = frame.HlsSession ??= new(frame.Credential, frame.Source);
        var issued = new List<string>();
        FragmentGroup? fragments = null;
        string Reference(string value)
        {
            if (issued.Count >= 8192) throw Missing();
            var uri = HlsUri(value, frame.Request.RawUrl);
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            var offset = parts.Length > 0 && parts[0].Equals("emby", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (parts.Length < offset + 3 || parts[offset] is not ("Videos" or "Audio")
                || _access!.ResolveInternalId(parts[offset + 1]) != frame.ItemId) throw Missing();
            var token = Opaque("pythls_");
            Conversion? outputOwner = null; string? outputPath = null;
            if (frame.Mode == "HlsLive" && parts.Length == offset + 5 && parts[offset + 2] == "hls")
            {
                outputOwner = frame.Converted ?? throw Missing();
                outputPath = Path.Combine(outputOwner.Directory, parts[^1]);
                if (!outputOwner.Current() || _ledger!.Find(outputOwner.Identity.JobItemId)?.Outputs
                    .Any(output => SamePath(output.Path, outputPath)) != true) throw Missing();
            }
            var fragment = parts.Length == offset + 5 && parts[offset+2] == "hls1" && parts[offset+3] == "main"
                && Regex.IsMatch(parts[^1], @"\A(?:(?:init|[0-9]{1,10})\.(?:mp4|m4s)|[0-9]{1,10}\.(?:ts|aac))\z");
            if (!HlsReferences.TryAdd(token, new(session, HlsTarget(uri), outputOwner, outputPath,
                fragment ? fragments ??= new FragmentGroup(Path.GetExtension(parts[^1]) is ".mp4" or ".m4s") : null, frame.CaptionIndex))) throw Missing();
            issued.Add(token);
            // Query-only players send no authentication headers on their next
            // request. Keep an explicitly supplied, validated query credential
            // on the same server only. Never promote a header to a URL, nor
            // trust credentials or a previous reference in native output.
            var parameters = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(pair => {
                    var key = WebUtility.UrlDecode(pair.Split('=', 2)[0]);
                    return !HlsAuthenticationKey(key) && !key.Equals(HlsReferenceParameter, StringComparison.OrdinalIgnoreCase);
                }).ToList();
            var supplied = frame.Request.QueryString["api_key"] ?? frame.Request.QueryString["X-Emby-Token"];
            if (!string.IsNullOrEmpty(supplied))
            {
                if (supplied != frame.Credential.Token) throw Missing();
                parameters.Add("api_key=" + Uri.EscapeDataString(supplied));
            }
            parameters.Add(HlsReferenceParameter + "=" + token);
            return uri.AbsolutePath + "?" + string.Join("&", parameters);
        }
        try
        {
            var rewritten = string.Join("\n", playlist.Split('\n').Select(line => {
                var clean = line.TrimEnd('\r');
                if (clean.Length == 0) return clean;
                if (clean[0] != '#') return Reference(clean);
                return Regex.Replace(clean, "URI=\"([^\"]+)\"", match => "URI=\"" + Reference(match.Groups[1].Value) + "\"");
            }));
            if (!frame.Allowed()) throw Missing();
            return HlsBody(frame, Encoding.UTF8.GetBytes(rewritten), "application/vnd.apple.mpegurl");
        }
        catch { foreach (var token in issued) HlsReferences.TryRemove(token, out _); throw; }
    }
    private static object HlsBody(Frame frame, byte[] bytes, string contentType)
    {
        if (frame.Request.Verb == "HEAD")
            return _results!.GetResult(frame.Request, Array.Empty<byte>(), contentType,
                new Dictionary<string, string> { ["Cache-Control"] = "no-store, private",
                    ["Content-Length"] = bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        // Do not retain the mutation lock behind a slow playlist or caption
        // client. The actual response stream checks authority every 64 KiB.
        var reader = new LiveReader(new MemoryStream(bytes, writable: false), bytes.LongLength, frame, false);
        frame.HlsBodyReader = reader;
        var writer = _results!.GetResult(frame.Request, (Stream)reader, contentType,
            new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
        if (writer.GetType().FullName != "Emby.Server.Implementations.HttpServer.StreamWriter"
            || writer.GetType().GetField("SourceStream", All)?.GetValue(writer) is not MediaBrowser.Model.IO.StreamHandler handler
            || !ReferenceEquals(handler.Stream, reader)) throw Missing();
        return writer;
    }
    private static void CaptureLivePlaylist(object __instance, object __0, object __1, string __2, int __3, System.Reflection.MethodBase __originalMethod)
    {
        var frame = Current.Value;
        if (frame?.NativeActive != true || frame.Mode != "HlsLive") return;
        var conversion = frame.Converted ?? throw Missing();
        if (!frame.Allowed() || !ReferenceEquals(conversion.NativeState, __0) || !ReferenceEquals(conversion.NativeJob, __1)
            || !SamePath(__2, conversion.Path)) throw Missing();
        frame.NativeHlsPlaylist ??= () => (string)((System.Reflection.MethodInfo)__originalMethod).Invoke(__instance, new[] { __0, __1, __2, (object)__3 })!;
    }
    private static bool BeforeFiniteHlsWait(object __0, CancellationToken __2, ref Task __result)
    {
        var frame = Current.Value;
        if (frame?.NativeActive != true || frame.Mode != "HlsLive") return true;
        if (frame.Converted is not { } conversion || !ReferenceEquals(conversion.NativeJob, __0)) throw Missing();
        // Native waits for three segments even after a short finite file has
        // completed with fewer. This transport freezes completed native output
        // before delivery, so the native process exit is the useful boundary.
        __result = WaitForFiniteHls(frame, __2); return false;
    }
    private static async Task WaitForFiniteHls(Frame frame, CancellationToken token)
    {
        var conversion = frame.Converted ?? throw Missing();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!frame.Allowed() || !conversion.Current(false) || DateTimeOffset.UtcNow >= deadline) throw Missing();
            if (Get(conversion.NativeJob, "HasExited") is true)
            {
                var runner = Get(conversion.NativeJob, "EncodingRunner") ?? throw Missing();
                if (Get(runner, "LastExitCode") is int exit && exit != 0) throw Missing();
                if (Get(runner, "IsRunning") is false && Get(runner, "LastExitCode") is 0 && NativeHlsFilesFinalized(conversion)) return;
            }
            await Task.Delay(50, conversion.Cancellation.Token).ConfigureAwait(false);
        }
    }
    private static bool NativeHlsFilesFinalized(Conversion conversion)
    {
        // HasExited is only a native flag. Segment rename/metadata callbacks
        // must also be visible before freezing the complete output set.
        var files = Directory.GetFiles(conversion.Directory);
        if (!files.Any(path => SamePath(path, conversion.Path)) || files.Any(path => path.EndsWith(".tmp", StringComparison.Ordinal))) return false;
        var media = files.Select(Path.GetFileName).OfType<string>().Where(name =>
            Regex.IsMatch(name, "\\Aoutput_[0-9]{1,10}\\.(?:ts|aac|mp4|m4s)\\z")).ToHashSet(StringComparer.Ordinal);
        var rows = conversion.NativeJob!.GetType().GetMethod("GetCompletedSegments", All)!.Invoke(conversion.NativeJob, null) as Array ?? throw Missing();
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in rows)
        {
            var segment = Get(pair, "Value") ?? throw Missing();
            if (Number(Get(segment, "SegmentType") ?? throw Missing()) != 0) continue;
            var filename = Get(segment, "Filename") as string ?? throw Missing();
            if (filename != Path.GetFileName(filename)) throw Missing();
            completed.Add(filename);
        }
        if (Get(conversion.NativeState, "SegmentContainer") is "mp4" or "m4s")
            return FinalizeFragmentPlaylist(conversion, media, completed);
        return media.Count > 0 && media.SetEquals(completed);
    }
    private static async Task<object> CompleteLiveHls(Frame frame, object result)
    {
        var conversion = frame.Converted ?? throw Missing();
        frame.NativeOutput = conversion.Path;
        await FreezeHlsSegment(frame).ConfigureAwait(false);
        var text = conversion.FragmentPlaylist ?? frame.NativeHlsPlaylist?.Invoke() ?? throw Missing();
        return CompleteHlsManifest(frame, result, text);
    }
    private static void PrepareCachedHls(Frame frame)
    {
        var output = frame.NativeOutput ?? throw Missing();
        if (frame.Converted?.Current() != true || frame.Lease == null) throw Missing();
        frame.FileScope = PersonalYouTubeStaticSourceGate.Begin(frame.Request,
            path => frame.Allowed() && frame.Converted.Current() && SamePath(path, output),
            (path, offset, count, token) => OpenCachedHls(frame, path, offset, count, token));
    }
    private static Task<object> CachedHlsResult(Frame frame) => _results!.GetStaticFileResult(frame.Request,
        new MediaBrowser.Controller.Net.StaticFileResultOptions { Path = frame.NativeOutput!,
            ContentType = HlsMediaType(frame, frame.NativeOutput!, "video/mp2t"),
            ResponseHeaders = new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" } });
    private static Task<MediaBrowser.Model.IO.StreamHandler> OpenCachedHls(Frame frame, string path, long offset, long count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parent = frame.Converted ?? throw Missing();
        if (!frame.Allowed() || !parent.Current() || frame.NativeOutput == null || !SamePath(path, frame.NativeOutput)) throw Missing();
        var output = _ledger!.Find(parent.Identity.JobItemId)?.Outputs.SingleOrDefault(output => SamePath(path, output.Path)) ?? throw Missing();
        var frozen = PersonalYouTubeSyncInput.Create(path, output.Length, output.Sha256, Path.Combine(parent.Directory, ".private-inputs"),
            () => frame.Allowed() && parent.OutputCurrent(frame.Lease), token);
        Stream? stream = null;
        try
        {
            stream = frozen.OpenRead(token);
            if (offset < 0 || offset > stream.Length || stream.Length != output.Length) throw Missing();
            stream.Position = offset;
            var size = count > 0 ? Math.Min(count, stream.Length - offset) : stream.Length - offset;
            Interlocked.Increment(ref _reads);
            return Task.FromResult(new MediaBrowser.Model.IO.StreamHandler { Stream = new LiveReader(stream, size, frame, false, frozen),
                Length = size, TotalLength = output.Length });
        }
        catch { stream?.Dispose(); frozen.Dispose(); throw; }
    }
    private static bool HlsOutputAllowed(Frame frame, string path)
    {
        if (!frame.Allowed() || frame.Converted is not { } conversion || !conversion.Current(false)) return false;
        if (frame.FragmentOutput) return conversion.Current() && frame.NativeOutput != null && SamePath(path, frame.NativeOutput);
        if (conversion.Input != null && SamePath(path, conversion.Input.NativePath)) return true;
        var segment = Get(frame.Dto, "SegmentId") as string ?? "";
        if (!Regex.IsMatch(segment, "\\A(?:init|[0-9]{1,10})\\z")) return false;
        var extension = Get(frame.Dto, "SegmentContainer") as string ?? "";
        if (extension is not ("ts" or "mp4" or "m4s" or "aac")) return false;
        var expected = Path.Combine(conversion.Directory, "output_" + segment + "." + extension);
        if (!SamePath(path, expected)) return false;
        frame.NativeOutput = path;
        return true;
    }
    private static async Task<MediaBrowser.Model.IO.StreamHandler> OpenHlsInput(Frame frame, string path, long offset, long count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!HlsOutputAllowed(frame, path)) throw Missing();
        if (frame.FragmentOutput) return await OpenCachedHls(frame, path, offset, count, token).ConfigureAwait(false);
        await FreezeHlsSegment(frame).ConfigureAwait(false);
        var input = frame.Converted!.Input!;
        return await OpenLiveInput(frame, frame.Lease!, input.NativePath, offset, count, token, SamePath(path, input.NativePath)).ConfigureAwait(false);
    }
    private static async Task FreezeHlsSegment(Frame frame)
    {
        var conversion = frame.Converted ?? throw Missing();
        if (conversion.Ready) { if (!conversion.Current()) throw Missing(); return; }
        if (frame.NativeOutput == null || conversion.NativeJob == null) throw Missing();
        frame.Boundary = "HlsEncoderExit";
        if (conversion.RestoreSegmentMode)
        {
            // The native request has resolved the init file. Verify the
            // callback list again, not the workaround's directory listing.
            Set(conversion.NativeJob, "RequiresSegmentCompleteWorkaround", false);
            conversion.RestoreSegmentMode = false;
        }
        await WaitForFiniteHls(frame, conversion.Cancellation.Token).ConfigureAwait(false);
        var runner = Get(conversion.NativeJob, "EncodingRunner") ?? throw Missing();
        if (Get(runner, "IsRunning") is not false || Get(runner, "LastExitCode") is not int exit || exit != 0) throw Missing();
        frame.Boundary = "HlsSegmentFreeze";
        string digest;
        using (var file = new FileStream(frame.NativeOutput, FileMode.Open, FileAccess.Read, FileShare.Read))
        { conversion.Length = file.Length; digest = new PersonalYouTubeTransferLease.MediaBudget(conversion.Cancellation.Token).Digest(file); }
        if (conversion.Length <= 0) throw Missing();
        conversion.Input = PersonalYouTubeSyncInput.Create(frame.NativeOutput, conversion.Length, digest,
            Path.Combine(conversion.Directory, ".private-inputs"), () => frame.Allowed() && conversion.OutputCurrent(frame.Lease, false), conversion.Cancellation.Token);
        // The native job creates a playlist and may finish several segments
        // before this request consumes one. Record that complete owned output
        // set so cleanup does not mistake our remaining segments for unknown
        // files. Keep the ledger's preservation of unrelated files intact.
        var nativeFiles = Directory.EnumerateFiles(conversion.Directory)
            .Where(path => Path.GetFileName(path) != ".private-youtube-sync-owner").ToArray();
        if (!nativeFiles.Any(path => SamePath(path, frame.NativeOutput)) || nativeFiles.Any(path =>
            !Regex.IsMatch(Path.GetFileName(path), "\\Aoutput(?:\\.m3u8|_(?:init|[0-9]{1,10})\\.(?:ts|aac|mp4|m4s))\\z"))) throw Missing();
        var paths = nativeFiles.Select(path => (Path: path, Original: false)).ToList();
        if (OperatingSystem.IsWindows()) paths.Add((conversion.Input.NativePath, false));
        var attested = _ledger!.Attest(conversion.Identity.JobItemId, paths, conversion.Cancellation.Token);
        if (attested.Outputs.Where(output => SamePath(output.Path, frame.NativeOutput) || SamePath(output.Path, conversion.Input.NativePath))
            .Any(output => output.Length != conversion.Length || output.Sha256 != digest)) throw Missing();
        // The initiating request owns production, but a fully attested set is
        // shared by later authenticated requests in this same HLS lease. A
        // normal TCP close after sending init must not revoke every segment.
        // Each reader still observes its own cancellation and lease authority.
        conversion.EndRequestOwnership();
        conversion.Ready = true;
        if (!frame.Allowed() || !conversion.Current()) throw Missing();
    }
    private static async Task<object> CompleteHlsSegment(Frame frame, object result)
    {
        var conversion = frame.Converted ?? throw Missing();
        frame.Boundary = "HlsSegmentResult";
        if (result.GetType().FullName is not ("Emby.Server.Implementations.HttpServer.FileWriter"
            or "Emby.Server.Implementations.HttpServer.StreamWriter")) throw Missing();
        await FreezeHlsSegment(frame).ConfigureAwait(false);
        var content = result.GetType().GetField(result.GetType().FullName == "Emby.Server.Implementations.HttpServer.FileWriter"
            ? "_initialContent" : "SourceStream", All) ?? throw Missing();
        if (content.GetValue(result) is MediaBrowser.Model.IO.StreamHandler handler)
        { content.SetValue(result, null); handler.Dispose(); }
        if (Interlocked.Exchange(ref conversion.CompletedCallback, 1) == 0)
            ((Get(result, "OnComplete") ?? result.GetType().GetField("OnComplete", All)?.GetValue(result)) as Action)?.Invoke();
        if (frame.Fragments != null)
        {
            if (!frame.FragmentLeader || frame.Fragments.NeedsInit && conversion.FragmentPlaylist == null || !conversion.Current()) throw Missing();
            frame.Fragments.Completed.TrySetResult(conversion);
            return await FragmentResult(frame).ConfigureAwait(false);
        }
        conversion.ContentType = HlsMediaType(frame, frame.NativeOutput!, Get(result, "ContentType") as string ?? "video/mp2t");
        var frozen = conversion.Input ?? throw Missing();
        return await _results!.GetStaticFileResult(frame.Request, new MediaBrowser.Controller.Net.StaticFileResultOptions {
            Path = frozen.NativePath, ContentType = conversion.ContentType,
            ResponseHeaders = new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" }
        }).ConfigureAwait(false);
    }
}
