using System.Reflection;
using Emby.YouTubePlugin;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Users;
using MediaBrowser.Model.Tasks;
using System.Diagnostics;

if (args.Length == 4 && args[0] == "--load-state-check")
{
    YouTubeWatchStateScan.Initialize(args[1]);
    if (YouTubeWatchStateScan.IsIncomplete(args[2]) != bool.Parse(args[3]))
        throw new Exception("persisted state did not survive process restart");
    return;
}

if (args is ["--compare", var baseline, ..])
{
    CompatibilityChecks.Compare(baseline, args.ElementAtOrDefault(2));
    return;
}

if (args.Contains("--sdk"))
{
    foreach (var t in new[] { typeof(MediaBrowser.Model.Tasks.ITaskManager), typeof(MediaBrowser.Model.Tasks.IScheduledTaskWorker), typeof(MediaBrowser.Model.Tasks.TaskCompletionEventArgs), typeof(MediaBrowser.Model.Tasks.IScheduledTask) })
    {
        Console.WriteLine("TYPE " + t.FullName);
        foreach (var m in t.GetMembers()) Console.WriteLine(m);
    }
    return;
}

if (args is ["--details", var web, var output])
{
    var original = File.ReadAllText(Path.Combine(web, "item", "item.js"));
    var patched = DashboardModulePatcher.PatchItemDetails(original);
    if (patched == original || !patched.Contains("function ytFetchDetails(")
        || DashboardModulePatcher.PatchItemDetails(patched) != patched
        || DashboardModulePatcher.PatchItemDetails(original.Replace("getSpecialFeatures", "unsupported"))
            != original.Replace("getSpecialFeatures", "unsupported"))
        throw new Exception("Missing or partial item page patch");
    var token = "?ytplugin=" + Uri.EscapeDataString(Plugin.BuildVersion) + "&ext=.js";
    var app = File.ReadAllText(Path.Combine(web, "app.js"));
    var shell = DashboardModulePatcher.PatchResource("app.js", app);
    foreach (var module in new[] { "item/item.js", "modules/common/playback/playbackmanager.js",
        "modules/youtubeplayer/plugin.js", "modules/youtubeplayer/plugin_webview.js", "videoosd/videoosd.js" })
    {
        if (!shell.Contains(module + token, StringComparison.Ordinal))
            throw new Exception("Missing versioned module URL for " + module);
        var source = File.ReadAllText(Path.Combine(web, module));
        var once = DashboardModulePatcher.PatchResource(module, source);
        if (once == source || DashboardModulePatcher.PatchResource(module, once) != once)
            throw new Exception("Missing or repeated dashboard patch for " + module);
    }
    if (DashboardModulePatcher.PatchResource("app.js", shell) != shell)
        throw new Exception("Repeated shell patch changed module URLs");
    File.WriteAllText(output, patched);
    Console.WriteLine("PASS versioned module URLs, six repeatable patches and unsupported item client");
    return;
}

