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
    private sealed record HlsReference(HlsSession Session, string Target);
    private static readonly ConcurrentDictionary<string, HlsReference> HlsReferences = new(StringComparer.Ordinal);
    private static bool HlsManifest(object dto) => dto.GetType().FullName is
        "Emby.Server.MediaEncoding.Api.Hls.GetMasterHlsVideoPlaylist"
        or "Emby.Server.MediaEncoding.Api.Hls.GetMasterHlsAudioPlaylist"
        or "Emby.Server.MediaEncoding.Api.Hls.GetVariantHlsVideoPlaylist";
    private static bool HlsSegment(object dto) => dto.GetType().FullName is
        "Emby.Server.MediaEncoding.Api.Hls.GetHlsSegment";
    private static bool HlsTransport(object dto) => HlsManifest(dto) || HlsSegment(dto);
    private static readonly Uri HlsOrigin = new("http://personal.invalid");
    private static Uri HlsUri(string value, string? basis = null)
    {
        var parent = basis == null ? HlsOrigin : new Uri(HlsOrigin, basis);
        var uri = new Uri(parent, value);
        // Private manifests contain local native references only. Never turn
        // a native external URI into a credential-bearing private offer.
        if (uri.Scheme != HlsOrigin.Scheme || uri.Authority != HlsOrigin.Authority
            || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath.Contains('%')) throw Missing();
        return uri;
    }
    private static string HlsTarget(Uri uri)
    {
        var pairs = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)).Select(pair => (Key: WebUtility.UrlDecode(pair[0]),
                Value: WebUtility.UrlDecode(pair.Length == 2 ? pair[1] : "")))
            .Where(pair => !pair.Key.Equals(HlsReferenceParameter, StringComparison.OrdinalIgnoreCase)
                && !pair.Key.Equals("api_key", StringComparison.OrdinalIgnoreCase)
                && !pair.Key.Equals("X-Emby-Token", StringComparison.OrdinalIgnoreCase))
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
        Interlocked.Exchange(ref reference.Session.LastUsed, DateTimeOffset.UtcNow.UtcTicks);
    }
    private static LiveLease HlsLease(Frame frame)
    {
        var session = frame.HlsSession ?? throw Missing();
        lock (session.Gate)
        {
            if (!session.Current()) throw Missing();
            return session.Lease ??= CreateFileLease(session.Source, session.Credential, frame.Consumer);
        }
    }
    private static object CompleteHlsManifest(Frame frame, object result)
    {
        frame.Boundary = "HlsManifestShape";
        if (result.GetType().FullName != "Emby.Server.Implementations.HttpServer.StreamWriter"
            || result.GetType().GetField("SourceBytes", All)?.GetValue(result) is not ReadOnlyMemory<byte> bytes
            || bytes.Length is <= 0 or > 1048576 || frame.Source == null) throw Missing();
        var playlist = new UTF8Encoding(false, true).GetString(bytes.Span);
        if (!playlist.StartsWith("#EXTM3U", StringComparison.Ordinal)) throw Missing();
        var session = frame.HlsSession ??= new(frame.Credential, frame.Source);
        var issued = new List<string>();
        string Reference(string value)
        {
            if (issued.Count >= 8192) throw Missing();
            var uri = HlsUri(value, frame.Request.RawUrl);
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            var offset = parts.Length > 0 && parts[0].Equals("emby", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (parts.Length < offset + 3 || parts[offset] is not ("Videos" or "Audio")
                || _access!.ResolveInternalId(parts[offset + 1]) != frame.ItemId) throw Missing();
            var token = Opaque("pythls_");
            if (!HlsReferences.TryAdd(token, new(session, HlsTarget(uri)))) throw Missing();
            issued.Add(token);
            return uri.PathAndQuery + (string.IsNullOrEmpty(uri.Query) ? "?" : "&") + HlsReferenceParameter + "=" + token;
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
            return _results!.GetResult(frame.Request, Encoding.UTF8.GetBytes(rewritten), "application/vnd.apple.mpegurl",
                new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
        }
        catch { foreach (var token in issued) HlsReferences.TryRemove(token, out _); throw; }
    }
    private static bool HlsOutputAllowed(Frame frame, string path)
    {
        if (!frame.Allowed() || frame.Converted is not { } conversion || !conversion.Current(false)) return false;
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
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        while (Get(conversion.NativeJob, "HasExited") is not true)
        {
            if (!frame.Allowed() || !conversion.Current(false) || DateTimeOffset.UtcNow >= deadline) throw Missing();
            await Task.Delay(50, conversion.Cancellation.Token).ConfigureAwait(false);
        }
        var runner = Get(conversion.NativeJob, "EncodingRunner") ?? throw Missing();
        if (Get(runner, "IsRunning") is not false || Get(runner, "LastExitCode") is not int exit || exit != 0) throw Missing();
        frame.Boundary = "HlsSegmentFreeze";
        string digest;
        using (var file = new FileStream(frame.NativeOutput, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        { conversion.Length = file.Length; digest = Convert.ToHexString(hash.ComputeHash(file)); }
        if (conversion.Length <= 0) throw Missing();
        conversion.Input = PersonalYouTubeSyncInput.Create(frame.NativeOutput, conversion.Length, digest,
            Path.Combine(conversion.Directory, ".private-inputs"), () => frame.Allowed() && conversion.Current(false));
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
        var attested = _ledger!.Attest(conversion.Identity.JobItemId, paths);
        if (attested.Outputs.Where(output => SamePath(output.Path, frame.NativeOutput) || SamePath(output.Path, conversion.Input.NativePath))
            .Any(output => output.Length != conversion.Length || output.Sha256 != digest)) throw Missing();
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
        conversion.ContentType = Get(result, "ContentType") as string ?? "video/mp2t";
        var frozen = conversion.Input ?? throw Missing();
        return await _results!.GetStaticFileResult(frame.Request, new MediaBrowser.Controller.Net.StaticFileResultOptions {
            Path = frozen.NativePath, ContentType = conversion.ContentType,
            ResponseHeaders = new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" }
        }).ConfigureAwait(false);
    }
}
