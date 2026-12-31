using System.Text.Json;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    private sealed class ManualJob
    {
        internal readonly CancellationTokenSource Stop;
        internal readonly TaskCompletionSource<string?> Removal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Work = Task.CompletedTask;
        internal ManualJob(CancellationToken shutdown) => Stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        internal void Cancel() => Stop.Cancel();
    }

    // Only accept an explicitly labelled action from the matching history row.
    // Other feedback actions (including "Not interested") share this endpoint.
    private static string? RemovalToken(JsonElement row, string video)
    {
        if ((Text(Field(row, "onSelectCommand", "watchEndpoint"), "videoId") ?? Text(row, "videoId")) != video
            || Text(row, "videoId") is { } own && own != video
            || Text(Field(row, "navigationEndpoint", "watchEndpoint"), "videoId") is { } target && target != video)
            return null;
        foreach (var container in new[] { row, Field(row, "onLongPressCommand", "showMenuCommand") })
        {
            var items = Field(container, "menu", "menuRenderer", "items");
            if (items.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
            {
                var action = Field(item, "menuServiceItemRenderer");
                var text = Field(action, "text");
                var label = Text(text, "simpleText");
                if (Field(text, "runs") is { ValueKind: JsonValueKind.Array } runs)
                    label = string.Concat(runs.EnumerateArray().Select(r => Text(r, "text")));
                if (label?.Trim().ToLowerInvariant() is not ("remove from watch history" or "remove from history")) continue;
                var endpoint = Field(action, "serviceEndpoint");
                if (Text(Field(endpoint, "commandMetadata", "webCommandMetadata"), "apiUrl") is { } api
                    && api != "/youtubei/v1/feedback") continue;
                if (Text(Field(endpoint, "feedbackEndpoint"), "feedbackToken") is { Length: > 0 and <= 8192 } token)
                    return token;
            }
        }
        return null;
    }

    // Short-lived, account-bound menu actions only. Never persist or log these.
    private bool ObserveRemoval(Feed f, string video, JsonElement row)
    {
        var token = RemovalToken(row, video);
        lock (f)
        {
            if (token != null)
            {
                if (f.RemovalActions.Count >= 2000) f.RemovalActions.Remove(f.RemovalActions.Keys.First());
                f.RemovalActions[video] = (token, _now().AddMinutes(30));
            }
            if (f.ManualJobs.TryGetValue(video, out var job)) job.Removal.TrySetResult(token);
        }
        return token != null;
    }

    internal Task ManualMark(Remote.Tree tree, Remote.Node node, bool played, DateTimeOffset stamp)
    {
        var profile = tree.Identity;
        var owner = profile.OwnerUserId;
        try
        {
            if (!CanTrack || profile.HistoryLink == Guid.Empty || node.Video?.RunTimeTicks is not > 0
                || !node.Video.ProviderIds.TryGetValue("YouTube", out var video) || !VideoId(video)
                || !ReferenceEquals(tree.Items.GetValueOrDefault(node.Id), node)
                || !ReferenceEquals(TreeFor(owner), tree) || !Valid(profile)) return Task.CompletedTask;
            Track(profile);
            if (!_feeds.TryGetValue(owner, out var f) || f.Profile.Revision != profile.Revision)
                return Task.CompletedTask;
            bool Latest() => Current(f) && _store.ReadWatch(profile).Progress?.GetValueOrDefault(node.Id)
                is { Manual: true } mark && mark.Channel == node.ChannelId && mark.Updated == stamp
                && (mark.Count > 0) == played;
            lock (f)
            {
                if (!Latest()) return Task.CompletedTask;
                var prior = f.ManualJobs.GetValueOrDefault(video);
                prior?.Cancel();
                var job = f.ManualJobs[video] = new ManualJob(_shutdown.Token);
                if (played) f.RemovalActions.Remove(video);
                return job.Work = Task.Run(async () =>
                {
                    var trace = new ReportTrace();
                    var ct = job.Stop.Token;
                    void Check()
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!Latest() || Active(owner, video)) throw trace.Reject("Changed");
                    }
                    void Status(string value)
                    {
                        if (_accounts.TryGetValue(owner, out var account) && account.Link == profile.HistoryLink
                            && account.Status != "AuthFailed") account.Status = value;
                    }
                    try
                    {
                        if (prior != null) await prior.Work.ConfigureAwait(false);
                        job.Stop.CancelAfter(TimeSpan.FromMinutes(15));
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        Check();
                        await AccessAsync(profile, ct).ConfigureAwait(false);
                        Check();
                        Status("MarkPending");
                        if (played)
                        {
                            job.Stop.CancelAfter(TimeSpan.FromSeconds(20));
                            await MarkEnd(f, video, node.Video.RunTimeTicks.Value, trace, Check, ct).ConfigureAwait(false);
                            Status("MarkAccepted");
                            // A 2xx alone is not proof of watched status.
                            try
                            {
                                await Task.Delay(1200, ct).ConfigureAwait(false);
                                Check();
                                var recent = await BrowseHistory(profile, Latest, ct, new ReportTrace()).ConfigureAwait(false);
                                var length = TimeSpan.FromTicks(node.Video.RunTimeTicks.Value).TotalSeconds;
                                var row = Rows(Field(recent, "contents")).FirstOrDefault(r => r.Video == video);
                                if (row.Video != null && Row(row.Data, video, length)?.Resolve(length) is { } read
                                    && read.Seconds >= .95 * length && Latest())
                                {
                                    Status("MarkConfirmed");
                                    ObserveRemoval(f, video, row.Data);
                                    try { ReportLog(trace.Result(null, outcome: "MarkConfirmed")); } catch (Exception) { }
                                    return;
                                }
                            }
                            catch (Exception) { /* Keep the acknowledgement if read-back is unavailable. */ }
                        }
                        else
                        {
                            await RemoveFromHistory(f, video, job, trace, Check, ct).ConfigureAwait(false);
                            _store.EndManualChange(profile, node.Id, stamp, failed: false);
                            Status("MarkRemoved");
                        }
                        try { ReportLog(trace.Result(null, outcome: played ? "MarkAccepted" : "RemovalProcessed")); }
                        catch (Exception) { }
                    }
                    catch (Exception error)
                    {
                        if (_shutdown.IsCancellationRequested || !Current(f)) return;
                        if (Latest())
                        {
                            Status("MarkFailed");
                            _store.EndManualChange(profile, node.Id, stamp, failed: true);
                        }
                        try { ReportLog(trace.Result(error)); } catch (Exception) { }
                    }
                    finally
                    {
                        lock (f)
                            if (f.ManualJobs.GetValueOrDefault(video) == job) f.ManualJobs.Remove(video);
                        job.Stop.Dispose();
                    }
                });
            }
        }
        catch (Exception) { return Task.CompletedTask; }
    }

    // A manual completion updates only the endpoint. No invented watched interval.
    private async Task MarkEnd(Feed f, string video, long duration, ReportTrace trace, Action check, CancellationToken ct)
    {
        var session = new Playback(f.Profile, video, duration, null, null, _now());
        var player = await Player(f.Profile, video, session.Cpn, ct, trace).ConfigureAwait(false);
        var playback = Tracking(player, "playback", "videostatsPlaybackUrl", trace, ReportStep.PlaybackUrl);
        var watch = Tracking(player, "watchtime", "videostatsWatchtimeUrl", trace, ReportStep.WatchtimeUrl);
        var end = Seconds(duration);
        var timing = Tv ? "&ver=2&el=detailpage&rt=0" : "";
        check();
        await Beacon(session, playback, "&cmt=" + end + "&len=" + end + timing, trace, ReportStep.MarkPlayed, ct)
            .ConfigureAwait(false);
        check();
        await Beacon(session, watch, $"&st={end}&et={end}&cmt={end}&len={end}{timing}&state=paused&final=1",
            trace, ReportStep.MarkPlayed, ct).ConfigureAwait(false);
    }

    private async Task RemoveFromHistory(Feed f, string video, ManualJob job, ReportTrace trace, Action check, CancellationToken ct)
    {
        var history = await BrowseHistory(f.Profile, () => Current(f), ct, trace).ConfigureAwait(false);
        var contents = Field(history, "contents");
        if (contents.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw trace.Reject("NoContents");
        var row = Rows(contents).FirstOrDefault(r => r.Video == video);
        string? token = null;
        if (row.Video != null) token = RemovalToken(row.Data, video);
        else
        {
            lock (f)
                if (f.RemovalActions.TryGetValue(video, out var cached) && cached.Until > _now()) token = cached.Token;
            if (token == null && NextPage(contents) != null)
            {
                check();
                // Reuse the account's bounded feed walk for older history.
                _ = FullSync(f.Profile.OwnerUserId);
                token = await job.Removal.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        trace.Begin(ReportStep.RemoveHistory);
        if (token == null) throw trace.Reject("MissingRemoval");
        check();
        var body = new { context = Tv ? TvBrowseContext() : ClientContext(_playerVersion), feedbackTokens = new[] { token } };
        var result = await Query(f.Profile, "feedback", body, Tv ? TvBrowseVersion : _playerVersion,
            ct, trace, ReportStep.RemoveHistory).ConfigureAwait(false);
        if (Field(result, "feedbackResponses") is not { ValueKind: JsonValueKind.Array } replies
            || replies.GetArrayLength() != 1 || Field(replies[0], "isProcessed").ValueKind != JsonValueKind.True)
            throw trace.Reject("RemovalUnconfirmed");
        lock (f)
        {
            f.RemovalActions.Remove(video);
            if (f.Import != null || f.Running != null) f.Protected.Add(video);
        }
    }
}