int passed = 0;
void Check(bool ok, string message = "assertion failed") { if (!ok) throw new Exception(message); }
void Test(string name, Action<Fixture> test)
{
    using var f = new Fixture(); test(f); passed++; Console.WriteLine("PASS " + name);
}
Test("unwatched, mixed, watched, unwatch, unchanged writes", f =>
{
    f.Sync(); Check(!f.Data(1, 10).Played);
    f.Data(1, 11).Played = true; f.Sync(); Check(!f.Data(1, 10).Played);
    f.Data(1, 12).Played = true; f.Sync(); Check(f.Data(1, 10).Played && f.Saves == 1);
    f.Sync(); Check(f.Saves == 1);
    f.Data(1, 11).Played = false; f.Sync(); Check(!f.Data(1, 10).Played);
});
Test("new video and deletion of last unwatched video", f =>
{
    f.WatchAll(); f.Sync(); Check(f.Data(1, 10).Played);
    f.Items.Add(f.Video(13, 10)); f.Sync(); Check(!f.Data(1, 10).Played);
    f.Items.RemoveAll(i => i.InternalId == 13); f.Sync(); Check(f.Data(1, 10).Played);
});
Test("two users and folder-only manual marks", f =>
{
    f.Data(1, 10).Played = true; f.Sync(); Check(!f.Data(1, 10).Played);
    Check(!f.Data(1, 11).Played && !f.Data(1, 12).Played);
    f.WatchAll(); f.Sync(); f.Sync(2); Check(f.Data(1, 10).Played && !f.Data(2, 10).Played);
    f.Data(1, 10).Played = false; f.Sync(); Check(f.Data(1, 10).Played);
});
Test("empty channel and nonplayable placeholders", f =>
{
    f.Items.RemoveAll(i => i is Video);
    f.Items.Add(new Folder { InternalId = 99, ParentId = 10, ExternalId = "msg", Name = "No results found." });
    f.Data(1, 10).Played = true; f.Sync(); Check(!f.Data(1, 10).Played);
});
Test("SDK ancestor query returning the folder itself still repairs empty state", f =>
{
    f.Items.RemoveAll(i => i is Video); f.IncludeRootInDescendants = true;
    f.Data(1, 10).Played = true; f.Sync(); Check(!f.Data(1, 10).Played);
});
Test("access filters on folders and descendants", f =>
{
    f.Hidden.Add((1, 12)); f.Data(1, 11).Played = true; f.Sync(); Check(f.Data(1, 10).Played);
    Check(!f.Data(1, 12).Played);
    f.Hidden.Clear(); f.Sync(); Check(!f.Data(1, 10).Played);
    f.Hidden.Add((1, 10)); f.Sync(); Check(f.Saves == 2);
});
Test("recursive Videos, Shorts, Live", f =>
{
    f.Items.RemoveAll(i => i is Video);
    foreach (var (id, type) in new[] { (20L, "channelvideos"), (30L, "channelshorts"), (40L, "channellive") })
    {
        f.Items.Add(f.Folder(id, 10, type + "_x_UCfixture")); f.Items.Add(f.Video(id + 1, id)); f.Data(1, id + 1).Played = true;
    }
    f.Sync(); Check(f.Data(1, 10).Played);
    f.Data(1, 31).Played = false; f.Sync(); f.Sync(1, 30); Check(!f.Data(1, 10).Played && !f.Data(1, 30).Played);
    f.Sync(1, 20); Check(f.Data(1, 20).Played);
});
Test("shared channel settings round-trip without a server-wide Shorts preference", _ =>
{
    var config = new PluginConfiguration { MaxChannelVideos = 26 };
    var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
    using var saved = new StringWriter();
    serializer.Serialize(saved, config);
    Check(!saved.ToString().Contains("Shorts"));
    using var xml = new StringReader(saved.ToString());
    var restored = (PluginConfiguration)serializer.Deserialize(xml)!;
    Check(restored.MaxChannelVideos == 26);
    var hash = PluginEntryPoint.ComputeConfigHash(config);
    Check(PluginEntryPoint.ComputeConfigHash(restored) == hash);
    restored.MaxChannelVideos++;
    Check(PluginEntryPoint.ComputeConfigHash(restored) != hash);
});
Test("shared Shorts filter hides branches, mixed-list reels and newly empty channels only", f =>
{
    f.Items.Add(f.Folder(20, 10, "channelshorts_x_UCfixture"));
    f.Items.Add(f.Video(21, 20));
    var reel = f.Video(22, 10); reel.ExternalId = "REEL_" + reel.ExternalId; f.Items.Add(reel);
    f.Items.Add(f.Folder(30, 0, "channel_x_UConlyshorts"));
    f.Items.Add(f.Folder(31, 30, "channelshorts_x_UConlyshorts"));
    f.Items.Add(f.Video(32, 31));
    f.Items.Add(new Folder { InternalId = 40, ExternalId = "channelshorts_x_unrelated" });
    f.Items.Add(new Video { InternalId = 41, ParentId = 40, ExternalId = "REEL_fixture41" });
    var items = f.Items.ToArray();
    var byId = items.ToDictionary(i => i.InternalId);
    var hidden = YouTubeChannel.SharedShortsExclusions(items, byId);
    Check(hidden.ToHashSet().SetEquals(new long[] { 20, 21, 22, 30, 31, 32 }));
    Check(YouTubeChannel.FindEmptyChannelFolders(items, byId).Length == 0);
    foreach (var id in new[] { 11L, 12L }) f.Data(1, id).Played = f.Data(2, id).Played = true;
    f.HideShorts.Add(1);
    f.Sync(); f.Sync(2);
    Check(f.Data(1, 10).Played && !f.Data(2, 10).Played && !f.Data(1, 21).Played);
    f.HideShorts.Clear(); f.Sync();
    Check(!f.Data(1, 10).Played);
});
Test("unpopulated branch and error defer", f =>
{
    f.WatchAll(); f.Items.Add(f.Folder(20, 10, "channelshorts_x_unpopulated")); f.Sync(); Check(f.Saves == 0);
    f.Items.RemoveAll(i => i.InternalId == 20);
    f.Items.Add(new Folder { InternalId = 99, ParentId = 10, ExternalId = "msg", Name = "ERROR: unavailable" });
    f.Sync(); Check(f.Saves == 0);
});
Test("scan gate independent of 120-second tracking window", f =>
{
    f.WatchAll(); f.ScanActive = true; Check(!f.Sync() && f.Saves == 0); Check(!f.Sync() && f.Saves == 0);
    f.ScanActive = false; f.Sync(); Check(f.Data(1, 10).Played);
});
Test("concurrent new video invalidates result", f =>
{
    f.WatchAll(); f.BeforeRead = n => { if (n == 2) f.Items.Add(f.Video(13, 10)); };
    Check(!f.Sync() && f.Saves == 0); f.Sync(); Check(!f.Data(1, 10).Played);
});
Test("scan starts during confirmation", f =>
{
    f.WatchAll(); f.BeforeRead = n => { if (n == 2) f.ScanActive = true; }; Check(!f.Sync() && f.Saves == 0);
});
Test("read failure is not all watched", f =>
{
    f.WatchAll(); f.FailRead = true;
    try { f.Sync(); throw new Exception("expected failure"); } catch (IOException) { }
    Check(f.Saves == 0 && !f.Data(1, 10).Played);
});
Test("failed save restores cache and supports retry", f =>
{
    f.WatchAll(); f.FailSave = true;
    try { f.Sync(); throw new Exception("expected failure"); } catch (IOException) { }
    Check(!f.Data(1, 10).Played); f.FailSave = false; f.Sync(); Check(f.Data(1, 10).Played);
});
Test("preserve all other folder data and every video", f =>
{
    var d = f.Data(1, 10); d.IsFavorite = true; d.Rating = 8; d.PlayCount = 7; d.PlaybackPositionTicks = 12345;
    d.HideFromResume = true; d.LastPlayedDate = DateTimeOffset.UtcNow; d.AudioStreamIndex = 2; d.SubtitleStreamIndex = 3;
    var props = typeof(UserItemData).GetProperties().Where(p => p.Name != "Played").ToArray();
    var before = props.Select(p => p.GetValue(d)).ToArray(); f.WatchAll(); f.Sync(); Check(d.Played);
    Check(props.Select(p => p.GetValue(d)).SequenceEqual(before));
    Check(f.Items.OfType<Video>().All(v => f.Data(1, v.InternalId).Played));
});
Test("exclude other providers and non-channel roots", f =>
{
    f.WatchAll(); f.Root.SetProviderId(YouTubeFolderWatchStateSynchronizer.ProviderKey, "other"); f.Sync(); Check(f.Saves == 0);
    foreach (var id in new[] { "playlist_x_PLtest", "trending_x_all", "search_x_test", "categories_x_root" })
        Check(!YouTubeFolderWatchStateSynchronizer.IsManagedFolder(f.Folder(77, 0, id)));
});
Test("Latest YouTube is opt-in and does not invalidate the channel cache", f =>
{
    var config = new PluginConfiguration();
    Check(!config.ShowLatestYouTubeOnHome);
    var hash = PluginEntryPoint.ComputeConfigHash(config);
    config.ShowLatestYouTubeOnHome = true;
    Check(!config.ShowRootFoldersAtTopLevel && PluginEntryPoint.ComputeConfigHash(config) == hash);
});
Test("Continue Watching is independent of Latest YouTube and does not refresh the catalog", f =>
{
    var config = new PluginConfiguration();
    var hash = PluginEntryPoint.ComputeConfigHash(config);
    Check(!config.ShowYouTubeInContinueWatching);
    config.ShowYouTubeInContinueWatching = true;
    Check(!config.ShowLatestYouTubeOnHome && !config.ShowRootFoldersAtTopLevel);
    Check(PluginEntryPoint.ComputeConfigHash(config) == hash);
});
Test("Continue Watching respects the authorized channel, section libraries and media filters", f =>
{
    var (channels, _) = Proxy.Create<IChannelManager>();
    var root = new Channel { InternalId = 100 };
    var other = new Channel { InternalId = 200 };
    var query = new InternalItemsQuery {
        Ancestors = new BaseItem[] { other, root }, IsResumable = true, IsHiddenFromResume = false,
        IncludeItemTypes = new[] { "Movie", "Episode" }, IsNextUpQuery = true
    };
    Channel? Source(bool allowed = true) => PersonalYouTubeItemListGate.ResumeRoot(query, channels, _ => allowed);
    Check(Source() == root && Source(false) == null);
    query.IsNextUpQuery = false;
    Check(Source() == root);
    query.Ancestors = new BaseItem[] { other };
    Check(Source() == null);
    query.Ancestors = new BaseItem[] { root };
    query.SearchTerm = "filtered";
    Check(Source() == null);
    query.SearchTerm = "";
    query.IncludeItemTypes = new[] { "Movie" };
    Check(Source() == null);
    query.IncludeItemTypes = new[] { "Episode" };
    query.IsResumable = null;
    Check(Source() == null);
});
Test("Continue Watching excludes shared live streams, marked Shorts and the Shorts folder", f =>
{
    var folders = new BaseItem[] { f.Folder(10, 100, "channel_x_main"), f.Folder(20, 10, "channelshorts_x_main") }
        .ToDictionary(folder => folder.InternalId);
    var video = f.Video(11, 10);
    Check(PersonalYouTubeItemListGate.RegularUpload(video, folders));
    Check(!PersonalYouTubeItemListGate.RegularUpload(f.Video(12, 20), folders));
    var id = video.ExternalId;
    foreach (var prefix in new[] { "LIVE_", "REEL_" })
    {
        video.ExternalId = prefix + id;
        Check(!PersonalYouTubeItemListGate.RegularUpload(video, folders));
    }
});
Test("Continue Watching merges prior to paging, keeps Next Up and projects only visible videos", f =>
{
    var now = DateTimeOffset.UtcNow;
    BaseItemDto Native(string id, int? minutes) => new() { Id = id, UserData = new() {
        LastPlayedDate = minutes.HasValue ? now.AddMinutes(minutes.Value) : null } };
    var native = new[] { Native("film", -2), Native("episode", -4), Native("next", null) };
    var projected = 0;
    PersonalYouTubeItemListGate.ResumeCard Card(string id, string video, int minutes) =>
        new(video, null, now.AddMinutes(minutes), () => { projected++; return new() { Id = id }; });
    var videos = new[] { Card("shared", "a", -3), Card("duplicate", "a", -6),
        Card("personal", "b", -1), Card("older", "c", -5) };
    string Page(int start, int limit) => string.Join(",", PersonalYouTubeItemListGate.ResumeItems(
        native, videos, start, limit).Select(i => i.Id));
    Check(Page(0, 6) == "personal,film,shared,episode,older,next");
    projected = 0;
    Check(Page(1, 3) == "film,shared,episode" && projected == 1);
    Check(Page(6, 2) == "" && Page(0, 0) == "" && projected == 1);
    native = new[] { Native("next", null), Native("film", -2) };
    Check(Page(0, 5) == "personal,next,film,shared,older");
    Check(PersonalYouTubeItemListGate.ResumeItems(native, Array.Empty<PersonalYouTubeItemListGate.ResumeCard>(),
        0, 5).SequenceEqual(native));
});
Test("Continue Watching requires two minutes or five percent, whichever comes first", f =>
{
    long Ticks(int seconds) => seconds * TimeSpan.TicksPerSecond;
    foreach (var seconds in new[] { 5, 15, 22, 119 })
        Check(!PersonalYouTubeItemListGate.ResumePosition(Ticks(seconds), Ticks(4200)));
    Check(PersonalYouTubeItemListGate.ResumePosition(Ticks(120), Ticks(4200)));
    Check(!PersonalYouTubeItemListGate.ResumePosition(Ticks(30) - 1, Ticks(600)));
    Check(PersonalYouTubeItemListGate.ResumePosition(Ticks(30), Ticks(600)));
    Check(PersonalYouTubeItemListGate.ResumePosition(Ticks(3), Ticks(60)));
    Check(!PersonalYouTubeItemListGate.ResumePosition(Ticks(570), Ticks(600)));
});
Test("Continue Watching shows the latest qualifying video per uploader across sources before paging", f =>
{
    var now = DateTimeOffset.UtcNow;
    var folders = new BaseItem[] { f.Folder(10, 100, "channel_x_main"),
        f.Folder(20, 10, "channelvideos_x_main"), f.Folder(30, 100, "playlist_x_mixed") }
        .ToDictionary(folder => folder.InternalId);
    string? ChannelOf(long parent) => PersonalYouTubeItemListGate.SharedResumeChannel(f.Video(11, parent), folders);
    Check(ChannelOf(10) == "main" && ChannelOf(20) == "main" && ChannelOf(30) == null);
    PersonalYouTubeItemListGate.ResumeCard Card(string video, string? channel, int minutes) =>
        new(video, channel, now.AddMinutes(minutes), () => new BaseItemDto { Id = video });
    var videos = new[] { Card("older", ChannelOf(10), -4), Card("other", "second", -3),
        Card("latest", "main", -1), Card("middle", ChannelOf(20), -2),
        Card("other", ChannelOf(30), 0), Card("another", "second", -5) };
    string Page(int start, int limit) => string.Join(",", PersonalYouTubeItemListGate.ResumeItems(
        Array.Empty<BaseItemDto>(), videos, start, limit).Select(i => i.Id));
    Check(Page(0, 10) == "other,latest" && Page(1, 1) == "latest" && Page(2, 1) == "");
    videos = videos.Where(v => v.Video != "latest").ToArray();
    Check(Page(0, 10) == "other,middle");
});
Test("Continue Watching uses only this owner's current visible personal uploads and unfinished positions", f =>
{
    var owner = Guid.NewGuid();
    var profile = new PersonalYouTubeStore.Prepared(owner, Guid.NewGuid(), Guid.NewGuid(), 1, 1,
        new[] { "c" }, null) { HistoryLink = Guid.NewGuid() };
    long Seconds(int n) => TimeSpan.FromSeconds(n).Ticks;
    PersonalYouTubeRemote.Node Video(string key, string prefix = "") => new(key, "folder", key, null,
        new ChannelItemInfo { Id = prefix + key, RunTimeTicks = Seconds(600),
            ProviderIds = new ProviderIdDictionary { ["YouTube"] = key } }, "c");
    var uploads = new[] { Video("ok"), Video("short", "REEL_"), Video("live", "LIVE_"),
        Video("done"), Video("wrong"), Video("early"), Video("end") };
    var listing = new PersonalYouTubeRemote.Listing(new("folder", null, "channel", null, null, "c"),
        uploads, null, default);
    var tree = new PersonalYouTubeRemote.Tree(profile, new() { ["c"] = listing }, 20);
    var positions = uploads.Select(n => n.Id).Append("removed").ToDictionary(id => id, id =>
        new PersonalYouTubeStore.VideoProgress(id == "wrong" ? "other" : "c",
            Seconds(id switch { "done" => 0, "early" => 2, "end" => 575, _ => 100 }),
            0, DateTimeOffset.UtcNow, false));
    var watch = new PersonalYouTubeStore.WatchData(null, positions);
    Check(!PersonalYouTubeItemListGate.PersonalResume(Guid.NewGuid(), tree, watch).Any());
    Check(PersonalYouTubeItemListGate.PersonalResume(owner, tree, watch).Single().Node.Id == "ok");
    Check(!PersonalYouTubeItemListGate.ResumePosition(Seconds(8), null));
    Check(!PersonalYouTubeItemListGate.ResumePosition(Seconds(55), Seconds(60)));
});
Test("Embedded adapter loads once across concurrent hook installations", f =>
{
    var adapters = Enumerable.Range(0, 8).AsParallel()
        .Select(_ => EmbeddedDependencyLoader.LoadEventAdapter()).ToArray();
    Check(adapters.All(a => ReferenceEquals(a, adapters[0])));
    var adapter = adapters[0].GetType("Emby.YouTubePlugin.RuntimeAdapters.EventAdapter", true)!;
    Check(adapter.GetMethod("Transpile") != null);
    foreach (var field in new[] { "Redirect", "GlobalRedirect", "SessionRedirect", "LiveRedirect" })
        Check(adapter.GetField(field) != null, "Missing hook " + field);
});
Test("new roots and every branch carry a watch-state ownership marker", f =>
{
    foreach (var type in new[] { "channel", "channelvideos", "channelshorts", "channellive" })
    {
        var id = type + "_x_UCfixture";
        var info = YouTubeChannel.Folder("fixture", id, null);
        Check(info.Id == id && info.ProviderIds[YouTubeFolderWatchStateSynchronizer.ProviderKey]
            == YouTubeFolderWatchStateSynchronizer.ProviderValue);
        var folder = new Folder { ExternalId = info.Id, ProviderIds = info.ProviderIds };
        Check(YouTubeFolderWatchStateSynchronizer.IsManagedFolder(folder));
    }
});
Test("WebView maps the local player resource, including query strings", _ =>
{
    Check(DashboardModulePatcher.IsEmbedResource("/modules/youtubeplayer/youtube-embed.html?videoId=shared00001"));
    Check(!DashboardModulePatcher.IsEmbedResource("/modules/youtubeplayer/other.html"));
    Check(!DashboardModulePatcher.IsEmbedResource("/modules/youtubeplayer/youtube-embed.html.js"));
});
Test("Home exclusions preserve ordering, case and unrelated folders", f =>
{
    var folders = new[] { "One", "Two" };
    var same = HomeSectionLayout.AppendFolderId(folders, "ONE");
    Check(folders.SequenceEqual(same));
    Check(HomeSectionLayout.AppendFolderId(same, "Three").SequenceEqual(new[] { "One", "Two", "Three" }));
    Check(folders.Length == 2);
});
Test("Home row ownership depends only on plugin IDs", f =>
{
    var (channels, _) = Proxy.Create<IChannelManager>();
    var provider = new Channel { InternalId = 100 };
    var combined = new ContentSection { Name = "My custom title", Id = HomeSectionLayout.CombinedId, SectionType = "latestmedia" };
    var manual = new ContentSection { Name = "Latest YouTube", Id = "manual", SectionType = "latestmedia" };
    var automatic = new ContentSection { Id = "latestmedia_" + provider.GetClientId(), SectionType = "latestmedia" };
    var rows = new List<Tuple<ContentSection, BaseItem>>
        { new(manual, provider), new(automatic, provider), new(combined, provider) };
    Check(!HomeSectionLayout.IsManaged(manual) && HomeSectionLayout.IsManaged(combined));
    HomeSectionLayout.UseAutomaticRow(rows, channels);
    Check(rows.Count == 2 && rows[0].Item1 == manual && rows[1].Item1 == combined);
    Check(manual.Id == "manual" && combined.Name == "My custom title");
});
Test("Latest YouTube reuses only its automatic row and preserves My Media", f =>
{
    var (channels, _) = Proxy.Create<IChannelManager>();
    var provider = new Channel { InternalId = 100, Name = "renamed" };
    var other = new Channel { InternalId = 200, Name = "YouTube" };
    ContentSection Automatic(Channel root) => new()
        { Id = "latestmedia_" + root.GetClientId(), SectionType = "latestmedia" };
    var automatic = Automatic(provider);
    var otherRow = Automatic(other);
    var rows = new List<Tuple<ContentSection, BaseItem>> {
        new(new ContentSection { Id = "MyMedia", SectionType = "userviews" }, provider),
        new(automatic, provider), new(Automatic(provider), provider), new(otherRow, other)
    };
    HomeSectionLayout.UseAutomaticRow(rows, channels);
    HomeSectionLayout.UseAutomaticRow(rows, channels);
    Check(rows.Count == 3 && rows[0].Item1.Id == "MyMedia" && rows[2].Item1 == otherRow);
    Check(automatic.Id == HomeSectionLayout.CombinedId && automatic.Name == "Latest YouTube");
    Check(otherRow.Id == "latestmedia_" + other.GetClientId());
});
Test("Latest YouTube includes direct and nested saved uploads before paging", f =>
{
    f.Root.ParentId = 100;
    f.Items.AddRange(new BaseItem[] {
        f.Folder(20, 100, "channel_x_second"), f.Folder(21, 20, "channelvideos_x_second"),
        f.Folder(22, 20, "channelshorts_x_second"), f.Folder(23, 20, "channellive_x_second"),
        f.Folder(30, 100, "trending_x_all"), f.Folder(31, 100, "playlist_x_PLtest"),
        f.Folder(32, 100, "search_x_test"), f.Folder(33, 32, "channelvideos_x_orphan"),
        f.Folder(40, 200, "channel_x_foreign"), f.Folder(50, 100, "channel_x_denied"),
        f.Folder(51, 50, "channelvideos_x_denied")
    });
    var parents = YouTubeChannel.LatestVideoParents(f.Items.ToArray(),
        f.Items.ToDictionary(item => item.InternalId), new HashSet<long> { 22, 50 });
    var query = new InternalItemsQuery {
        IsFolder = false, AncestorIds = new long[] { 100 }, GroupBySeriesPresentationUniqueKey = true,
        Limit = 12, StartIndex = 3, ExcludeItemIds = new long[] { 11 }
    };
    YouTubeChannel.RestrictLatestVideos(query, parents);
    Check(query.ParentIds.Order().SequenceEqual(new long[] { 10, 20, 21, 23 }));
    Check(!query.GroupBySeriesPresentationUniqueKey && query.Limit == 12 && query.StartIndex == 3
        && query.ExcludeItemIds.SequenceEqual(new long[] { 11 }));
    query.ParentIds = new long[] { 21, 22 };
    YouTubeChannel.RestrictLatestVideos(query, parents);
    Check(query.ParentIds.SequenceEqual(new long[] { 21 }));
    query.AncestorIds = new long[] { 300 };
    YouTubeChannel.RestrictLatestVideos(query, parents);
    Check(query.ParentIds.SequenceEqual(new long[] { -1 }));
    var folders = new InternalItemsQuery { IsFolder = true, AncestorIds = new long[] { 100 } };
    YouTubeChannel.RestrictLatestVideos(folders, parents);
    Check(folders.ParentIds.Length == 0);
});
Test("Latest YouTube merges by publication date, deduplicates and projects only the requested page", f =>
{
    var date = DateTimeOffset.Parse("2026-10-10T12:00:00Z");
    var shared = f.Items.OfType<Video>().OrderBy(v => v.InternalId).ToArray();
    shared[0].PremiereDate = date;
    shared[1].DateCreated = date.AddDays(-2);
    var cards = shared.Select(v => new BaseItemDto { Id = v.InternalId.ToString() }).ToArray();
    PersonalYouTubeRemote.Node Upload(string id, int day, string channel) => new(id, channel, id, null,
        new ChannelItemInfo { PremiereDate = date.AddDays(day), ProviderIds = new ProviderIdDictionary { ["YouTube"] = id } }, channel);
    var personal = new[] { Upload("second", -1, "a"), Upload("fixture11", 0, "a"),
        Upload("first", 1, "b"), Upload("first", 1, "b") };
    var count = 0;
    BaseItemDto[] Page(int start, int limit) => PersonalYouTubeItemListGate.LatestItems(
        cards, f.Items.ToDictionary(i => i.InternalId), personal, start, limit,
        n => { count++; return new BaseItemDto { Id = n.Id }; });
    Check(Page(0, 10).Select(i => i.Id).SequenceEqual(new[] { "first", "11", "second", "12" }));
    count = 0;
    var middle = Page(1, 2);
    Check(ReferenceEquals(middle[0], cards[0]) && middle[1].Id == "second" && count == 1);
    Check(Page(4, 10).Length == 0 && Page(0, 0).Length == 0);
});
Test("cancellation before save", f =>
{
    f.WatchAll(); using var stop = new CancellationTokenSource(); stop.Cancel();
    try { f.Synchronizer.TrySynchronize(1, 10, stop.Token); throw new Exception("expected cancellation"); }
    catch (OperationCanceledException) { } Check(f.Saves == 0);
});
Test("failed provider fetch requires successful retry", f =>
{
    f.Root.ExternalId = "channel_x_failure-test"; f.WatchAll();
    YouTubeWatchStateScan.RunAsync(f.Root.ExternalId, () => { YouTubeWatchStateScan.MarkIncomplete();
        return Task.FromResult(new ChannelItemResult { Items = new List<ChannelItemInfo>() }); }).GetAwaiter().GetResult();
    f.Sync(); Check(f.Saves == 0);
    YouTubeWatchStateScan.RunAsync(f.Root.ExternalId, () => Task.FromResult(new ChannelItemResult { Items = new List<ChannelItemInfo>() }))
        .GetAwaiter().GetResult(); f.Sync(); Check(f.Data(1, 10).Played);
});
Test("unknown video placeholders do not count", f =>
{
    f.WatchAll(); var unknown = f.Video(13, 10); unknown.ExternalId = "unknown-placeholder"; f.Items.Add(unknown);
    f.Sync(); Check(f.Data(1, 10).Played);
});
Test("manual descendant marks drive derived folder state", f =>
{
    f.WatchAll(); f.Sync(); Check(f.Data(1, 10).Played);
    f.Data(1, 11).Played = false; f.Data(1, 12).Played = false; f.Sync(); Check(!f.Data(1, 10).Played);
});
using (var f = new Fixture())
{
    f.WatchAll(); f.SaveFailuresRemaining = 1; f.Synchronizer.Start();
    await f.WaitFor(() => f.Data(1, 10).Played && f.Saves > 0);
    passed++; Console.WriteLine("PASS background retry after transient database failure");
    var (task, tp) = Proxy.Create<IScheduledTask>(); tp.Handler = (m, _) => m.Name == "get_Key" ? "RefreshInternetChannels" : throw new Exception(m.Name);
    var (worker, wp) = Proxy.Create<IScheduledTaskWorker>(); wp.Handler = (m, _) => m.Name == "get_ScheduledTask" ? task : throw new Exception(m.Name);
    Check(YouTubeFolderWatchStateSynchronizer.IsChannelScan(worker));
    // Ensure any self-save event has drained before changing state without an event.
    await Task.Delay(50); f.Data(1, 10).Played = false;
    f.TaskProxy.Raise("TaskCompleted", new TaskCompletionEventArgs { Task = worker, Result = new TaskResult { Status = TaskCompletionStatus.Failed } });
    await Task.Delay(50); Check(!f.Data(1, 10).Played);
    f.TaskProxy.Raise("TaskCompleted", new TaskCompletionEventArgs { Task = worker, Result = new TaskResult { Status = TaskCompletionStatus.Completed } });
    await f.WaitFor(() => f.Data(1, 10).Played);
    passed++; Console.WriteLine("PASS successful scheduled scan completion, failed completion ignored");
}
using (var f = new Fixture())
{
    f.Synchronizer.Start(); f.WatchAll(); f.RaiseVideo(12); await f.WaitFor(() => f.Data(1, 10).Played);
    var saved = f.Saves; await Task.Delay(50); Check(f.Saves == saved, "self-save loop");
    f.Data(1, 10).Played = false; f.RaiseVideo(10); await f.WaitFor(() => f.Data(1, 10).Played);
    f.Items.Add(f.Video(13, 10));
    f.LibraryProxy.Raise("ItemAdded", new ItemChangeEventArgs(f.Library) { Item = f.Items.Last(), Parent = f.Root });
    await f.WaitFor(() => !f.Data(1, 10).Played);
    f.Items.Add(f.Folder(50, 0, "channel_x_second"));
    var copy = f.Video(51, 50); var original = f.Items.Single(i => i.InternalId == 13);
    copy.ExternalId = original.ExternalId; copy.Path = original.Path; copy.SetProviderId("YouTube", original.GetProviderId("YouTube"));
    f.Items.Add(copy); f.Data(1, 51).Played = true; f.Data(1, 13).Played = true; f.RaiseVideo(13);
    await f.WaitFor(() => f.Data(1, 10).Played && f.Data(1, 50).Played);
    f.Data(1, 12).Played = false; f.RaiseVideo(12); await f.WaitFor(() => !f.Data(1, 10).Played);
    var moved = f.Items.Single(i => i.InternalId == 12); moved.ParentId = 50;
    f.LibraryProxy.Raise("ItemUpdated", new ItemChangeEventArgs(f.Library) { Item = moved, Parent = f.Items.Single(i => i.InternalId == 50) });
    await f.WaitFor(() => f.Data(1, 10).Played && !f.Data(1, 50).Played);
    f.Synchronizer.Dispose();
    Check(f.DataProxy.SubscriberCount == 0 && f.LibraryProxy.SubscriberCount == 0 && f.UserProxy.SubscriberCount == 0 && f.TaskProxy.SubscriberCount == 0);
    passed++; Console.WriteLine("PASS worker, events, shared parents, moved video, self-save convergence, unsubscribe");
}
var stateDirectory = Path.Combine(AppContext.BaseDirectory, "load-state-fixture");
Directory.CreateDirectory(stateDirectory);
File.WriteAllText(Path.Combine(stateDirectory, "youtube-folder-watch-load-state.json"), "{}");
YouTubeWatchStateScan.Initialize(stateDirectory);
const string persistedFolder = "channel_x_persisted-failure";
async Task CheckRestart(bool expectedIncomplete)
{
    using var child = Process.Start(new ProcessStartInfo("dotnet")
    {
        ArgumentList = { typeof(Proxy).Assembly.Location, "--load-state-check", stateDirectory, persistedFolder, expectedIncomplete.ToString() },
        UseShellExecute = false, CreateNoWindow = true
    }) ?? throw new Exception("could not start restart check");
    await child.WaitForExitAsync();
    Check(child.ExitCode == 0, "persisted state failed in a fresh process");
}
await YouTubeWatchStateScan.RunAsync(persistedFolder, () =>
{
    YouTubeWatchStateScan.MarkIncomplete(); return Task.FromResult(new ChannelItemResult { Items = new List<ChannelItemInfo>() });
});
await CheckRestart(true);
await YouTubeWatchStateScan.RunAsync(persistedFolder, () => Task.FromResult(new ChannelItemResult { Items = new List<ChannelItemInfo>() }));
await CheckRestart(false);
passed++; Console.WriteLine("PASS incomplete scan and successful recovery survive a fresh process");
foreach (var (name, queried, found, unavailable, expectedIncomplete) in new[]
{
    ("confirmed missing", new[] { "candidate" }, Array.Empty<string>(), Array.Empty<string>(), false),
    ("confirmed unplayable", new[] { "candidate" }, new[] { "candidate" }, new[] { "candidate" }, false),
    ("failed detail lookup", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), true),
    ("unknown playable classification", new[] { "candidate" }, new[] { "candidate" }, Array.Empty<string>(), true)
})
{
    var folderId = "channel_x_enrichment_" + name;
    await YouTubeWatchStateScan.RunAsync(folderId, () =>
    {
        var unresolved = new HashSet<string> { "candidate" };
        YouTubeChannel.ExcludeConfirmedUnavailableCandidates(unresolved, queried.ToHashSet(), found.ToHashSet(), unavailable.ToHashSet());
        if (unresolved.Count > 0) YouTubeWatchStateScan.MarkIncomplete();
        return Task.FromResult(new ChannelItemResult { Items = new List<ChannelItemInfo>() });
    });
    Check(YouTubeWatchStateScan.IsIncomplete(folderId) == expectedIncomplete, name);
}
passed++; Console.WriteLine("PASS excluded unavailable videos complete the load; failed lookups and unknown playable videos still defer");
using (var f = new Fixture())
{
    var branch = f.Folder(20, 10, "channelvideos_x_UCfixture");
    var unmarked = new Folder { InternalId = 30, ExternalId = f.Root.ExternalId };
    var unrelated = f.Folder(40, 0, f.Root.ExternalId);
    unrelated.SetProviderId(YouTubeFolderWatchStateSynchronizer.ProviderKey, "other-provider");
    f.Items.AddRange(new BaseItem[] { branch, f.Video(21, 20), unmarked, f.Video(31, 30), unrelated, f.Video(41, 40) });
    f.WatchAll();
    f.ScanActive = true;
    f.Synchronizer.Start();
    await Task.Delay(30);
    Check(f.Saves == 0);
    f.ScanActive = false;
    await f.WaitFor(() => f.Data(1, 10).Played && f.Data(1, 20).Played);
    Check(!f.Data(2, 10).Played && !f.Data(2, 20).Played);
    Check(!f.Data(1, 30).Played && !f.Data(1, 40).Played);
    Check(string.IsNullOrEmpty(unmarked.GetProviderId(YouTubeFolderWatchStateSynchronizer.ProviderKey)));
    Check(unrelated.GetProviderId(YouTubeFolderWatchStateSynchronizer.ProviderKey) == "other-provider");
    f.Data(1, 21).Played = false;
    f.RaiseVideo(21);
    await f.WaitFor(() => !f.Data(1, 10).Played && !f.Data(1, 20).Played);
    Check(f.MetadataWrites == 0 && f.UnscopedFolderScans == 0);
    passed++;
    Console.WriteLine("PASS scoped discovery, scan gate and video events only update marked folders");
}
passed += PlaybackChecks.Run();
Console.WriteLine($"{passed} checks passed. Actual Emby REST/client filtering requires integration validation.");

