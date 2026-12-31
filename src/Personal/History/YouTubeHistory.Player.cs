using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Profile = Emby.YouTubePlugin.PersonalYouTubeStore.Prepared;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    private const string Api = "https://www.youtube.com/youtubei/v1/";
    private static string Nonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(12))
        .Replace('+', '-').Replace('/', '_');

    private async Task<HttpResponseMessage> Send(Profile profile, HttpRequestMessage request, CancellationToken ct,
        ReportTrace? trace, ReportStep step)
    {
        trace?.Begin(ReportStep.Authorize);
        var token = await AccessAsync(profile, ct).ConfigureAwait(false);
        request.Headers.Authorization = new("Bearer", token);
        trace?.Begin(ReportStep.Profile);
        if (!Valid(profile)) throw new InvalidOperationException();
        trace?.Begin(step);
        var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        trace?.Response(response.StatusCode);
        if (response.IsSuccessStatusCode) return response;
        var unauthorized = response.StatusCode == System.Net.HttpStatusCode.Unauthorized;
        using (response)
        {
            if (trace != null && response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                try { trace.HttpFailure(await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct).ConfigureAwait(false)); }
                catch (Exception) { /* The HTTP status is enough if the error body is unreadable. */ }
            }
        }
        if (unauthorized && _accounts.TryGetValue(profile.OwnerUserId, out var account))
        {
            Interlocked.CompareExchange(ref account.Access, null, token);
            account.Status = "AuthFailed";
        }
        throw new InvalidDataException();
    }

    private const string TvClientName = "TVHTML5";
    private const string TvPlayerVersion = "5.20260901";

    // The TV history request is independent of stream selection. Keep its wire
    // profile consistent with plugin.video.youtube's TV_HISTORY (8a1e55c8).
    private const string TvHistoryVersion = "5.20260707";
    // The legacy player profile is for stats URLs. History listings use the
    // regular TV client (MediaServiceCore 8df99e6f and plugin.video.youtube 8a1e55c8).
    private const string TvBrowseVersion = "7.20260901.15.00";
    private const string TvBasicVersion = "7.20260707.07.00";
    private const string TvBrowseAgent = "Mozilla/5.0 (ChromiumStylePlatform) Cobalt/25.lts.30.1034943-gold "
        + "(unlike Gecko), Unknown_TV_Unknown_0/Unknown (Unknown, Unknown)";
    private const string TvAgent = "Mozilla/5.0 (SMART-TV; Linux; Tizen 2.4.0) AppleWebKit/538.1 "
        + "(KHTML, like Gecko) Version/2.4.0 TV Safari/538.1";
    private bool Tv => string.Equals(_playerName, TvClientName, StringComparison.OrdinalIgnoreCase);

    private object ClientContext(string version) => Tv
        ? new {
            client = new {
                clientName = TvClientName, clientVersion = version, platform = "TV",
                clientFormFactor = "UNKNOWN_FORM_FACTOR", userAgent = TvAgent,
                deviceMake = "Samsung", deviceModel = "UKS9800", osName = "Tizen", osVersion = "2.4.0",
                hl = "en"
            },
            request = new { useSsl = true }
        }
        : new { client = new { clientName = _playerName, clientVersion = version } };

    private async Task<JsonElement> Query(Profile profile, string method, object body, string version,
        CancellationToken ct, ReportTrace? trace = null, ReportStep step = ReportStep.Player)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + method + "?prettyPrint=false")
            { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)) };
        request.Content.Headers.ContentType = new("application/json");
        if (Tv)
        {
            if (method is "browse" or "feedback")
            {
                request.Headers.Referrer = new Uri("https://www.youtube.com/tv");
                // The fixed Cobalt UA includes a comma outside of a comment.
                request.Headers.TryAddWithoutValidation("User-Agent", TvBrowseAgent);
            }
            else request.Headers.Add("User-Agent", TvAgent);
            request.Headers.Add("Origin", "https://www.youtube.com");
            request.Headers.Add("X-YouTube-Client-Name", "7");
            request.Headers.Add("X-YouTube-Client-Version", version);
        }
        using var response = await Send(profile, request, ct, trace, step).ConfigureAwait(false);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct).ConfigureAwait(false);
        if (Field(data, "responseContext", "mainAppWebResponseContext", "loggedOut").ValueKind == JsonValueKind.True)
            throw trace?.Reject("LoggedOut") ?? new InvalidDataException();
        return data;
    }

    private async Task<JsonElement> BrowseHistory(Profile profile, Func<bool> allowed, CancellationToken ct, ReportTrace trace,
        string? continuation = null, string browseId = "FEhistory")
    {
        object Body(object context) => continuation == null ? new { context, browseId } : new { context, continuation };
        if (!Tv)
            return await Query(profile, "browse", Body(ClientContext(_playerVersion)),
                _playerVersion, ct, trace, ReportStep.Browse).ConfigureAwait(false);

        try
        {
            return await Query(profile, "browse", Body(TvBrowseContext()),
                TvBrowseVersion, ct, trace, ReportStep.Browse).ConfigureAwait(false);
        }
        catch (InvalidDataException) when (trace.InvalidBrowseArgument)
        {
            // Only a rejected request format warrants a second read. Never
            // retry an authorization failure, quota error or empty history.
            ct.ThrowIfCancellationRequested();
            if (!allowed() || !Valid(profile)) throw;
            var basic = new {
                clientName = TvClientName, clientVersion = TvBasicVersion, platform = "TV",
                clientFormFactor = "UNKNOWN_FORM_FACTOR", userAgent = TvBrowseAgent, hl = "en"
            };
            var context = new { client = basic, request = new { useSsl = true } };
            return await Query(profile, "browse", Body(context),
                TvBasicVersion, ct, trace, ReportStep.BasicBrowse).ConfigureAwait(false);
        }
    }

    // Pass the complete context for both history menus and their feedback actions.
    private static object TvBrowseContext() => new {
        client = new {
            clientName = TvClientName, clientVersion = TvBrowseVersion, clientScreen = "WATCH",
            userAgent = TvBrowseAgent, browserName = "Cobalt", browserVersion = "25.lts.30.1034943-gold",
            hl = "en", tvAppInfo = new { appQuality = "TV_APP_QUALITY_FULL_ANIMATION", zylonLeftNav = true },
            webpSupport = false, animatedWebpSupport = true
        }
    };

    private object PlayerBody(string video, string cpn, string version, int? timestamp)
    {
        var context = ClientContext(version);
        if (!Tv) return new { context, videoId = video, cpn };
        if (timestamp == null) return new { context, videoId = video };
        return new {
            context, videoId = video,
            playbackContext = new { contentPlaybackContext = new { signatureTimestamp = timestamp.Value } }
        };
    }

    private async Task<JsonElement> Player(Profile profile, string video, string cpn, CancellationToken ct,
        ReportTrace? trace = null)
    {
        var timestamp = Tv && _tvStamp is { } cached && cached.Expires > _now() ? cached.Value : null;
        var data = await Query(profile, "player", PlayerBody(video, cpn, _playerVersion, timestamp),
            _playerVersion, ct, trace).ConfigureAwait(false);
        // Retry only a TV player reload, never a permission or content denial.
        // No playback or watchtime has been sent at this point.
        var playability = Field(data, "playabilityStatus");
        StampError? stampError = null;
        if (Tv && Text(playability, "status") == "UNPLAYABLE"
            && NeedsReload(playability)
            && Text(Field(data, "playbackTracking", "videostatsPlaybackUrl"), "baseUrl") == null
            && Text(Field(data, "playbackTracking", "videostatsWatchtimeUrl"), "baseUrl") == null)
        {
            trace?.Begin(ReportStep.TvMetadata);
            var stamp = await RefreshTvStamp(ct).ConfigureAwait(false);
            stampError = stamp.Error;
            var retryTimestamp = stamp.Value ?? timestamp;
            if (_playerVersion != TvHistoryVersion || retryTimestamp != timestamp)
                data = await Query(profile, "player", PlayerBody(video, cpn, TvHistoryVersion, retryTimestamp),
                    TvHistoryVersion, ct, trace, ReportStep.HistoryPlayer).ConfigureAwait(false);
        }
        var details = Field(data, "videoDetails");
        var status = Text(Field(data, "playabilityStatus"), "status");
        if (status != "OK")
        {
            trace?.PlayerStatus(status, Field(data, "playabilityStatus"), stampError);
            throw new InvalidDataException();
        }
        if (Text(details, "videoId") != video) throw trace?.Reject("VideoMismatch") ?? new InvalidDataException();
        if (Field(details, "isLive").ValueKind == JsonValueKind.True) throw trace?.Reject("Live") ?? new InvalidDataException();
        return data;
    }

    private static bool NeedsReload(JsonElement playability) =>
        string.Equals(Text(playability, "reason")?.Trim().TrimEnd('.'), "The page needs to be reloaded",
            StringComparison.OrdinalIgnoreCase);

    private static JsonElement Field(JsonElement data, params string[] path)
    {
        foreach (var key in path)
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(key, out data)) return default;
        return data;
    }

    private static double? Numeric(JsonElement data) =>
        double.TryParse(data.ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            && double.IsFinite(n) && n > 0 ? n : null;

    private readonly record struct Resume(double Seconds, bool Estimated);

    private readonly record struct HistoryPoint(double Value, bool Estimated)
    {
        internal Resume? Resolve(double length) => Estimated ? new(length * Value / 100, true)
            : Value <= length ? new(Value, false) : null;
    }

    private static HistoryPoint? OverlayPosition(JsonElement container)
    {
        var overlays = Field(container, "thumbnailOverlays");
        if (overlays.ValueKind != JsonValueKind.Array) return null;
        foreach (var overlay in overlays.EnumerateArray())
            if (Numeric(Field(overlay, "thumbnailOverlayResumePlaybackRenderer", "percentDurationWatched"))
                is { } percent && percent <= 100) return new(percent, true);
        return null;
    }

    private static HistoryPoint? Row(JsonElement data, string video, double length)
    {
        if (Text(data, "contentId") is { } content &&
            Field(data, "contentImage", "thumbnailViewModel", "overlays") is { ValueKind: JsonValueKind.Array } bars)
        {
            if (content != video) return null;
            var endpoint = Field(data, "rendererContext", "commandContext", "onTap", "innertubeCommand", "watchEndpoint");
            if (Text(endpoint, "videoId") is { } target && target != video) return null;
            if (Numeric(Field(endpoint, "startTimeSeconds")) is { } start && start <= length) return new(start, false);
            foreach (var bar in bars.EnumerateArray())
                if (Numeric(Field(bar, "thumbnailBottomOverlayViewModel", "progressBar",
                    "thumbnailOverlayProgressBarViewModel", "startPercent")) is { } percent && percent <= 100)
                    return new(percent, true);
            return null;
        }
        // A TV tile puts the video ID in its selection command and the
        // progress overlay in its header. Never join data across tiles.
        var select = Field(data, "onSelectCommand", "watchEndpoint");
        if (Text(select, "videoId") is { } selected)
        {
            if (selected != video || Text(data, "videoId") is { } own && own != video) return null;
            if (Numeric(Field(select, "startTimeSeconds")) is { } seconds && seconds <= length)
                return new(seconds, false);
            return OverlayPosition(Field(data, "header", "tileHeaderRenderer"))
                ?? OverlayPosition(data);
        }
        if (Text(data, "videoId") is { } id)
        {
            if (id != video) return null;
            var endpoint = Field(data, "navigationEndpoint", "watchEndpoint");
            if ((Text(endpoint, "videoId") ?? id) != video) return null;
            if (Numeric(Field(endpoint, "startTimeSeconds")) is { } exact && exact <= length)
                return new(exact, false);
            if (Numeric(Field(data, "startTimeSeconds")) is { } start && start <= length) return new(start, false);
            return OverlayPosition(data);
        }
        return null;
    }

    private static IEnumerable<(string Video, JsonElement Data)> Rows(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in data.EnumerateArray())
                foreach (var row in Rows(child)) yield return row;
        }
        else if (data.ValueKind == JsonValueKind.Object)
        {
            var id = Text(Field(data, "onSelectCommand", "watchEndpoint"), "videoId") ?? Text(data, "videoId");
            if (id == null && Field(data, "contentImage", "thumbnailViewModel").ValueKind == JsonValueKind.Object)
                id = Text(data, "contentId");
            if (id != null && VideoId(id)) { yield return (id, data); yield break; }
            foreach (var child in data.EnumerateObject())
                foreach (var row in Rows(child.Value)) yield return row;
        }
    }

    // A detail lookup must never send playback or watchtime. No history page is
    // cached or returned to Emby. Only a matching position may leave this method.
    internal async Task ImportAsync(Profile profile, string channel, string node, string video, long duration,
        Func<bool> allowed, CancellationToken ct)
    {
        var observed = DateTimeOffset.UtcNow;
        var position = await LookupAsync(profile, video, duration, allowed, ct).ConfigureAwait(false);
        if (position is not { } resume || !allowed()) return;
        var ticks = TimeSpan.FromSeconds(resume.Seconds).Ticks;
        _store.SaveProgress(profile, channel, node, ticks, ticks >= duration * .95,
            observed, imported: true, estimated: resume.Estimated);
    }

    internal async Task<long?> SharedPositionAsync(Guid owner, string video, long duration, Func<bool> allowed, CancellationToken ct)
    {
        if (_store.Read(owner).HistoryLink == Guid.Empty) return null;
        var profile = _store.Prepare(owner);
        var position = await LookupAsync(profile, video, duration, allowed, ct).ConfigureAwait(false);
        if (position is not { } resume) return null;
        return TimeSpan.FromSeconds(resume.Seconds).Ticks;
    }

    private async Task<Resume?> LookupAsync(Profile profile, string video, long duration, Func<bool> allowed, CancellationToken ct)
    {
        if (!CanTrack || profile.HistoryLink == Guid.Empty || duration <= 0 || !VideoId(video)) return null;
        var trace = new ReportTrace();
        try
        {
            if (Active(profile.OwnerUserId, video) || !Valid(profile) || !allowed()) return null;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            var length = TimeSpan.FromTicks(duration).TotalSeconds;
            var data = await Player(profile, video, Nonce(), limit.Token, trace).ConfigureAwait(false);
            Resume? position = Numeric(Field(data, "playerConfig", "playbackStartConfig", "startSeconds")) is { } seconds && seconds <= length
                ? new(seconds, false) : null;
            if (position == null && allowed())
            {
                var history = await BrowseHistory(profile, allowed, limit.Token, trace).ConfigureAwait(false);
                var contents = Field(history, "contents");
                var matched = false;
                foreach (var row in Rows(contents))
                {
                    if (row.Video != video) continue;
                    matched = true;
                    position = Row(row.Data, video, length)?.Resolve(length);
                    if (position != null) break;
                }
                if (position == null) LogLookup(trace, matched ? "NoPosition" :
                    contents.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? "NoMatch" : "NoContents");
            }
            if (position is not { } resume || resume.Seconds > length || !allowed()
                || Active(profile.OwnerUserId, video) || !Valid(profile)) return null;
            limit.Token.ThrowIfCancellationRequested();
            ReadBack(profile, video, resume);
            LogLookup(trace, resume.Estimated ? "Percentage" : "Exact");
            return resume;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (!_shutdown.IsCancellationRequested) LogLookup(trace, null, ex);
            return null;
        }
    }

    private static Uri Tracking(JsonElement player, string kind, string field, ReportTrace trace, ReportStep step)
    {
        trace.Begin(step);
        var tracking = Field(player, "playbackTracking");
        if (tracking.ValueKind != JsonValueKind.Object) throw trace.Reject("MissingTracking");
        var url = Text(Field(tracking, field), "baseUrl");
        if (string.IsNullOrEmpty(url)) throw trace.Reject("MissingUrl");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Host is not ("www.youtube.com" or "s.youtube.com")
            || uri.AbsolutePath != "/api/stats/" + kind || uri.Query.Length <= 1)
            throw trace.Reject("UntrustedUrl");
        return uri;
    }

    private static string Seconds(long ticks) =>
        TimeSpan.FromTicks(ticks).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private async Task Beacon(Playback session, Uri uri, string parameters, ReportTrace trace, ReportStep step, CancellationToken ct)
    {
        trace.Begin(step);
        // Retain the signed query exactly. Replace any client timing fields.
        var query = uri.Query.Substring(1).Split('&').Where(part =>
        {
            var key = Uri.UnescapeDataString(part.Split('=')[0]);
            return key is not ("cpn" or "st" or "et" or "cmt" or "len" or "state" or "final")
                && !(Tv && key is "rt" or "ver" or "el");
        });
        var url = uri.GetLeftPart(UriPartial.Path) + "?" + string.Join("&", query) + "&cpn=" + session.Cpn + parameters;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (Tv) request.Headers.Add("User-Agent", TvAgent);
        using var response = await Send(session.Profile, request, ct, trace, step).ConfigureAwait(false);
    }

    private async Task ReportAsync(Playback session, Segment part, ReportTrace trace, CancellationToken ct)
    {
        var timing = Tv ? "&ver=2&el=detailpage&rt=" + Seconds((part.At - session.StartTime).Ticks) : "";
        var length = "&len=" + Seconds(session.Duration);
        if (session.Watchtime == null)
        {
            var player = await Player(session.Profile, session.Video, session.Cpn, ct, trace).ConfigureAwait(false);
            var playback = Tracking(player, "playback", "videostatsPlaybackUrl", trace, ReportStep.PlaybackUrl);
            var watchtime = Tracking(player, "watchtime", "videostatsWatchtimeUrl", trace, ReportStep.WatchtimeUrl);
            await Beacon(session, playback, "&cmt=" + Seconds(part.From) + (Tv ? length + timing : ""),
                trace, ReportStep.Playback, ct).ConfigureAwait(false);
            session.Watchtime = watchtime;
        }
        // final=1 flushes this interval. It does not mean the video was completed.
        var end = Seconds(part.To);
        await Beacon(session, session.Watchtime, "&st=" + Seconds(part.From) + "&et=" + end + "&cmt=" + end
            + length + timing + "&state=" + (part.Paused ? "paused" : "playing") + "&final=1", trace, ReportStep.Watchtime, ct)
            .ConfigureAwait(false);
    }
}
