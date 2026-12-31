using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Emby.YouTubePlugin;
using Event = Emby.YouTubePlugin.YouTubeHistory.Event;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;
using MediaBrowser.Model.Dto;

internal static class HistoryChecks
{
    private const string Video = "test_123456", Node = "8000000000000001";
    private const long Second = TimeSpan.TicksPerSecond;
    private sealed class Transport : HttpMessageHandler
    {
        internal readonly List<string> Feedback = new();
        internal int ValidFeedbackRequests;
        private string? _historyContext;
        internal readonly List<Uri> Stats = new();
        internal readonly List<(string Id, string? Secret)> Clients = new();
        internal int Tokens, Player, Reads, Catalog, Attempts;
        internal string? FallbackChannel;
        internal readonly List<string> ServerCalls = new();
        internal readonly List<string> SubscriptionQueries = new();
        internal Queue<string> Answers = new();
        internal bool Unsafe, Deny, WrongVideo, MissingAuth;
        internal bool Percentage;
        internal object? HistoryContents;
        internal readonly List<string> UploadRequests = new();
        internal Func<int, object>? Uploads;
        internal TaskCompletionSource? EnterBrowse, ReleaseBrowse;
        internal object? Next;
        internal Func<int, object>? ContinuePage;
        internal int Resume = 480;
        internal string? Failure;
        internal string? Nonce;
        internal readonly List<string> TvVersions = new();
        internal readonly List<string> BrowseVersions = new();
        internal readonly List<int?> Timestamps = new();
        internal int PageReads, ScriptReads;
        internal string Page = "script src='/s/player/vAb_12-34/release.js'";
        internal string Script = "other={sts:12345};cfg={signatureTimestamp: 21234001};";
        internal bool InvalidTv;
        internal string? TvAgent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            if (uri.Host == "oauth2.googleapis.com")
            {
                var form = body.Split('&').Select(x => x.Split('=', 2))
                    .ToDictionary(x => x[0], x => WebUtility.UrlDecode(x[1]));
                Clients.Add((form["client_id"], form.GetValueOrDefault("client_secret")));
                if (uri.AbsolutePath == "/device/code")
                    return Ok(new { device_code = "hidden", user_code = "shown", verification_uri = "https://www.google.com/device",
                        interval = 5, expires_in = 500 });
                Attempts++;
                if (Answers.TryDequeue(out var answer))
                {
                    if (answer == "network") throw new HttpRequestException();
                    return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = answer }) };
                }
                Tokens++;
                if (!body.Contains(Tokens == 1 ? "device_code=hidden" : "refresh_token=synthetic-refresh"))
                    throw new InvalidDataException();
                return Ok(new { access_token = "synthetic-access", refresh_token = "synthetic-refresh", expires_in = 3600 });
            }
            if (uri.AbsolutePath == "/tv" || uri.AbsolutePath.StartsWith("/s/player/"))
            {
                InvalidTv |= request.Method != HttpMethod.Get || uri.Scheme != "https" || uri.Host != "www.youtube.com"
                    || !uri.IsDefaultPort || uri.Query != "" || request.Headers.Authorization != null
                    || request.Headers.Contains("Cookie") || request.Headers.UserAgent.ToString() != TvAgent || body != "";
                if (uri.AbsolutePath == "/tv")
                {
                    PageReads++;
                    return new(HttpStatusCode.OK) { Content = new StringContent(Page) };
                }
                ScriptReads++;
                InvalidTv |= uri.AbsolutePath != "/s/player/vAb_12-34/tv-player-ias-tcl.vflset/tv-player-ias-tcl.js";
                if (Script == "redirect") return new(HttpStatusCode.Redirect);
                return new(HttpStatusCode.OK) { Content = new StringContent(Script) };
            }
            if (FallbackChannel != null && uri.Host == "www.googleapis.com" && uri.Query.Contains("&key=synthetic-server"))
            {
                if (request.Headers.Authorization != null || request.Headers.Contains("Cookie")) throw new InvalidDataException();
                ServerCalls.Add(uri.AbsolutePath.Split('/').Last());
                if (uri.AbsolutePath.EndsWith("/channels"))
                    return Ok(new { items = new[] { new { id = FallbackChannel, snippet = new { title = "Example" },
                        contentDetails = new { relatedPlaylists = new { uploads = "UU" + FallbackChannel[2..] } } } } });
                if (uri.AbsolutePath.EndsWith("/playlistItems"))
                    return Ok(new { items = new[] { new { contentDetails = new { videoId = Video },
                        snippet = new { channelId = FallbackChannel, title = "Example", description = "Fixture" } } } });
                return Ok(new { items = Array.Empty<object>() });
            }
            MissingAuth |= request.Headers.Authorization?.ToString() != "Bearer synthetic-access"
                || uri.Query.Contains("key=") || request.Headers.Contains("Cookie");
            if (uri.Host == "www.googleapis.com")
            {
                if (uri.AbsolutePath == "/youtube/v3/subscriptions" && request.Method == HttpMethod.Get)
                {
                    SubscriptionQueries.Add(uri.Query);
                    if (uri.Query.Contains("pageToken=")) return Ok(new { items = Array.Empty<object>() });
                    object Item(string id, string url) => new { id = "subscription-id", snippet = new {
                        channelId = FallbackChannel, title = "Subscribed", resourceId = new { channelId = id },
                        thumbnails = new { medium = new { url } }
                    } };
                    var first = Item("UC" + new string('1', 22), "https://yt3.ggpht.com/avatar");
                    return Ok(new { nextPageToken = "a/b+=", items = new[] { first, first,
                        Item("UC" + new string('2', 22), "https://example.org/avatar"), Item("invalid", "") } });
                }
                Catalog++;
                return Ok(new { items = Array.Empty<object>() });
            }
            if (uri.AbsolutePath.EndsWith("/player"))
            {
                using var json = JsonDocument.Parse(body);
                var data = json.RootElement;
                var client = data.GetProperty("context").GetProperty("client");
                if (client.GetProperty("clientName").GetString() == "TVHTML5")
                {
                    var version = client.GetProperty("clientVersion").GetString()!;
                    TvVersions.Add(version);
                    Timestamps.Add(data.TryGetProperty("playbackContext", out var playback)
                        ? playback.GetProperty("contentPlaybackContext").GetProperty("signatureTimestamp").GetInt32() : null);
                    TvAgent = request.Headers.UserAgent.ToString();
                    InvalidTv |= !TvAgent.Contains("Tizen 2.4.0") || client.GetProperty("userAgent").GetString() != TvAgent
                        || client.GetProperty("deviceModel").GetString() != "UKS9800"
                        || client.GetProperty("platform").GetString() != "TV"
                        || request.Headers.GetValues("Origin").Single() != "https://www.youtube.com"
                        || request.Headers.GetValues("X-YouTube-Client-Name").Single() != "7"
                        || request.Headers.GetValues("X-YouTube-Client-Version").Single() != version
                        || data.TryGetProperty("cpn", out _);
                }
                else Nonce = data.GetProperty("cpn").GetString();
                if (data.GetProperty("videoId").GetString() != Video) throw new InvalidDataException();
                Player++;
                if (Failure == "reload-always" || Failure == "reload" && Timestamps.LastOrDefault() != 21234001)
                    return Ok(new { playabilityStatus = new { status = "UNPLAYABLE", reason = "The page needs to be reloaded." } });
                if (Failure == "login") return Ok(new { playabilityStatus = new { status = "LOGIN_REQUIRED" } });
                if (Failure == "age") return Ok(new { playabilityStatus = new { status = "AGE_CHECK_REQUIRED" } });
                if (Failure == "refused") return Ok(new { playabilityStatus = new { status = "UNPLAYABLE", reason = "private-text" } });
                if (Failure == "missing") return Ok(new { playabilityStatus = new { status = "OK" }, videoDetails = new { videoId = Video } });
                if (Failure == "timeout") throw new TaskCanceledException("private-text");
                if (Failure == "forbidden")
                    return new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new {
                        error = new { status = "PERMISSION_DENIED", message = "private-text" }
                    }) };
                string stats = Unsafe ? "https://www.youtube.com.example.org" : "https://s.youtube.com";
                return Ok(new {
                    playabilityStatus = new { status = "OK" },
                    videoDetails = new { videoId = WrongVideo ? "other_12345" : Video },
                    playerConfig = new { playbackStartConfig = new { startSeconds = Resume } },
                    playbackTracking = new {
                        videostatsPlaybackUrl = new { baseUrl = "https://www.youtube.com/api/stats/playback?ei=abc&cpn=old" },
                        videostatsWatchtimeUrl = new { baseUrl = stats + "/api/stats/watchtime?vm=a%2Fb&ei=abc&st=0" }
                    }
                });
            }
            if (uri.AbsolutePath == "/youtubei/v1/feedback")
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var context = root.GetProperty("context");
                if (request.Method != HttpMethod.Post || context.GetRawText() != _historyContext
                    || !context.TryGetProperty("client", out var client)
                    || client.GetProperty("clientName").GetString() != "TVHTML5"
                    || request.Headers.GetValues("X-YouTube-Client-Name").Single() != "7"
                    || request.Headers.GetValues("X-YouTube-Client-Version").Single() != client.GetProperty("clientVersion").GetString()
                    || request.Headers.NonValidated["User-Agent"].ToString() != client.GetProperty("userAgent").GetString()
                    || root.EnumerateObject().Count() != 2)
                    return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new {
                        error = new { status = "FAILED_PRECONDITION" }
                    }) };
                ValidFeedbackRequests++;
                Feedback.Add(root.GetProperty("feedbackTokens").EnumerateArray().Single().GetString()!);
                return Ok(new { feedbackResponses = new[] { new { isProcessed = Failure != "unprocessed" } } });
            }
            if (uri.AbsolutePath.EndsWith("/browse"))
            {
                if (body.Contains("VLUU") || body.Contains("uploads-next"))
                {
                    using var doc = JsonDocument.Parse(body);
                    UploadRequests.Add(doc.RootElement.TryGetProperty("browseId", out var id) ? id.GetString()!
                        : doc.RootElement.GetProperty("continuation").GetString()!);
                    var page = Uploads?.Invoke(UploadRequests.Count) ?? Array.Empty<object>();
                    return UploadRequests.Last().StartsWith("uploads-next") ? Ok(new { continuationContents = page })
                        : Ok(new { contents = page });
                }
                Reads++;
                if (body.Contains("next-page"))
                    return Ok(new { continuationContents = ContinuePage?.Invoke(Reads) ?? Next });
                if (!body.Contains("FEhistory")) throw new InvalidDataException();
                using (var history = JsonDocument.Parse(body))
                    _historyContext = history.RootElement.GetProperty("context").GetRawText();
                if (ReleaseBrowse != null)
                {
                    EnterBrowse?.TrySetResult();
                    await ReleaseBrowse.Task.WaitAsync(token);
                }
                if (TvAgent != null)
                {
                    using var json = JsonDocument.Parse(body);
                    var client = json.RootElement.GetProperty("context").GetProperty("client");
                    var version = client.GetProperty("clientVersion").GetString()!;
                    BrowseVersions.Add(version);
                    var agent = client.GetProperty("userAgent").GetString()!;
                    InvalidTv |= client.GetProperty("clientName").GetString() != "TVHTML5"
                        || !agent.Contains("Cobalt/") || agent.Contains("Tizen")
                        || client.TryGetProperty("deviceModel", out _) || body.Contains("signatureTimestamp")
                        || request.Headers.Referrer?.AbsoluteUri != "https://www.youtube.com/tv"
                        || request.Headers.GetValues("X-YouTube-Client-Name").Single() != "7"
                        || request.Headers.GetValues("X-YouTube-Client-Version").Single() != version
                        || request.Headers.NonValidated["User-Agent"].ToString() != agent
                        || (version == "7.20260901.15.00"
                            ? !client.GetProperty("tvAppInfo").GetProperty("zylonLeftNav").GetBoolean()
                            : client.GetProperty("platform").GetString() != "TV");
                    if (Failure == "bad-browse" || Failure == "retry-browse" && version == "7.20260901.15.00")
                        return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new {
                            error = new { status = "INVALID_ARGUMENT", message = "private-text" }
                        }) };
                    if (Failure == "deny-browse")
                        return new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new {
                            error = new { status = "PERMISSION_DENIED" }
                        }) };
                }
                if (HistoryContents != null) return Ok(new { contents = HistoryContents });
                if (Percentage)
                    return Ok(new { contents = new { gridVideoRenderer = new { videoId = Video,
                        thumbnailOverlays = new[] { new { thumbnailOverlayResumePlaybackRenderer = new { percentDurationWatched = 70 } } } } } });
                return Ok(new { contents = new[] {
                    new { videoRenderer = new { videoId = "other_12345", navigationEndpoint = new { watchEndpoint = new { startTimeSeconds = 50 } } } },
                    new { videoRenderer = new { videoId = Video, navigationEndpoint = new { watchEndpoint = new { startTimeSeconds = 310 } } } }
                }});
            }
            if (TvAgent != null) InvalidTv |= request.Headers.UserAgent.ToString() != TvAgent;
            Stats.Add(uri);
            if (Failure == "watchtime" && uri.AbsolutePath.EndsWith("/watchtime"))
                return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new {
                    error = new { status = "private-text", message = uri.ToString() }
                }) };
            return new(Deny ? HttpStatusCode.Unauthorized : HttpStatusCode.NoContent);
        }
    }

    private static async Task CheckTv(PersonalYouTubeStore store, Guid owner, Action<string, bool> check)
    {
        var profile = store.Prepare(owner);
        var tv = new Transport { Tokens = 1, Failure = "reload" };
        var logs = new List<string>();
        var now = DateTimeOffset.UtcNow;
        using var history = new YouTubeHistory(store, tv, id => id == owner,
            new HistorySettings { ClientId = "test", ClientSecret = "test" }, () => now)
            { ReportLog = logs.Add };
        var start = DateTimeOffset.UtcNow;
        Task Send(string id, Event kind, int seconds) => history.Observe(owner, null,
            new(id, kind, (seconds + 50) * Second, false), start.AddSeconds(seconds), Video);
        void Issue(string id) => history.Issue(profile, id, Video, 600 * Second);
        Issue("tv");
        await Send("tv", Event.Start, 0);
        await Send("tv", Event.Progress, 16);
        await Send("tv", Event.Stop, 34);
        check("TV reload uses configured version then one history request",
            tv.TvVersions.SequenceEqual(new[] { "5.20260901", "5.20260707" }));
        check("TV reload reads public revision and sends numeric TV timestamp without executing script",
            tv.PageReads == 1 && tv.ScriptReads == 1 && tv.Timestamps.SequenceEqual(new int?[] { null, 21234001 }));
        check("TV headers, profile and bearer agree on metadata and both stats hosts",
            !tv.InvalidTv && !tv.MissingAuth && logs.Count == 1 && logs[0].EndsWith("result=Accepted"));
        check("TV retry starts only one playback with ordered intervals", tv.Stats.Count == 3
            && tv.Stats[0].AbsolutePath.EndsWith("/playback") && tv.Stats[0].Query.Contains("cmt=50")
            && tv.Stats[1].Query.Contains("st=50&et=66") && tv.Stats[1].Query.Contains("rt=16&")
            && tv.Stats[2].Query.Contains("st=66&et=84") && tv.Stats[2].Query.Contains("rt=34&"));
        check("TV stats share duration and session while preserving signed parameters",
            tv.Stats.All(u => u.Query.Contains("len=600&ver=2&el=detailpage") && u.Query.Contains("ei=abc"))
            && tv.Stats.Select(u => u.Query.Split('&').Single(p => p.StartsWith("cpn="))).Distinct().Single().Length == 20
            && tv.Stats.Last().Query.Contains("vm=a%2Fb"));
        tv.Failure = null;
        var position = await history.SharedPositionAsync(owner, Video, 600 * Second, () => true, default);
        check("TV lookup does not report playback or retry success", tv.Player == 3 && tv.Stats.Count == 3
            && position == 480 * Second && tv.TvVersions.Last() == "5.20260901");
        foreach (var failure in new[] { "login", "age", "refused", "forbidden", "timeout", "reload-always" })
        {
            tv.Failure = failure;
            var before = tv.Player;
            Issue(failure);
            await Send(failure, Event.Start, 0);
            await Send(failure, Event.Stop, 15);
            check("TV retry limit and no stats for " + failure, tv.Stats.Count == 3
                && tv.Player - before == (failure == "reload-always" ? 2 : 1));
        }
        check("Repeated reload distinguished without raw error text",
            logs.Last().EndsWith("step=HistoryPlayer http=200 result=ReloadRequired") && logs.All(l => !l.Contains("private-text")));
        check("TV metadata reused on lookup and later playbacks without refetching",
            tv.PageReads == 1 && tv.ScriptReads == 1 && tv.Timestamps.Skip(1).All(stamp => stamp == 21234001));

        now = now.AddHours(25);
        tv.Script = "var data = { 'sts' : 21235001 };";
        Issue("updated");
        await Send("updated", Event.Start, 0);
        await Send("updated", Event.Stop, 15);
        check("Expired metadata replaced using current TV script", tv.PageReads == 2 && tv.ScriptReads == 2
            && tv.Timestamps.TakeLast(2).SequenceEqual(new int?[] { null, 21235001 }));
        now = now.AddMinutes(20);
        tv.Page = "/s/player/../other-host/";
        foreach (var id in new[] { "bad-page", "cooldown" })
        {
            Issue(id);
            await Send(id, Event.Start, 0);
            await Send(id, Event.Stop, 15);
        }
        check("Invalid player path cannot redirect a request and repeated failures are throttled",
            tv.PageReads == 3 && tv.ScriptReads == 2 && logs.Last().EndsWith("result=TvVersionMissing"));
        tv.Page = "/s/player/vAb_12-34/anything";
        foreach (var (script, expected) in new[] {
            ("redirect", "TvScriptFailed"),
            ("{sts:12345,signatureTimestamp:212340019}", "TvTimestampMissing")
        })
        {
            now = now.AddMinutes(2);
            tv.Script = script;
            Issue(expected);
            await Send(expected, Event.Start, 0);
            await Send(expected, Event.Stop, 15);
            check("TV metadata failure " + expected, logs.Last().EndsWith("result=" + expected)
                && tv.Timestamps.Last() == null && tv.Stats.Count == 3 && !tv.InvalidTv);
        }
        using var same = new YouTubeHistory(store, tv, id => id == owner, "test", "test", "TVHTML5", "5.20260707", () => now);
        tv.Failure = "reload";
        tv.Script = "{sts:21234001}";
        var resumed = await same.SharedPositionAsync(owner, Video, 600 * Second, () => true, default);
        check("A timestamp alone justifies retry when the configured version already matches",
            resumed == 480 * Second && tv.Timestamps.TakeLast(2).SequenceEqual(new int?[] { null, 21234001 })
            && tv.Stats.Count == 3);
    }

    private static async Task CheckResume(PersonalYouTubeStore store, Guid owner, string channel, Action<string, bool> check)
    {
        var profile = store.Prepare(owner);
        var tv = new Transport { Tokens = 1, Resume = 0 };
        var logs = new List<string>();
        using var history = new YouTubeHistory(store, tv, id => id == owner,
            new HistorySettings { ClientId = "test", ClientSecret = "test" })
            { LookupLog = logs.Add };
        const long duration = 3046 * Second;
        const string item = "8000000000000004";
        object Tile(string id, int percent, int start = 0) => new { tileRenderer = new {
            onSelectCommand = new { watchEndpoint = new { videoId = id, startTimeSeconds = start } },
            header = new { tileHeaderRenderer = new { thumbnailOverlays = new object[] {
                new { thumbnailOverlayTimeStatusRenderer = new { } },
                new { thumbnailOverlayResumePlaybackRenderer = new { percentDurationWatched = percent } }
            } } }
        } };
        Task<long?> Shared() => history.SharedPositionAsync(owner, Video, duration, () => true, default);
        tv.HistoryContents = new[] { Tile("other_12345", 12, 30), Tile(Video, 89) };
        await history.ImportAsync(profile, channel, item, Video, duration, () => true, default);
        var progress = store.ReadWatch(profile).Progress!.GetValueOrDefault(item);
        check("TV tile links the matching selection command to its own overlay",
            progress is { Estimated: true } && progress.Position == duration * 89 / 100 && tv.Stats.Count == 0);
        check("History browse uses its own TV version and headers without changing player or authorization",
            tv.TvVersions.Single() == "5.20260901" && tv.BrowseVersions.Single() == "7.20260901.15.00"
            && !tv.InvalidTv && !tv.MissingAuth);
        var dto = new MediaBrowser.Model.Dto.UserItemDataDto();
        PersonalYouTubeItemListGate.SetResume(dto, progress!.Position, duration);
        check("Emby receives both Resume and progress bar for a 50:46 video",
            dto.PlaybackPositionTicks == duration * 89 / 100 && dto.PlayedPercentage == 89);
        tv.HistoryContents = Tile(Video, 89, 2698);
        check("Exact TV position takes priority over an estimated bar", await Shared() == 2698 * Second);
        tv.Failure = "retry-browse";
        var reads = tv.Reads;
        check("Invalid browse argument allows one read with the basic TV profile",
            await Shared() == 2698 * Second && tv.Reads == reads + 2 && tv.BrowseVersions.Last() == "7.20260707.07.00"
            && logs.Last().EndsWith("step=BasicBrowse http=200 result=Exact") && !tv.InvalidTv && !tv.MissingAuth);
        tv.Failure = "bad-browse";
        reads = tv.Reads;
        check("Repeated invalid argument stops after two attempts and preserves the local position",
            await Shared() == null && tv.Reads == reads + 2 && store.ReadWatch(profile).Progress![item] == progress
            && logs.Last().EndsWith("step=BasicBrowse http=400 result=InvalidArgument"));
        tv.Failure = "deny-browse";
        reads = tv.Reads;
        check("Browse permission failure never retries", await Shared() == null && tv.Reads == reads + 1);
        tv.Failure = null;
        tv.HistoryContents = Tile("other_12345", 88);
        reads = tv.Reads;
        check("History page without this video does not retry or report a view",
            await Shared() == null && tv.Reads == reads + 1 && logs.Last().EndsWith("result=NoMatch") && tv.Stats.Count == 0);
        tv.HistoryContents = new[] { Tile(Video, 101), Tile("other_12345", 88) };
        check("Invalid percentage cannot borrow progress from an adjacent tile", await Shared() == null);
        tv.HistoryContents = new { lockupViewModel = new { contentId = Video,
            contentImage = new { thumbnailViewModel = new { overlays = new[] { new {
                thumbnailBottomOverlayViewModel = new { progressBar = new {
                    thumbnailOverlayProgressBarViewModel = new { startPercent = 80 } } }
            } } } } } };
        check("Thumbnail view model gives a position for shared video", await Shared() == duration * 80 / 100);
        const string finished = "8000000000000005";
        tv.HistoryContents = Tile(Video, 96);
        await history.ImportAsync(profile, channel, finished, Video, duration, () => true, default);
        var watch = store.ReadWatch(profile);
        PersonalYouTubeItemListGate.SetResume(dto, watch.Progress![finished].Position, duration);
        check("Completed videos clear both fields and remain marked played",
            watch.Marks![channel].Contains(finished) && dto.PlaybackPositionTicks == 0 && dto.PlayedPercentage == null);
        tv.Failure = "forbidden";
        check("Denied lookup keeps existing progress and never sends playback",
            await Shared() == null && tv.Stats.Count == 0 && store.ReadWatch(profile).Progress![item] == progress);
        check("Lookup diagnostics distinguish positions, empty history and permission errors without private data",
            logs.Any(l => l.EndsWith("result=Percentage")) && logs.Any(l => l.EndsWith("result=Exact"))
            && logs.Any(l => l.EndsWith("result=NoPosition")) && logs.Last().EndsWith("result=PermissionDenied")
            && logs.All(l => l.StartsWith("[YT] History lookup ") && !l.Contains(Video) && !l.Contains("private-text")
                && !l.Contains("synthetic") && !l.Contains(item) && !l.Contains("https:")));
    }

    private static async Task CheckPersonalOAuth(PersonalYouTubeStore store, string path, string channel, Action<string, bool> check)
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var id in new[] { owner, other })
        {
            var view = store.Save(id, 0, new[] { channel }, null, false);
            store.Link(id, view.Revision, "synthetic-refresh", default);
        }
        var old = store.Prepare(owner);
        var provider = new Transport();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var linked = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var history = new YouTubeHistory(store, provider, _ => true, settings: null,
            delay: (_, ct) => gate.Task.WaitAsync(ct));
        var denied = false;
        try { await history.AccessAsync(old, default); }
        catch (PersonalYouTubeJobFailure) { denied = true; }
        var refused = false;
        try { await history.PairAsync(owner, old.Revision, "Start", default, () => true, default); }
        catch (InvalidOperationException) { refused = true; }
        check("Paused shared client cannot refresh or sign in", denied && refused && provider.Clients.Count == 0
            && !history.SharedAvailable && !history.CanUse(old) && history.CanTrack && store.IsCurrent(old));
        var client = new OAuthClient("private-client", "private-secret");
        var start = await history.PairAsync(owner, old.Revision, "Start", default, () => true, default,
            "session", (_, revision) => linked.TrySetResult(revision), client);
        var restored = new PersonalYouTubeProfileView { OwnerUserId = owner, Revision = old.Revision };
        history.RestorePair(restored, "session");
        check("Personal approval leaves paused link intact", restored.PersonalPair && restored.HistoryUserCode == "shown"
            && store.IsCurrent(old) && !JsonSerializer.Serialize(start).Contains("private-")
            && provider.Clients.Single() == (client.Id, (string?)null));
        var poll = await history.PairAsync(owner, old.Revision, "Poll", restored.HistoryRequestId!.Value, () => true, default, "session");
        check("Paused link does not imply approval", JsonSerializer.SerializeToElement(poll).GetProperty("State").GetString() == "Waiting");
        gate.SetResult();
        var revision = await linked.Task.WaitAsync(TimeSpan.FromSeconds(4));
        var reopened = new PersonalYouTubeStore(path);
        var own = reopened.Prepare(owner);
        var shared = reopened.Prepare(other);
        var raw = File.ReadAllText(Path.Combine(path, owner.ToString("N") + ".json"));
        check("Personal credentials stay encrypted and out of profile", !raw.Contains("private-") && !raw.Contains("synthetic-refresh")
            && !raw.Contains(client.Pack("synthetic-refresh")) && own.ApiKey == null && own.Channels.SequenceEqual(old.Channels));
        check("Approved personal link replaces only original owner", own.PersonalOAuth && own.Revision == revision
            && own.HistoryLink != old.HistoryLink && history.CanUse(own) && !history.CanUse(shared)
            && !store.IsCurrent(old) && !store.IsCurrent(own with { PersonalOAuth = false })
            && provider.Clients.Last() == (client.Id, client.Secret));
        await CheckFallback(reopened, shared, own, channel, check);
        var after = new Transport { Tokens = 1 };
        using var restarted = new YouTubeHistory(reopened, after, _ => true, "shared-id", "shared-secret", "", "");
        await restarted.AccessAsync(own, default);
        await restarted.AccessAsync(shared, default);
        check("Restart selects client and quota by profile", after.Clients.Count == 2 &&
            after.Clients[0] == (client.Id, client.Secret) && after.Clients[1] == ("shared-id", "shared-secret")
            && restarted.QuotaIdentity(own) == "oauth:" + client.Id && restarted.QuotaIdentity(shared) == "oauth:shared-id");
        var activeStart = await restarted.PairAsync(other, shared.Revision, "Start", default, () => true, default,
            "switch", null, client);
        var request = JsonSerializer.SerializeToElement(activeStart).GetProperty("RequestId").GetGuid();
        var switching = await restarted.PairAsync(other, shared.Revision, "Poll", request, () => true, default, "switch");
        await restarted.PairAsync(other, shared.Revision, "Cancel", request, () => true, default, "switch");
        check("Cancelled switch keeps active shared access", JsonSerializer.SerializeToElement(switching).GetProperty("State").GetString() == "Waiting"
            && reopened.IsCurrent(shared) && await restarted.AccessAsync(shared, default) == "synthetic-access"
            && restarted.QuotaIdentity(shared) == "oauth:shared-id");
        await restarted.PairAsync(owner, revision, "Disconnect", default, () => true, default);
        var reset = reopened.Prepare(owner);
        check("Disconnect clears only personal client", !reset.PersonalOAuth && reset.HistoryLink == Guid.Empty
            && reopened.IsCurrent(shared) && reset.Channels.SequenceEqual(old.Channels));
    }

    private static async Task CheckFallback(PersonalYouTubeStore store, PersonalYouTubeStore.Prepared shared,
        PersonalYouTubeStore.Prepared personal, string channel, Action<string, bool> check)
    {
        var provider = new Transport { FallbackChannel = channel };
        using var http = new HttpClient(provider);
        var charges = new List<(string Endpoint, Guid Owner)>();
        string? key = "synthetic-server";
        bool deny = false;
        var catalog = new PersonalYouTubeCatalog(store, http, (endpoint, id) => {
            if (deny) throw new PersonalYouTubeJobFailure("PersonalSearchLimit");
            charges.Add((endpoint, id));
        }) { ServerApiKey = () => key };
        var owner = shared.OwnerUserId;
        var view = store.Read(owner);
        var off = new Transport { Tokens = 1 };
        using var disabled = new YouTubeHistory(store, off, _ => true, "", "", "TVHTML5", "5.20260901");
        catalog.ReplaceHistory(disabled);
        check("Quota labels distinguish personal OAuth, personal API key and server fallback",
            PersonalYouTubeCatalog.GetQuotaSource(store.Read(personal.OwnerUserId), catalog) == QuotaSource.PersonalOAuth &&
            PersonalYouTubeCatalog.GetQuotaSource(view with { HistoryLink = Guid.Empty, HasApiKey = true }, catalog) == QuotaSource.PersonalApiKey &&
            PersonalYouTubeCatalog.GetQuotaSource(view, catalog) == QuotaSource.ServerApiKey);
        check("Disabled shared OAuth switches quota only for affected profiles", catalog.ServerKeyFallback(view)
            && !catalog.UsesOwnQuota(view) && PersonalYouTubeQuotaView.From(view, catalog) == null
            && catalog.UsesOwnQuota(store.Read(personal.OwnerUserId)) && !disabled.CanUse(shared));
        var search = await catalog.LookupAsync(owner, shared.Revision, "example", null, null!, default);
        var direct = await catalog.LookupAsync(owner, shared.Revision, channel, null, null!, default);
        var page = await catalog.ReadPageAsync(shared, channel, null, default);
        check("Server key handles search, direct lookup and uploads without OAuth", search.ErrorCode == null
            && direct.Items.Length == 1 && page.Videos.Single().Id == Video && off.Clients.Count == 0
            && provider.ServerCalls.SequenceEqual(new[] { "search", "channels", "channels", "playlistItems" })
            && charges.SequenceEqual(new[] { ("/search?", owner), ("/channels?", owner), ("/channels?", owner), ("/playlistItems?", owner) })
            && store.IsCurrent(shared) && store.Read(owner).Usage == view.Usage);
        deny = true;
        var blocked = await catalog.LookupAsync(owner, shared.Revision, "example", null, null!, default);
        check("Fallback obeys owner quota", blocked.ErrorCode == "PersonalSearchLimit" && provider.ServerCalls.Count == 4);
        deny = false;
        key = null;
        var missing = await catalog.LookupAsync(owner, shared.Revision, "example", null, null!, default);
        check("No shared key preserves the saved connection without HTTP", !catalog.ServerKeyFallback(view)
            && missing.ErrorCode == "MissingKey" && provider.ServerCalls.Count == 4 && off.Clients.Count == 0 && store.IsCurrent(shared));
        key = "synthetic-server";
        await catalog.LookupAsync(personal.OwnerUserId, personal.Revision, "example", null, null!, default);
        check("Personal OAuth never switches to shared key", off.Clients.Single().Id == "private-client"
            && !provider.MissingAuth && provider.Catalog == 1 && charges.Count == 4);
        var on = new Transport { Tokens = 1 };
        using var enabled = new YouTubeHistory(store, on, _ => true, "shared-id", "shared-secret", "TVHTML5", "5.20260901");
        catalog.ReplaceHistory(enabled);
        await catalog.LookupAsync(owner, shared.Revision, "example", null, null!, default);
        check("Quota labels distinguish restored server OAuth from personal OAuth",
            PersonalYouTubeCatalog.GetQuotaSource(view, catalog) == QuotaSource.ServerOAuth &&
            PersonalYouTubeCatalog.GetQuotaSource(store.Read(personal.OwnerUserId), catalog) == QuotaSource.PersonalOAuth);
        check("Re-enabling restores saved OAuth on same revision", catalog.UsesOwnQuota(view) && !catalog.ServerKeyFallback(view)
            && on.Clients.Single().Id == "shared-id" && provider.Catalog == 2 && !provider.MissingAuth
            && charges.Count == 4 && store.IsCurrent(shared) && enabled.CanUse(shared));
        var denied = await catalog.SubscriptionsAsync(owner, shared.Revision, null, default);
        var unlinked = await catalog.SubscriptionsAsync(Guid.NewGuid(), 0, null, default);
        var stale = false;
        try { await catalog.SubscriptionsAsync(personal.OwnerUserId, personal.Revision - 1, null, default); }
        catch (InvalidOperationException) { stale = true; }
        check("Subscriptions require a current personal OAuth profile before HTTP", stale &&
            denied.ErrorCode == "PersonalOAuthRequired" && unlinked.ErrorCode == denied.ErrorCode &&
            provider.SubscriptionQueries.Count == 0 && provider.ServerCalls.Count == 4 && on.Clients.Count == 1);
        var before = store.Read(personal.OwnerUserId);
        var subscriptions = await catalog.SubscriptionsAsync(personal.OwnerUserId, personal.Revision, null, default);
        var last = await catalog.SubscriptionsAsync(personal.OwnerUserId, personal.Revision, subscriptions.NextPageToken, default);
        var updated = store.Read(personal.OwnerUserId);
        check("Subscription pages use bearer, mine and escaped continuation without search quota", !provider.MissingAuth &&
            provider.SubscriptionQueries.Count == 2 && provider.SubscriptionQueries.All(q => q.Contains("mine=true") &&
                q.Contains("part=snippet") && q.Contains("maxResults=50") && q.Contains("order=alphabetical")) &&
            provider.SubscriptionQueries.Last().Contains("pageToken=a%2Fb%2B%3D") && on.Clients.Last().Id == "private-client" &&
            updated.Usage!.OtherUnits == before.Usage!.OtherUnits + 2 && updated.Usage.SearchCalls == before.Usage.SearchCalls &&
            updated.Channels.SequenceEqual(before.Channels) && store.IsCurrent(personal));
        check("Only valid subscribed channel IDs and safe thumbnails survive", subscriptions.Items.Length == 2 &&
            subscriptions.Items[0].Id == "UC" + new string('1', 22) && subscriptions.Items[0].Image == "https://yt3.ggpht.com/avatar"
            && subscriptions.Items[1].Image == null && last.Items.Length == 0 && last.NextPageToken == null);
        var rejected = new Transport { Answers = new(new[] { "invalid_grant" }) };
        using var invalid = new YouTubeHistory(store, rejected, _ => true, "shared-id", "shared-secret", "", "");
        catalog.ReplaceHistory(invalid);
        var failure = await catalog.LookupAsync(owner, shared.Revision, "example", null, null!, default);
        check("Rejected Google grant does not consume server quota", failure.ErrorCode == "HistoryAuthFailed"
            && charges.Count == 4 && provider.ServerCalls.Count == 4);
    }

    private static async Task CheckManual(PersonalYouTubeStore store, string path, string channel, Action<string, bool> check)
    {
        var owner = Guid.NewGuid();
        var view = store.Save(owner, 0, new[] { channel }, null, false);
        store.Link(owner, view.Revision, "synthetic-refresh", default);
        var profile = store.Prepare(owner);
        const string folder = "8000000000000040";
        var node = new Remote.Node(Node, folder, "Video", null, new() {
            RunTimeTicks = 1967 * Second, ProviderIds = new() { ["YouTube"] = Video } }, channel);
        var tree = new Remote.Tree(profile, new() {
            [channel] = new(new(folder, null, "Channel", null, null, channel), new[] { node }, null, new(50, (false, false)))
        }, 50);
        object Menu(string label, string token) => new { menuServiceItemRenderer = new {
            text = new { runs = new[] { new { text = label } } },
            serviceEndpoint = new { feedbackEndpoint = new { feedbackToken = token } }
        } };
        object Row(string id, string label, string token) => new { tileRenderer = new {
            onSelectCommand = new { watchEndpoint = new { videoId = id, startTimeSeconds = 1838 } },
            onLongPressCommand = new { showMenuCommand = new { menu = new { menuRenderer = new {
                items = new[] { Menu("Not interested", "wrong"), Menu(label, token) }
            } } } }
        } };
        var provider = new Transport { Tokens = 1 };
        var logs = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var history = new YouTubeHistory(store, provider, user => user == owner, "test", "test", "TVHTML5", "5.20260901")
            { TreeFor = _ => tree, LookupLog = logs.Enqueue, ReportLog = logs.Enqueue };
        history.Track(profile);
        Task Mark(bool played)
        {
            DateTimeOffset? stamp = null;
            store.SetPlayed(profile, channel, new[] { Node }, played, () => true, default, at => stamp = at);
            if (stamp == null) return Task.CompletedTask;
            history.Protect(owner, Video);
            return history.ManualMark(tree, node, played, stamp.Value);
        }
        bool Played() => store.ReadWatch(profile).Marks?.GetValueOrDefault(channel)?.Contains(Node) == true;
        store.SaveProgress(profile, channel, Node, 1838 * Second, false, DateTimeOffset.UtcNow.AddMinutes(-1));
        var mark = Mark(true);
        check("Manual mark commits locally without waiting for YouTube", Played() && !mark.IsCompleted
            && store.ReadWatch(profile).Progress![Node].Position == 0);
        await mark;
        check("Completion sends a zero-length position update, never an invented interval",
            provider.Player == 1 && provider.Stats.Count == 2 && provider.Stats[1].Query.Contains("st=1967&et=1967&cmt=1967")
            && history.Status(owner) == "MarkAccepted");
        await Mark(true);
        check("Duplicate played requests are idempotent", provider.Player == 1);
        provider.HistoryContents = new[] { Row("other_12345", "Remove from watch history", "wrong"),
            Row(Video, "Remove from watch history", "specific-action") };
        await Mark(false);
        check("Removal uses the same nested context.client and TV headers as the history read",
            provider.ValidFeedbackRequests == 1);
        check("Unplayed removes only the requested history entry, without reporting playback", !Played()
            && provider.Feedback.SequenceEqual(new[] { "specific-action" }) && provider.Stats.Count == 2
            && history.Status(owner) == "MarkRemoved" && !provider.MissingAuth);
        check("Delayed history cannot immediately undo removal",
            !store.SaveProgress(profile, channel, Node, 1838 * Second, false, DateTimeOffset.UtcNow, imported: true));
        check("A later new view can restore progress",
            store.SaveProgress(profile, channel, Node, 93 * Second, false, DateTimeOffset.UtcNow.AddMinutes(2), imported: true));
        provider.HistoryContents = new[] { Row(Video, "Delete playlist", "wrong") };
        var rejected = Mark(false);
        var during = DateTimeOffset.UtcNow;
        check("An in-flight removal blocks both percentage and exact imports",
            !store.SaveProgress(profile, channel, Node, 1967 * Second, true, during, imported: true, estimated: true)
            && !store.SaveProgress(profile, channel, Node, 400 * Second, false, during, imported: true));
        await rejected;
        check("Other feedback actions are never used as removal", !Played() && provider.Feedback.Count == 1
            && history.Status(owner) == "MarkFailed");
        check("A delayed read and a restored cache cannot resolve a rejected removal",
            !store.SaveProgress(profile, channel, Node, 1967 * Second, true, during, imported: true)
            && store.SaveBatch(profile, new[] { new PersonalYouTubeStore.Checkpoint(channel, Node, 1967 * Second, true, true) },
                DateTimeOffset.UtcNow, restore: true).Count == 0);
        var events = new List<UserItemDataDto>();
        history.Publish = (_, rows) => { events.AddRange(rows); return Task.CompletedTask; };
        provider.Resume = 0;
        provider.HistoryContents = new[] { new { videoRenderer = new { videoId = Video,
            thumbnailOverlays = new[] { new { thumbnailOverlayResumePlaybackRenderer = new { percentDurationWatched = 100 } } }
        } } };
        await history.Detail(owner, Video, 1967 * Second);
        check("Fresh detail percentage resolves a rejected removal and updates the channel",
            Played() && store.ReadWatch(profile).Progress![Node] is { Manual: false, NeedsRead: false, Count: 1 }
            && events.Any(d => d.ItemId == Node && d.Played)
            && events.Any(d => d.ItemId == folder && d.UnplayedItemCount == 0)
            && provider.Feedback.Count == 1 && provider.Stats.Count == 2);
        store.SetPlayed(profile, channel, new[] { Node }, false, () => true, default, _ => { });
        await Task.Delay(10);
        var reopened = new PersonalYouTubeStore(path);
        var startup = new Transport { Tokens = 1, HistoryContents = Array.Empty<object>(),
            Uploads = _ => provider.HistoryContents! };
        using (var restarted = new YouTubeHistory(reopened, startup, user => user == owner, "test", "test", "TVHTML5", "5.20260901")
            { TreeFor = _ => tree, LookupLog = logs.Enqueue, ReportLog = logs.Enqueue })
        {
            restarted.Track(profile);
            check("Restart repairs a legacy manual unplayed marker from uploads without any write to YouTube",
                await restarted.Tick(owner, false) == "Synced" && Played() && startup.UploadRequests.Count == 1
                && startup.Feedback.Count == 0 && startup.Player == 0 && startup.Stats.Count == 0);
        }
        store.SaveProgress(profile, channel, Node, 45 * Second, false, DateTimeOffset.UtcNow);
        var plays = provider.Player;
        provider.HistoryContents = new { nextContinuationData = new { continuation = "next-page" } };
        provider.Next = new[] { Row(Video, "Remove from history", "older-action") };
        provider.Failure = "unprocessed";
        var pending = Mark(true);
        await Mark(false).WaitAsync(TimeSpan.FromSeconds(5));
        await pending;
        check("Latest choice wins and older history uses its own menu action",
            !Played() && provider.Player == plays && provider.Feedback.Last() == "older-action");
        check("HTTP success without isProcessed is not a confirmed deletion",
            history.Status(owner) == "MarkFailed" && provider.Feedback.Count == 2);
        provider.Failure = "forbidden";
        await Mark(true);
        check("A rejected played request keeps the local mark until a fresh position is available",
            Played() && history.Status(owner) == "MarkFailed" && store.ReadWatch(profile).Progress![Node].NeedsRead);
        provider.Failure = null;
        provider.Resume = 1838;
        await history.Detail(owner, Video, 1967 * Second);
        check("A fresh partial position clears an unsuccessful completion",
            !Played() && store.ReadWatch(profile).Progress![Node] is { Count: 0, Position: 1838 * Second, NeedsRead: false });
        plays = provider.Player;
        provider.HistoryContents = new[] { new { videoRenderer = new { videoId = Video, startTimeSeconds = 1967 } } };
        await Mark(true);
        check("A separate read confirms the finished state", history.Status(owner) == "MarkConfirmed"
            && provider.Player == plays + 1 && logs.Any(l => l.Contains("result=MarkConfirmed")));
        var stale = Mark(false);
        store.Link(owner, profile.Revision, null, default);
        await stale;
        check("Profile disconnect cancels pending transmission", provider.Player == plays + 1 && provider.Feedback.Count == 2);
        check("Manual synchronization never logs action tokens or identifiers",
            logs.All(l => !l.Contains("specific-action") && !l.Contains("older-action") && !l.Contains(Video)
                && !l.Contains(Node) && !l.Contains("https:") && !l.Contains(owner.ToString("N"))));
    }

    private static async Task CheckUploads(PersonalYouTubeStore store, string channel, Action<string, bool> check)
    {
        var owner = Guid.NewGuid();
        var view = store.Save(owner, 0, new[] { channel }, null, false);
        store.Link(owner, view.Revision, "synthetic-refresh", default);
        var profile = store.Prepare(owner);
        var now = DateTimeOffset.UtcNow;
        const string folder = "8000000000000090";
        Remote.Node NodeFor(int n, int seconds) => new("800000000000009" + n, folder, "Video", null, new() {
            RunTimeTicks = seconds * Second, ProviderIds = new() { ["YouTube"] = "uploads_00" + n } }, channel);
        var nodes = new[] { NodeFor(1, 2087), NodeFor(2, 1871), NodeFor(3, 1967), NodeFor(4, 2741),
            NodeFor(5, 120), NodeFor(6, 200), NodeFor(7, 500) };
        var tree = new Remote.Tree(profile, new() {
            [channel] = new(new(folder, null, "Channel", null, null, channel), nodes, null, new(50, (false, false)))
        }, 50);
        object Tile(int n, int percent, int seconds = 0) => new { tileRenderer = new {
            onSelectCommand = new { watchEndpoint = new { videoId = "uploads_00" + n, startTimeSeconds = seconds } },
            header = new { tileHeaderRenderer = new { thumbnailOverlays = new[] {
                new { thumbnailOverlayResumePlaybackRenderer = new { percentDurationWatched = percent } }
            } } }
        } };
        var provider = new Transport { Tokens = 1, HistoryContents = new[] { Tile(1, 10, 32) } };
        var logs = new List<string>();
        var events = new List<UserItemDataDto>();
        YouTubeHistory Create() => new(store, provider, id => id == owner, "test", "test", "TVHTML5", "5.20260901", () => now)
        {
            TreeFor = _ => tree, LookupLog = logs.Add,
            Publish = (_, rows) => { events.AddRange(rows); return Task.CompletedTask; }
        };
        using var history = Create();
        history.Track(profile);
        store.SetPlayed(profile, channel, new[] { nodes[4].Id }, true, () => true, default);
        provider.Uploads = page =>
        {
            if (page == 1)
                return new { items = new[] { Tile(1, 99), Tile(2, 100), Tile(5, 80), Tile(8, 80) },
                    nextContinuationData = new { continuation = "uploads-next" } };
            if (page < 4) return new { items = new[] { Tile(3, 91, 1838), Tile(8, 70) },
                nextContinuationData = new { continuation = "uploads-next-" + page } };
            history.Protect(owner, "uploads_006");
            return new { items = new[] { Tile(4, 100), Tile(6, 100), Tile(7, 0) },
                nextContinuationData = new { continuation = "uploads-next-more" } };
        };
        check("Upload supplement completes alongside the first automatic read", await history.Tick(owner, false) == "Synced"
            && provider.UploadRequests.SequenceEqual(new[] { "VLUU" + channel.Substring(2),
                "uploads-next", "uploads-next-2", "uploads-next-3" }));
        var saved = store.ReadWatch(profile);
        check("Fourth page covers the tail even after duplicate uploads",
            saved.Marks![channel].Contains(nodes[3].Id) && logs.Any(l => l.Contains("Uploads pages=4")));
        check("Precise feed position beats a conflicting playlist thumbnail",
            saved.Progress![nodes[0].Id].Position == 32 * Second);
        check("Uploads recover completed and partial videos from different pages",
            saved.Marks![channel].SetEquals(new[] { nodes[1].Id, nodes[3].Id, nodes[4].Id })
            && saved.Progress[nodes[2].Id].Position == 1838 * Second && !saved.Progress[nodes[2].Id].Estimated);
        check("Missing, unrelated, protected and manually marked rows cannot invent any progress",
            saved.Progress.Count == 4 && !saved.Progress.ContainsKey(nodes[4].Id));
        check("Supplement publishes card progress and folder counts",
            events.Any(e => e.ItemId == folder && e.UnplayedItemCount == 4)
            && events.Any(e => e.ItemId == nodes[2].Id && e.PlayedPercentage is > 93 and < 94));
        check("No playback, keys, private identifiers or raw playlist responses",
            provider.Stats.Count == 0 && provider.Player == 0 && provider.Catalog == 0 && !provider.MissingAuth
            && logs.Any(l => l.Contains("saved=3")) && logs.All(l => !l.Contains("uploads_") && !l.Contains("uploads-next")
                && !l.Contains(channel) && !l.Contains("VLUU")));
        now = now.AddMinutes(6);
        check("Channel navigation does not repeat playlist scan", await history.Channel(owner) == "Synced"
            && provider.UploadRequests.Count == 4);
        provider.Uploads = _ => throw new HttpRequestException("private-text");
        using var restart = Create();
        restart.Track(profile);
        check("Supplement failure cannot break normal history sync",
            await restart.Tick(owner, false) == "Synced" && provider.UploadRequests.Count == 5
            && logs.All(l => !l.Contains("private-text")));
    }

    private static async Task CheckMigration(PersonalYouTubeStore store, string channel, Action<string, bool> check)
    {
        var owner = Guid.NewGuid();
        var original = store.Save(owner, 0, new[] { channel }, null, false);
        store.Link(owner, original.Revision, "synthetic-refresh", default);
        var profile = store.Prepare(owner);
        const string folder = "8000000000000080", item = "8000000000000081";
        var node = new Remote.Node(item, folder, "Video", null, new() {
            RunTimeTicks = 600 * Second, ProviderIds = new() { ["YouTube"] = Video } }, channel);
        var tree = new Remote.Tree(profile, new() {
            [channel] = new(new(folder, null, "Channel", null, null, channel), new[] { node }, null, new(50, (false, false)))
        }, 50);
        object Page(int page) => new { gridRenderer = new {
            items = new[] { new { videoRenderer = new { videoId = "other_12345", startTimeSeconds = 17 } } },
            continuations = new[] { new { nextContinuationData = new { continuation = "next-page-" + page } } }
        } };
        var last = new { gridContinuation = new { items = new[] {
            new { videoRenderer = new { videoId = Video, startTimeSeconds = 583 } }
        } } };
        var now = DateTimeOffset.UtcNow;
        YouTubeHistory Create(Transport transport) => new(store, transport, id => id == owner, "test", "test",
            "TVHTML5", "5.20260901", () => now) { TreeFor = _ => tree, LookupLog = _ => { } };
        var provider = new Transport { Tokens = 1, HistoryContents = Page(1), Next = last };
        using (var first = Create(provider))
        {
            first.TreeFor = _ => null;
            first.Register(owner);
            check("Existing linked profile waits for restored listings", await first.Tick(owner, false) == "Waiting"
                && provider.Reads == 0 && store.LastImport(profile) == null);
            first.TreeFor = _ => tree;
            provider.Next = Page(1);
            check("Repeated continuation never stamps the profile as complete",
                await first.Tick(owner, false) == "Failed" && provider.Reads == 2 && store.LastImport(profile) == null);
            check("Failed startup observes retry delay", await first.Channel(owner) == "Cached");
        }
        var retry = new Transport { Tokens = 1, HistoryContents = Page(1), ContinuePage = index => index <= 20 ? Page(index) : last };
        using (var resumed = Create(retry))
        {
            resumed.Track(profile);
            check("Automatic import pauses after twenty pages", await resumed.Tick(owner, false) == "Partial"
                && retry.Reads == 20 && store.LastImport(profile) == null);
            check("Partial progress visible only for current owner and revision",
                resumed.Progress(owner, profile.Revision) is { State: "Partial", Pages: 20, Entries: 20 }
                && resumed.Progress(owner, profile.Revision + 1) == null && resumed.Progress(Guid.NewGuid(), profile.Revision) == null);
            now = now.AddMinutes(1);
            check("Automatic follow-up finds older watched video without manual request",
                await resumed.Tick(owner, false) == "Synced" && retry.Reads == 21 && store.ReadWatch(profile).Marks![channel].Contains(item)
                && retry.Player == 0 && retry.Stats.Count == 0);
            check("Completed import persists aggregate counts without a profile revision change",
                store.LastImport(profile) is { Pages: 21, Entries: 21, Matched: 1 } && store.IsCurrent(profile)
                && resumed.Progress(owner, profile.Revision) is { Videos: 1, Finished: 1, InProgress: 0, Matched: 1 });
        }
        var again = new Transport { Tokens = 1, HistoryContents = Page(1), Next = last };
        using var restart = Create(again);
        restart.Track(store.Prepare(owner));
        check("Restart reads only newest page after successful import",
            await restart.Tick(owner, false) == "Synced" && again.Reads == 1 && store.LastImport(profile)?.Pages == 21);
        var expanded = store.Save(owner, profile.Revision, new[] { channel, "UC" + new string('b', 22) }, null, false);
        check("Adding a channel invalidates coverage and stale writes", store.LastImport(store.Prepare(owner)) == null
            && !store.CompleteImport(profile, new(now, 2, 2, 1)));
        var updated = store.Prepare(owner);
        store.CompleteImport(updated, new(now, 1, 1, 1));
        var disconnected = store.Link(owner, expanded.Revision, null, default);
        store.Link(owner, disconnected.Revision, "synthetic-refresh", default);
        check("New Google link starts with no completion marker", store.LastImport(store.Prepare(owner)) == null);
    }

    private static async Task CheckSync(PersonalYouTubeStore store, Guid owner, string channel, Action<string, bool> check)
    {
        var profile = store.Prepare(owner);
        var now = DateTimeOffset.UtcNow;
        const string folder = "8000000000000070", first = "8000000000000071", second = "8000000000000072";
        const string another = "other_12345";
        Remote.Node Item(string id, string video) => new(id, folder, "Video", null, new() {
            RunTimeTicks = 600 * Second, ProviderIds = new() { ["YouTube"] = video } }, channel);
        var nodes = new[] { Item(first, Video), Item(second, another) };
        var tree = new Remote.Tree(profile, new() {
            [channel] = new(new(folder, null, "Channel", null, null, channel), nodes, nodes, new(50, (false, false)))
        }, 50);
        var provider = new Transport { Tokens = 1, Resume = 190,
            EnterBrowse = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ReleaseBrowse = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        object Entry(string id, int seconds) => new { videoRenderer = new { videoId = id,
            navigationEndpoint = new { watchEndpoint = new { startTimeSeconds = seconds } } } };
        provider.HistoryContents = new[] { Entry(Video, 480), Entry(another, 589) };
        var events = new System.Collections.Concurrent.ConcurrentQueue<(Guid Owner, UserItemDataDto[] Rows)>();
        using var history = new YouTubeHistory(store, provider, id => id == owner, "test", "test", "TVHTML5", "5.20260901", () => now) {
            TreeFor = _ => tree, Publish = (id, rows) => { events.Enqueue((id, rows)); return Task.CompletedTask; },
            ReportLog = _ => { }, LookupLog = _ => { }
        };
        history.Track(profile);
        var batch = history.Tick(owner, false);
        await provider.EnterBrowse.Task.WaitAsync(TimeSpan.FromSeconds(3));
        check("Channel opens share the scheduled history request", ReferenceEquals(batch, history.Channel(owner))
            && ReferenceEquals(batch, history.Channel(owner)) && provider.Reads == 1);
        var other = Guid.NewGuid();
        check("Unlinked owner never joins another account's sync", await history.Channel(other) == "Unavailable");
        await history.Detail(owner, Video, 600 * Second).WaitAsync(TimeSpan.FromSeconds(3));
        long Position() => store.ReadWatch(profile).Progress![first].Position;
        check("Detail bypasses blocked feed and publishes the exact position", Position() == 190 * Second
            && !batch.IsCompleted && events.Any(e => e.Rows.Any(d => d.ItemId == first && d.PlaybackPositionTicks == 190 * Second)));
        provider.ReleaseBrowse.SetResult();
        check("Older feed cannot override detail, other videos update in same pass",
            await batch == "Synced" && Position() == 190 * Second && store.ReadWatch(profile).Marks![channel].Contains(second));
        check("User event includes video and updated channel count", events.All(e => e.Owner == owner)
            && events.Any(e => e.Rows.Any(d => d.ItemId == second && d.Played)
                && e.Rows.Any(d => d.ItemId == folder && d.UnplayedItemCount == 1)));
        check("Navigation inside one minute uses cache", await history.Channel(owner) == "Cached" && provider.Reads == 1);
        var shared = new BaseItemDto { Id = "43", UserData = new() { ItemId = "43" } };
        var native = shared.UserData;
        history.SharedView(owner, Video, shared, 600 * Second, false);
        check("Shared list uses cached copy and leaves native data unchanged", native.PlaybackPositionTicks == 0
            && shared.UserData.PlaybackPositionTicks == 190 * Second && provider.Reads == 1);
        provider.HistoryContents = new[] { Entry(Video, 260) };
        now = now.AddMinutes(1);
        check("Stale channel starts one fresh read", await history.Channel(owner) == "Synced" && Position() == 260 * Second
            && events.Any(e => e.Rows.Any(d => d.ItemId == "43" && d.PlaybackPositionTicks == 260 * Second)));
        await history.Tick(owner, true);
        now = now.AddMinutes(4);
        check("Active session waits five minutes", await history.Tick(owner, true) == "Cached");
        now = now.AddMinutes(1);
        check("Active session refreshes at five minutes", await history.Tick(owner, true) == "Synced");
        now = now.AddMinutes(29);
        check("Inactive session waits thirty minutes", await history.Tick(owner, false) == "Cached");
        now = now.AddMinutes(1);
        check("Inactive session refreshes after thirty minutes", await history.Tick(owner, false) == "Synced");
        now = now.AddMinutes(2);
        check("Opening Emby refreshes stale data", await history.Tick(owner, true) == "Synced");
        provider.HistoryContents = new { continuations = new[] { new { nextContinuationData = new { continuation = "next-page" } } } };
        provider.Next = new[] { Entry(Video, 390) };
        var reads = provider.Reads;
        check("Full sync follows continuation without fetching each player", await history.FullSync(owner) == "Synced"
            && provider.Reads == reads + 2 && Position() == 390 * Second && provider.Player == 1 && provider.Stats.Count == 0);
        history.Issue(profile, "running", Video, 600 * Second, channel, first);
        await history.Observe(owner, first, new("running", Event.Start, 390 * Second, false), DateTimeOffset.UtcNow);
        provider.HistoryContents = new[] { Entry(Video, 570) };
        await history.FullSync(owner);
        await history.Detail(owner, Video, 600 * Second);
        check("Active playback blocks both import paths", Position() == 390 * Second && provider.Player == 1);
        history.Removed(owner);
        check("Unlink discards the feed", !history.Tracked(owner) && await history.FullSync(owner) == "Unavailable");
    }

    internal static async Task Run(string path, Action<string, bool> check)
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var channel = "UC" + new string('a', 22);
        var now = DateTimeOffset.UtcNow;
        var store = new PersonalYouTubeStore(path);
        var settings = new HistorySettings { ClientId = "test-id", ClientSecret = "test-client-secret" };
        store.SaveHistorySettings(settings);
        check("Shared credentials survive restart without plaintext secret",
            new PersonalYouTubeStore(path).ReadHistorySettings()?.ClientSecret == settings.ClientSecret &&
            !File.ReadAllText(Path.Combine(path, "history-settings.bin")).Contains(settings.ClientSecret));
        var legacy = JsonSerializer.Deserialize<HistorySettings>(JsonSerializer.Serialize(new {
            settings.ClientId, settings.ClientSecret, PlayerClient = "legacy", PlayerVersion = "obsolete" }))!;
        check("Old player fields ignored while retaining shared credentials", legacy.Valid() &&
            legacy.ClientSecret == settings.ClientSecret && legacy.ClientId == settings.ClientId &&
            !JsonSerializer.Serialize(legacy).Contains("Player"));
        using (var automatic = new YouTubeHistory(store, new Transport(), _ => true, legacy))
            check("Shared OAuth starts tracking without player configuration", automatic.CanTrack && automatic.SharedAvailable);
        var off = new HistorySettings { SharedEnabled = false, ClientId = "discard", ClientSecret = "discard" };
        off.RetainCredentials(store.ReadHistorySettings());
        store.SaveHistorySettings(off);
        var disabled = new PersonalYouTubeStore(path).ReadHistorySettings();
        check("Disabling shared keeps saved credentials", disabled is { SharedEnabled: false }
            && disabled.ClientId == settings.ClientId && disabled.ClientSecret == settings.ClientSecret);
        var resume = new HistorySettings { ClientId = settings.ClientId };
        resume.RetainCredentials(disabled);
        check("Re-enable without entering secret again", resume.SharedEnabled && resume.Valid() && resume.ClientSecret == settings.ClientSecret);
        off.RetainCredentials(null);
        check("Personal OAuth needs no server credentials", off.Valid() && off.ClientSecret == "" && off.ClientId == "");
        check("Older saved settings default to enabled", JsonSerializer.Deserialize<HistorySettings>("{}")!.SharedEnabled);
        store.SaveHistorySettings(null);
        check("Clearing settings removes server credential", store.ReadHistorySettings() == null);
        foreach (var saved in new[] { disabled, store.ReadHistorySettings() })
        {
            using var automatic = new YouTubeHistory(store, new Transport(), _ => true, saved);
            check("Tracking available with shared credentials disabled or absent", automatic.CanTrack && !automatic.SharedAvailable);
        }
        var provider = new Transport();
        var steps = System.Threading.Channels.Channel.CreateUnbounded<(TimeSpan Duration, TaskCompletionSource Signal)>();
        async Task Delay(TimeSpan duration, CancellationToken ct)
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await steps.Writer.WriteAsync((duration, signal), ct);
            await signal.Task.WaitAsync(ct);
        }
        async Task<(TimeSpan Duration, TaskCompletionSource Signal)> Step() =>
            await steps.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        var reports = new List<string>();
        using var history = new YouTubeHistory(store, provider, id => id == owner, "test", "test", "test", "1", () => now, Delay)
            { ReportLog = reports.Add };
        var linked = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var browser = new CancellationTokenSource();
        var active = true;
        var view = store.Save(owner, 0, new[] { channel }, null, false);
        store.Save(other, 0, new[] { channel }, "test-personal", false);
        async Task<JsonElement> Pair(string action, Guid id = default) =>
            JsonSerializer.SerializeToElement(await history.PairAsync(owner, view.Revision, action, id, () => active,
                action == "Start" && !browser.IsCancellationRequested ? browser.Token : default, "session",
                (user, revision) => { if (user == owner) linked.TrySetResult(revision); }));
        provider.Answers = new(new[] { "authorization_pending", "slow_down", "network" });
        var start = await Pair("Start");
        check("Device secret stays on server", !start.ToString().Contains("hidden"));
        var pair = start.GetProperty("RequestId").GetGuid();
        var initialPoll = await Pair("Poll", pair);
        check("Pairing observes polling interval", initialPoll.GetProperty("State").GetString() == "Waiting"
            && provider.Tokens == 0);
        check("No last reply before first provider poll", initialPoll.GetProperty("LastGoogleReplyUtc").ValueKind == JsonValueKind.Null
            && initialPoll.GetProperty("Interval").GetInt32() == 2);
        var restored = new PersonalYouTubeProfileView { OwnerUserId = owner, Revision = view.Revision };
        history.RestorePair(restored, "other-session");
        check("Second session cannot retrieve code", restored.HistoryRequestId == null && restored.HistoryUserCode == null);
        history.RestorePair(restored, "session");
        check("Settings resume after navigation", restored.HistoryRequestId == pair && restored.HistoryUserCode == "shown");
        browser.Cancel();
        var lastReply = now;
        foreach (var seconds in new[] { 5, 5, 10, 20 })
        {
            var step = await Step();
            if (provider.Attempts > 0)
            {
                if (seconds != 20) lastReply = now;
                var polled = await Pair("Poll", pair);
                check("Local poll reports last actual reply through backoff " + seconds,
                    polled.GetProperty("LastGoogleReplyUtc").GetDateTimeOffset() == lastReply &&
                    polled.GetProperty("State").GetString() == "Waiting" && !polled.ToString().Contains("hidden"));
            }
            check("Server observes provider delay " + seconds, step.Duration.TotalSeconds == seconds);
            now += step.Duration;
            step.Signal.SetResult();
        }
        check("Server linked after tab suspended without browser polling",
            await linked.Task.WaitAsync(TimeSpan.FromSeconds(4)) == view.Revision + 1 && provider.Attempts == 4);
        check("Late UI status observes committed approval", (await Pair("Poll", pair)).GetProperty("State").GetString() == "Linked");
        view = store.Read(owner);
        var profile = store.Prepare(owner);
        check("OAuth credential encrypted and never presented as API key", profile.ApiKey == null && !view.HasApiKey
            && profile.HistoryLink != Guid.Empty && !File.ReadAllText(Path.Combine(path, owner.ToString("N") + ".json")).Contains("synthetic-refresh"));
        using var http = new HttpClient(provider, disposeHandler: false);
        var catalog = new PersonalYouTubeCatalog(store, http) { History = history, ServerApiKey = () => "server-key" };
        await catalog.LookupAsync(owner, view.Revision, "cats", null, null!, default);
        check("OAuth catalog uses bearer without server key", provider.Catalog == 1 && !provider.MissingAuth);
        now = now.AddHours(2);
        var at = DateTimeOffset.UtcNow.AddMinutes(-3);
        Task Send(string play, Event kind, int position, int elapsed, bool paused = false) =>
            history.Observe(owner, Node, new(play, kind, position * Second, paused), at.AddSeconds(elapsed));
        void Issue(string play) => history.Issue(profile, play, Video, 600 * Second, channel, Node);
        long Position() => store.ReadWatch(profile).Progress![Node].Position;
        Issue("one");
        await history.Observe(other, Node, new("one", Event.Start, 0, false), at);
        await Send("one", Event.Progress, 1, 1);
        check("No account mix or reporting without authorized start", provider.Player == 0);
        await Send("one", Event.Start, 280, 0);
        await Send("one", Event.Progress, 285, 5);
        check("Progress throttled before first flush", provider.Stats.Count == 0);
        await Send("one", Event.Progress, 290, 10, true);
        await Send("one", Event.Progress, 290, 12);
        await Send("one", Event.Stop, 300, 22);
        await Send("one", Event.Stop, 300, 23);
        check("Accepted intervals produce one sanitized result per playback", reports.Count == 1 &&
            reports[0] == "[YT] History report step=Watchtime http=204 result=Accepted");
        check("Exactly one playback with consistent nonce across pause and stop", provider.Stats.Count == 3
            && provider.Nonce?.Length == 16 && provider.Stats.All(u => u.Query.Contains("cpn=" + provider.Nonce))
            && provider.Stats[0].Query.Contains("cmt=280") && !provider.Stats[0].Query.Contains("old"));
        check("Watchtime preserves source parameters and flushes every interval", provider.Stats[1].Query.Contains("st=280&et=290")
            && provider.Stats[2].Query.Contains("st=290&et=300&cmt=300")
            && provider.Stats.Skip(1).All(u => u.Query.Contains("final=1") && u.Query.Contains("vm=a%2Fb")));
        check("Local 05:00 saved and expired access renewed", Position() == 300 * Second && provider.Tokens == 2
            && history.Status(owner) == "Accepted" && !provider.MissingAuth);
        var lookups = provider.Player;
        check("No lookup on revoked request or key-only profile",
            await history.SharedPositionAsync(owner, Video, 600 * Second, () => false, default) == null &&
            await history.SharedPositionAsync(other, Video, 600 * Second, () => true, default) == null && provider.Player == lookups);
        provider.Resume = 300;
        check("Independent readback agrees with last submitted timestamp",
            await history.SharedPositionAsync(owner, Video, 600 * Second, () => true, default) == 300 * Second
            && history.Status(owner) == "Matched");
        provider.Resume = 200;
        await history.ImportAsync(profile, channel, Node, Video, 600 * Second, () => true, default);
        check("Stale reply cannot rewind progress", Position() == 300 * Second);
        provider.Resume = 480;
        await history.ImportAsync(profile, channel, Node, Video, 600 * Second, () => true, default);
        check("Later mobile 08:00 imported without a playback", Position() == 480 * Second && provider.Stats.Count == 3);
        provider.Resume = 0;
        await history.ImportAsync(profile, channel, "8000000000000002", Video, 600 * Second, () => true, default);
        check("History fallback selects matching video", provider.Reads == 1 &&
            store.ReadWatch(profile).Progress!["8000000000000002"].Position == 310 * Second);
        provider.Percentage = true;
        await history.ImportAsync(profile, channel, "8000000000000003", Video, 600 * Second, () => true, default);
        check("Percentage fallback distinguished from exact position",
            store.ReadWatch(profile).Progress!["8000000000000003"] is { Estimated: true, Position: 420 * Second });
        at = DateTimeOffset.UtcNow.AddSeconds(1);
        Issue("two");
        await Send("two", Event.Start, 0, 0);
        await Send("two", Event.Progress, 580, 1);
        await Send("two", Event.Stop, 595, 16);
        check("Seek gap omitted and completion counted once", provider.Stats.Count == 5
            && provider.Stats.Last().Query.Contains("st=580&et=595") && Position() == 0
            && store.ReadWatch(profile).Progress![Node].Count == 1 && store.ReadPlayed(profile)![channel].Contains(Node));
        Issue("seek-only");
        await Send("seek-only", Event.Start, 0, 17);
        await Send("seek-only", Event.Progress, 598, 18);
        await Send("seek-only", Event.Stop, 598, 19);
        check("Seek to end alone never increments count or sends a view", provider.Stats.Count == 5
            && store.ReadWatch(profile).Progress![Node].Count == 1);
        provider.Unsafe = true;
        Issue("three");
        await Send("three", Event.Start, 0, 20);
        await Send("three", Event.Stop, 7, 27);
        check("Reject untrusted URL before either beacon and retain progress", provider.Stats.Count == 5
            && Position() == 7 * Second && history.Status(owner) == "ReportFailed");
        provider.Unsafe = false;
        check("Invalid tracking destination diagnosed locally", reports.Last().EndsWith("step=WatchtimeUrl http=none result=UntrustedUrl"));
        provider.WrongVideo = true;
        Issue("four");
        await Send("four", Event.Start, 0, 30);
        await Send("four", Event.Stop, 8, 38);
        check("Reject mismatched player identity", provider.Stats.Count == 5);
        provider.WrongVideo = false;
        check("Video mismatch distinguished from HTTP failure", reports.Last().EndsWith("step=Player http=200 result=VideoMismatch"));
        provider.Deny = true;
        Issue("five");
        await Send("five", Event.Start, 0, 40);
        await Send("five", Event.Stop, 10, 50);
        check("Rejected beacon is not a successful sync", history.Status(owner) == "AuthFailed" && Position() == 10 * Second);
        provider.Deny = false;
        check("Playback 401 attributed to first beacon", reports.Last().EndsWith("step=Playback http=401 result=HttpRejected"));
        var elapsed = 51;
        foreach (var (failure, expected) in new[] {
            ("refused", "step=Player http=200 result=Unplayable"),
            ("missing", "step=PlaybackUrl http=none result=MissingTracking"),
            ("timeout", "step=Player http=none result=TimedOutOrCancelled"),
            ("forbidden", "step=Player http=403 result=PermissionDenied"),
            ("watchtime", "step=Watchtime http=400 result=HttpRejected")
        })
        {
            provider.Failure = failure;
            Issue(failure);
            await Send(failure, Event.Start, 0, elapsed);
            await Send(failure, Event.Stop, 6, elapsed + 6);
            check("Diagnostic " + failure, reports.Last() == "[YT] History report " + expected);
            elapsed += 10;
        }
        provider.Failure = null;
        check("No identifiers, URLs, remote error text or credentials in history logs", reports.All(r =>
            !r.Contains(Video) && !r.Contains(Node) && !r.Contains(owner.ToString("N"))
            && !r.Contains("private-text") && !r.Contains("synthetic") && !r.Contains("https:")));
        await CheckTv(store, owner, check);
        await CheckResume(store, owner, channel, check);
        await CheckSync(store, owner, channel, check);
        await CheckMigration(store, channel, check);
        await CheckUploads(store, channel, check);
        await CheckPersonalOAuth(store, path, channel, check);
        await CheckManual(store, path, channel, check);
        Issue("six");
        await Send("six", Event.Start, 0, 60);
        var count = provider.Stats.Count;
        var blocked = false;
        try { store.Save(owner, view.Revision, view.Channels, "replacement", false); }
        catch (InvalidOperationException) { blocked = true; }
        check("A personal key cannot overwrite a linked credential", blocked && store.IsCurrent(profile));
        await Pair("Disconnect");
        await Send("six", Event.Stop, 5, 65);
        check("Disconnect invalidates issued sessions and old snapshots", !store.IsCurrent(profile)
            && store.Read(owner).HistoryLink == Guid.Empty && provider.Stats.Count == count
            && store.Prepare(other).ApiKey == "test-personal");
        view = store.Read(owner);
        async Task<string?> WaitForResult()
        {
            var display = new PersonalYouTubeProfileView { OwnerUserId = owner, Revision = view.Revision };
            for (var i = 0; i < 100; i++)
            {
                history.RestorePair(display, "session");
                if (display.HistoryStatus != "Waiting") return display.HistoryStatus;
                await Task.Delay(10);
            }
            return null;
        }
        var cancel = (await Pair("Start")).GetProperty("RequestId").GetGuid();
        var pending = await Step();
        var attempts = provider.Attempts;
        await Pair("Cancel", cancel);
        pending.Signal.TrySetResult();
        await Pair("Start");
        pending = await Step();
        active = false;
        pending.Signal.SetResult();
        check("Cancellation and logout prevent approval", await WaitForResult() == "Revoked" &&
            store.Read(owner).HistoryLink == Guid.Empty && attempts == provider.Attempts);
        active = true;
        await Pair("Start");
        pending = await Step();
        now = now.AddMinutes(10);
        pending.Signal.SetResult();
        check("Expired code never submitted", await WaitForResult() == "Expired" && attempts == provider.Attempts);
        provider.Answers.Enqueue("access_denied");
        await Pair("Start");
        (await Step()).Signal.SetResult();
        check("Denial returned to UI without storing link", await WaitForResult() == "Denied" &&
            store.Read(owner).HistoryLink == Guid.Empty);
    }
}