public class Proxy : DispatchProxy
{
    public IChannel? GetChannelProvider(Channel channel) => channel.InternalId == 100 ? new YouTubeChannel() : null;
    public Func<MethodInfo, object?[], object?> Handler = (_, _) => throw new NotImplementedException();
    private readonly Dictionary<string, Delegate?> _events = new();
    public int SubscriberCount => _events.Values.Sum(d => d?.GetInvocationList().Length ?? 0);
    public void Raise(string name, object args)
    {
        if (_events.TryGetValue(name, out var handlers))
            foreach (var d in handlers?.GetInvocationList() ?? Array.Empty<Delegate>()) d.DynamicInvoke(this, args);
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var m = method!; var a = args ?? Array.Empty<object?>();
        if (m.Name.StartsWith("add_") || m.Name.StartsWith("remove_"))
        {
            var key = m.Name[(m.Name.IndexOf('_') + 1)..]; _events.TryGetValue(key, out var current);
            _events[key] = m.Name.StartsWith("add_") ? Delegate.Combine(current, (Delegate)a[0]!) : Delegate.Remove(current, (Delegate)a[0]!);
            return null;
        }
        return Handler(m, a);
    }
    public static (T, Proxy) Create<T>() where T : class
    {
        var instance = Create<T, Proxy>(); return (instance, (Proxy)(object)instance);
    }
}

sealed class Fixture : IDisposable
{
    public readonly List<BaseItem> Items = new();
    public readonly User[] Users = new[]
    {
        new User { InternalId = 1, Name = "one", Policy = new UserPolicy(), Configuration = new UserConfiguration() },
        new User { InternalId = 2, Name = "two", Policy = new UserPolicy(), Configuration = new UserConfiguration() }
    };
    public readonly HashSet<(long User, long Item)> Hidden = new();
    public readonly HashSet<long> HideShorts = new();
    private readonly Dictionary<(long User, long Item), UserItemData> _data = new();
    public readonly ILibraryManager Library;
    public readonly Proxy LibraryProxy, DataProxy, UserProxy, TaskProxy;
    public readonly YouTubeFolderWatchStateSynchronizer Synchronizer;
    public readonly Folder Root;
    public int Saves, MetadataWrites, UnscopedFolderScans;
    public bool ScanActive, FailRead, FailSave;
    public bool IncludeRootInDescendants;
    public int SaveFailuresRemaining;
    private int _reads;
    public Action<int>? BeforeRead;
    public Fixture()
    {
        (Library, LibraryProxy) = Proxy.Create<ILibraryManager>();
        var (data, dp) = Proxy.Create<IUserDataManager>(); DataProxy = dp;
        var (users, up) = Proxy.Create<IUserManager>(); UserProxy = up;
        var (tasks, taskProxy) = Proxy.Create<ITaskManager>(); TaskProxy = taskProxy;
        LibraryProxy.Handler = (m, args) => m.Name switch
        {
            "GetItemList" => Query((InternalItemsQuery)args[0]!),
            "GetItemById" => Items.FirstOrDefault(i => i.InternalId == (long)args[0]!),
            "get_IsScanRunning" => ScanActive,
            "UpdateItem" => ++MetadataWrites,
            _ => throw new NotImplementedException(m.Name)
        };
        UserProxy.Handler = (m, args) => m.Name switch
        {
            "GetUserById" => Users.FirstOrDefault(u => u.InternalId == (long)args[0]!),
            "GetUserList" => Users,
            "GetUserPolicy" => ((User)args[0]!).Policy,
            _ => throw new NotImplementedException(m.Name)
        };
        DataProxy.Handler = (m, args) =>
        {
            if (m.Name == "GetUserData") return Data(((User)args[0]!).InternalId, ((BaseItem)args[1]!).InternalId);
            if (m.Name != "SaveUserData") throw new NotImplementedException(m.Name);
            if (FailSave || SaveFailuresRemaining-- > 0) throw new IOException("database is locked"); Saves++;
            DataProxy.Raise("UserDataSaved", new UserDataSaveEventArgs { User = (User)args[0]!, Item = (BaseItem)args[1]!,
                UserData = (UserItemData)args[2]!, SaveReason = (UserDataSaveReason)args[3]! }); return null;
        };
        Root = Folder(10, 0, "channel_x_UCfixture"); Items.AddRange(new BaseItem[] { Root, Video(11, 10), Video(12, 10) });
        Synchronizer = new YouTubeFolderWatchStateSynchronizer(Library, data, users, () => ScanActive, TimeSpan.FromMilliseconds(5), tasks,
            hidesShorts: user => HideShorts.Contains(user.InternalId));
    }
    public Folder Folder(long id, long parent, string external)
    {
        var f = new Folder { InternalId = id, ParentId = parent, Name = "fixture", ExternalId = external };
        f.SetProviderId(YouTubeFolderWatchStateSynchronizer.ProviderKey, YouTubeFolderWatchStateSynchronizer.ProviderValue); return f;
    }
    public Video Video(long id, long parent)
    {
        var video = "fixture" + id;
        var v = new Video { InternalId = id, ParentId = parent, ExternalId = video, Path = "https://www.youtube.com/watch?v=" + video };
        v.SetProviderId("YouTube", video); return v;
    }
    public UserItemData Data(long user, long item)
    {
        if (!_data.TryGetValue((user, item), out var d)) _data[(user, item)] = d = new UserItemData(); return d;
    }
    public void WatchAll() { foreach (var v in Items.OfType<Video>()) Data(1, v.InternalId).Played = true; }
    public bool Sync(long user = 1, long folder = 10) => Synchronizer.TrySynchronize(user, folder, CancellationToken.None);
    private BaseItem[] Query(InternalItemsQuery q)
    {
        if (q.User == null && q.Recursive && q.IsFolder == true && q.HasAnyProviderId.Length == 0) UnscopedFolderScans++;
        if (q.AncestorIds.Length != 0) { if (FailRead) throw new IOException("read failed"); BeforeRead?.Invoke(++_reads); }
        IEnumerable<BaseItem> result = Items.ToArray();
        if (q.User != null)
        {
            if (!q.EnforceShareLevel || !q.EnforceContentRestriction) throw new Exception("access filter omitted");
            result = result.Where(i => !Hidden.Contains((q.User.InternalId, i.InternalId)));
        }
        if (q.ItemIds.Length != 0) result = result.Where(i => q.ItemIds.Contains(i.InternalId));
        if (q.AncestorIds.Length != 0) result = result.Where(i => HasAncestor(i, q.AncestorIds)
            || IncludeRootInDescendants && q.AncestorIds.Contains(i.InternalId));
        if (q.IsFolder.HasValue) result = result.Where(i => (i is Folder) == q.IsFolder);
        if (!string.IsNullOrEmpty(q.ExternalId)) result = result.Where(i => i.ExternalId == q.ExternalId);
        if (q.HasAnyProviderId.Length != 0) result = result.Where(i => q.HasAnyProviderId.Any(p => !string.IsNullOrEmpty(i.GetProviderId(p))));
        return result.ToArray();
    }
    private bool HasAncestor(BaseItem item, long[] ancestors)
    {
        while (item.ParentId != 0)
        {
            if (ancestors.Contains(item.ParentId)) return true;
            var parent = Items.FirstOrDefault(i => i.InternalId == item.ParentId); if (parent == null) break; item = parent;
        }
        return false;
    }
    public void RaiseVideo(long id) => DataProxy.Raise("UserDataSaved", new UserDataSaveEventArgs
        { User = Users[0], Item = Items.Single(i => i.InternalId == id), UserData = Data(1, id) });
    public async Task WaitFor(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(3);
        while (!condition()) { if (DateTime.UtcNow > timeout) throw new Exception("worker timed out"); await Task.Delay(5); }
    }
    public void Dispose() => Synchronizer.Dispose();
}
