using Emby.YouTubePlugin;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

// Component closure for chapter G. The production modules are called directly.
// Google is a synthetic HttpMessageHandler. This executable also plays the
// media tools; --real uses actual FFmpeg (and --network actual yt-dlp).
if(args.FirstOrDefault() == "--child") { await Task.Delay(120000); return 0; }
if(args.FirstOrDefault() == "--ignore-config") return await FakeDownloader(args);
if(args.FirstOrDefault() == "-nostdin") { Console.Error.Write("Input #0, mov,mp4,m4a, from 'x':\n  Stream #0:0[0x1](und): Video: h264 (High)\n  Stream #0:1[0x2](und): Audio: aac (LC)\nStream mapping:\n"); return 0; }
if(args.FirstOrDefault() == "--host")
{
    // A disposable stand-in for the server process, to be hard-killed.
    await PersonalYouTubeToolProcess.RunAsync(args[1], Environment.ProcessPath!, new[] { "--ignore-config", "--output", Path.Combine(args[1], "x.%(ext)s") }, TimeSpan.FromMinutes(5), null, default);
    return 0;
}
static async Task<int> FakeDownloader(string[] args)
{
    var mode = Environment.GetEnvironmentVariable("YT_G_MODE") ?? "success";
    var output = args[Array.IndexOf(args, "--output") + 1].Replace("%(ext)s", "mp4");
    if(mode is "hang" or "orphan")
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--child" } })!;
        if(mode == "orphan") File.WriteAllBytes(output, new byte[1024]);
        var file = Environment.GetEnvironmentVariable("YT_G_PIDS")!;
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new[] { Environment.ProcessId, child.Id })); File.Move(file + ".tmp", file, true);
        if(mode == "hang") await child.WaitForExitAsync();
        return 0;
    }
    if(mode.StartsWith("refused:"))
    {
        // Refuse the first n attempts, each leaving a partial file behind.
        var file = Environment.GetEnvironmentVariable("YT_G_PIDS")! + ".attempts"; File.AppendAllText(file, "x");
        if(new FileInfo(file).Length <= int.Parse(mode[8..]))
        {
            File.WriteAllBytes(output + ".part", new byte[512]);
            Console.Error.WriteLine("ERROR: unable to download video data: HTTP Error 403: Forbidden synthetic-private-detail"); return 1;
        }
        if(Directory.GetFiles(Path.GetDirectoryName(output)!).Length != 0) return 1;
    }
    if(mode.StartsWith("stderr:")) { Console.Error.WriteLine("ERROR: [youtube] synthetic-private-detail: " + mode[7..]); return 1; }
    if(mode == "toolarge") { Console.WriteLine("[download] File is larger than max-filesize (9 bytes > 1 bytes). Aborting."); return 0; }
    if(mode == "slow") await Task.Delay(150);
    File.WriteAllBytes(output, new byte[mode == "oversize" ? 8192 : 1024]);
    if(mode == "oversize") await Task.Delay(2000);
    return 0;
}

if(args.FirstOrDefault() == "--real-google")
{
    // Two owners and two keys of one real project (or one key twice). Keys come
    // only from the environment and are never printed. Uses four quota units.
    var keys = new[] { "G_GOOGLE_KEY_A", "G_GOOGLE_KEY_B" }.Select(Environment.GetEnvironmentVariable).ToArray();
    if(keys.Any(string.IsNullOrWhiteSpace)) { Console.Error.WriteLine("Set G_GOOGLE_KEY_A and G_GOOGLE_KEY_B."); return 2; }
    var directory = Path.Combine(Path.GetTempPath(), "youtube-g-google-" + Guid.NewGuid().ToString("N")); var good = true;
    try
    {
        var real = new PersonalYouTubeStore(directory); var owners = keys.Select(_ => Guid.NewGuid()).ToArray(); var channel = args.ElementAtOrDefault(1) ?? "UC_x5XG1OV2P6uZZ5FSM9Ttw";
        for(var i = 0; i < 2; i++) real.Save(owners[i], 0, new[] { channel }, keys[i], false);
        var pages = await Task.WhenAll(owners.Select(o => new PersonalYouTubeCatalog(real).ReadPageAsync(real.Prepare(o), channel, null, default)));
        good = Enumerable.Range(0, 2).All(i => pages[i].OwnerUserId == owners[i] && pages[i].Videos.Length > 0) && pages[0].CollectionId != pages[1].CollectionId;
        Console.WriteLine(JsonSerializer.Serialize(new { Pass = good, Videos = pages.Select(x => x.Videos.Length) }));
        real.Save(owners[0], 1, new[] { channel }, "invalid-key-for-status-check", false); string code;
        try { await new PersonalYouTubeCatalog(real).ReadPageAsync(real.Prepare(owners[0]), channel, null, default); code = "none"; } catch(PersonalYouTubeJobFailure error) { code = error.Code; }
        Console.WriteLine(JsonSerializer.Serialize(new { Pass = code == "YouTubeKeyRejected", InvalidKey = code })); good &= code == "YouTubeKeyRejected";
    }
    catch(PersonalYouTubeJobFailure error) { Console.WriteLine(JsonSerializer.Serialize(new { Pass = false, error.Code })); good = false; }
    finally { if(Directory.Exists(directory)) Directory.Delete(directory, true); }
    return good ? 0 : 1;
}
string? Option(string name) { var at = Array.IndexOf(args, name); return at < 0 ? null : args[at + 1]; }
var evidence = Path.GetFullPath(Option("--output") ?? "verification/Suites/Stress/bin/results.json");
var ffmpeg = Option("--ffmpeg"); var ytdlp = Option("--yt-dlp"); var node = Option("--node");
var root = Path.Combine(Path.GetTempPath(), "youtube-g-closure-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var rows = new List<object>(); var tracked = new ConcurrentBag<int>(); var complete = false; string? failed = null;
void Check(string label, bool pass, object? values = null)
{ rows.Add(new { Label = label, Pass = pass, Values = values }); Console.WriteLine((pass ? "ok   " : "FAIL ") + label + (values == null ? "" : " " + JsonSerializer.Serialize(values))); if(!pass) throw new Exception(label); }
async Task<Exception> Failure(Func<Task> action) { try { await action(); } catch(Exception error) { return error; } throw new Exception("Expected failure"); }
async Task<string> Code(Func<Task> action) => await Failure(action) is var error && error is PersonalYouTubeJobFailure f ? f.Code : error.GetType().Name;
static bool Alive(int id) { try { using var p = Process.GetProcessById(id); return !p.HasExited; } catch(ArgumentException) { return false; } }
async Task<bool> Gone(IEnumerable<int> ids) { for(var i = 0; i < 100; i++) { if(!ids.Any(Alive)) return true; await Task.Delay(50); } return false; }
HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
HttpResponseMessage Error(int status, string reason) => new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = "synthetic-private-detail", errors = new[] { new { reason } } } })) };
string Chan(int n) => "UC" + n.ToString("D22");
string Vid(int c, int n) => c.ToString("D4") + n.ToString("D7");
object Item(string channel, string id, string title = "t", string privacy = "public") => new { contentDetails = new { videoId = id }, snippet = new { channelId = channel, title, description = "d" }, status = new { privacyStatus = privacy } };
object Channel(HttpRequestMessage r) { var id = Query(r)["id"]; return new { items = new[] { new { id, contentDetails = new { relatedPlaylists = new { uploads = "UU" + id[2..] } } } } }; }
Dictionary<string, string> Query(HttpRequestMessage r) => r.RequestUri!.Query.TrimStart('?').Split('&').Select(v => v.Split('=', 2)).ToDictionary(v => v[0], v => Uri.UnescapeDataString(v[1]));
bool IsChannel(HttpRequestMessage r) => r.RequestUri!.AbsolutePath.EndsWith("/channels");

try
{
    var store = new PersonalYouTubeStore(root);
    var fast = new[] { TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40) };
    PersonalYouTubeCatalog Catalog(HttpClient http, PersonalYouTubeStore? profiles = null) => new(profiles ?? store, http) { RetryDelays = fast, RequestLimit = TimeSpan.FromMilliseconds(300) };
    PersonalYouTubeStore.Prepared Owner(PersonalYouTubeStore s, params string[] channels) { var id = Guid.NewGuid(); s.Save(id, 0, channels, "synthetic-key-" + id.ToString("N"), false); return s.Prepare(id); }
    var exe = Environment.ProcessPath!; var c0 = Chan(0);

    // ---- Catalog deadline and retry
    {
        var a = Owner(store, c0); var calls = 0; var watch = Stopwatch.StartNew();
        using var stalled = new HttpClient(new Handler((r, t) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }); }));
        var code = await Code(() => Catalog(stalled).ReadPageAsync(a, c0, null, default));
        Check("G1 stalled body ends at the attempt limit and fails after three attempts", code == "YouTubeUnavailable" && calls == 3 && watch.Elapsed < TimeSpan.FromSeconds(5), new { code, calls, watch.ElapsedMilliseconds });
        using var cancel = new CancellationTokenSource(100); calls = 0;
        Check("G1 caller cancellation of a stalled body is a cancellation without retry", await Failure(() => Catalog(stalled).ReadPageAsync(a, c0, null, cancel.Token)) is OperationCanceledException && calls == 1);
        var defaults = new PersonalYouTubeCatalog(store);
        Check("G1 production limits are 30 s per attempt and two retries", defaults.RequestLimit == TimeSpan.FromSeconds(30) && defaults.RetryDelays.Length == 2);
        foreach(var (name, status, reason, expected, attempts) in new[] {
            ("daily quota", 403, "quotaExceeded", "YouTubeQuotaExceeded", 1), ("rate limit", 403, "rateLimitExceeded", "YouTubeQuotaExceeded", 3),
            ("key", 400, "API_KEY_INVALID", "YouTubeKeyRejected", 1), ("server error", 503, "backendError", "YouTubeUnavailable", 3), ("unknown", 400, "other", "YouTubeRequestFailed", 1) })
        {
            calls = 0; using var http = new HttpClient(new Handler((r, t) => { calls++; return Task.FromResult(Error(status, reason)); }));
            var error = await Failure(() => Catalog(http).ReadPageAsync(Owner(store, c0), c0, null, default));
            Check("G1 " + name + " has fixed code and bounded attempts", error is PersonalYouTubeJobFailure f && f.Code == expected && calls == attempts && !error.ToString().Contains("synthetic-"), new { calls });
        }
        calls = 0; using(var html = new HttpClient(new Handler((r, t) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") }); })))
            Check("G1 HTML gateway error is transient", await Code(() => Catalog(html).ReadPageAsync(a, c0, null, default)) == "YouTubeUnavailable" && calls == 3);
        calls = 0; using(var recover = new HttpClient(new Handler((r, t) => { calls++; if(calls < 3) throw new HttpRequestException("synthetic-private-detail"); return Task.FromResult(Json(IsChannel(r) ? Channel(r) : new { items = new[] { Item(c0, Vid(0, 1)) } })); })))
            Check("G1 temporary network failure recovers", (await Catalog(recover).ReadPageAsync(a, c0, null, default)).Videos.Length == 1 && calls == 4);
        calls = 0; using(var rotate = new HttpClient(new Handler((r, t) => { calls++; var v = store.Read(a.OwnerUserId); store.Save(a.OwnerUserId, v.Revision, v.Channels, "synthetic-rotated", false); throw new HttpRequestException(); })))
            Check("G1 rotated key stops retries before another request", await Failure(() => Catalog(rotate).ReadPageAsync(a, c0, null, default)) is InvalidOperationException && calls == 1);
        a = store.Prepare(a.OwnerUserId);
        using var metadata = new HttpClient(new Handler((r, t) => Task.FromResult(Json(IsChannel(r) ? Channel(r) : new { items = new[] {
            Item(c0, Vid(0, 1), "first"), Item(c0, Vid(0, 1), "conflict"), Item(c0, Vid(0, 2), "Private video", "private"), Item(c0, Vid(0, 3), "Deleted video", "privacyStatusUnspecified"), Item(c0, Vid(0, 4), "last", "unlisted") } }))));
        var page = await Catalog(metadata).ReadPageAsync(a, c0, null, default);
        Check("G3 conflicting duplicate keeps first metadata; private and deleted entries are left out", page.Videos.Select(v => v.Title).SequenceEqual(new[] { "first", "last" }));
        int active = 0, peak = 0;
        using var many = new HttpClient(new Handler(async (r, t) => { var now = Interlocked.Increment(ref active); lock(rows) peak = Math.Max(peak, now); await Task.Delay(20, t); Interlocked.Decrement(ref active); return Json(IsChannel(r) ? Channel(r) : new { items = new[] { Item(c0, Vid(0, 1)) } }); }));
        await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => new PersonalYouTubeCatalog(store, many).ReadPageAsync(Owner(store, c0), c0, null, default)));
        Check("G6 simultaneous catalog requests are bounded server-wide", peak <= 8 && peak > 1, new { peak });
    }

    // ---- Selection
    {
        var counts = new Dictionary<string, int>(); var requests = new ConcurrentDictionary<string, int>();
        HttpClient Library(int delay = 0) => new(new Handler(async (r, t) => {
            if(delay > 0) await Task.Delay(delay, t);
            if(IsChannel(r)) return Json(Channel(r));
            var q = Query(r); var channel = "UC" + q["playlistId"][2..]; var from = q.TryGetValue("pageToken", out var token) ? int.Parse(token) : 0;
            requests.AddOrUpdate(channel, 1, (_, v) => v + 1);
            var c = int.Parse(channel[2..]); var to = Math.Min(counts[channel], from + 50);
            var items = Enumerable.Range(from, to - from).Select(n => Item(channel, Vid(c, n))).ToArray();
            return Json(to < counts[channel] ? new { items, nextPageToken = to.ToString() } : new { items });
        }));
        PersonalYouTubeInitialRefresh Refresh(HttpClient http) => new(root, Catalog(http), null!, null!, null!);
        async Task<Dictionary<string, PersonalYouTubeInitialRefresh.Selected>> Select(int max, params int[] sizes)
        {
            counts.Clear(); requests.Clear(); for(var i = 0; i < sizes.Length; i++) counts[Chan(i)] = sizes[i];
            using var http = Library(); return await Refresh(http).SelectAsync(Owner(store, counts.Keys.ToArray()), max, default);
        }
        string Spread(Dictionary<string, PersonalYouTubeInitialRefresh.Selected> s) => string.Join(",", s.Keys.GroupBy(id => id[..4]).OrderBy(g => g.Key).Select(g => g.Count()));
        var picked = await Select(10, 2, 500); Check("G3 a small channel leaves its share to the others", Spread(picked) == "2,8");
        Check("G3 selection takes the newest videos and reads one page per channel", picked.ContainsKey(Vid(1, 0)) && picked.ContainsKey(Vid(1, 7)) && requests.Values.All(v => v == 1));
        picked = await Select(10, 500, 500, 500); Check("G3 remainder is distributed", Spread(picked) == "4,3,3");
        picked = await Select(100, Enumerable.Repeat(3, 99).Append(100000).ToArray()); Check("G3 100 channels each receive a video", picked.Keys.Select(id => id[..4]).Distinct().Count() == 100 && requests.Values.Sum() == 100);
        picked = await Select(60, 0, 60, 0); Check("G3 empty channels do not fail the others", Spread(picked) == "60");
        Check("G3 no videos has its own code", await Code(() => Select(5, 0)) == "NoVideosFound");
        var memory = GC.GetTotalMemory(true); var clock = Stopwatch.StartNew();
        picked = await Select(10000, 250000); Check("G6 10 000 videos from a channel with 250 000 read only 200 pages", picked.Count == 10000 && requests.Values.Single() == 200, new { clock.ElapsedMilliseconds, ManagedMB = (GC.GetTotalMemory(true) - memory) >> 20 });
        var before = await Select(3, 100); counts[c0] = 100; // A newly uploaded video becomes the first entry.
        using(var renewed = new HttpClient(new Handler((r, t) => Task.FromResult(Json(IsChannel(r) ? Channel(r) : new { items = new[] { Item(c0, "newestvideo") }.Concat(Enumerable.Range(0, 49).Select(n => Item(c0, Vid(0, n)))).ToArray() })))))
        { var after = await Refresh(renewed).SelectAsync(Owner(store, c0), 3, default); Check("G3 a new upload enters the next selection and the oldest leaves", after.Keys.SequenceEqual(new[] { "newestvideo", Vid(0, 0), Vid(0, 1) }) && !after.ContainsKey(before.Keys.Last())); }
        foreach(var kind in new[] { "empty", "duplicate", "repeated" })
        {
            var pages = 0;
            using var endless = new HttpClient(new Handler((r, t) => { if(IsChannel(r)) return Task.FromResult(Json(Channel(r))); pages++;
                return Task.FromResult(Json(new { items = kind == "duplicate" ? new[] { Item(c0, Vid(0, 1)) } : Array.Empty<object>(), nextPageToken = kind == "repeated" ? "same" : "p" + pages })); }));
            var code = await Code(() => Refresh(endless).SelectAsync(Owner(store, c0), 5, default));
            Check("G3 endless " + kind + " pages stop", code == "YouTubeCatalogIncomplete" && pages <= 6, new { pages });
        }
        counts.Clear(); for(var i = 0; i < 100; i++) counts[Chan(i)] = 1;
        using(var slow = Library(100)) { var refresh = Refresh(slow); refresh.CatalogLimit = TimeSpan.FromMilliseconds(500); clock.Restart();
            Check("G1 whole catalog phase has one deadline", await Code(() => refresh.SelectAsync(Owner(store, counts.Keys.ToArray()), 100, default)) == "YouTubeUnavailable" && clock.Elapsed < TimeSpan.FromSeconds(3)); }
    }

    // ---- Media tool processes
    var owner = Owner(store, c0);
    PersonalYouTubeCatalog.Page Page(PersonalYouTubeStore.Prepared s, params string[] ids) => new(s.OwnerUserId, s.CollectionId, s.GenerationId, s.Revision, s.KeyRevision, s.Channels[0], ids.Select(id => new PersonalYouTubeCatalog.Video(id, "t", "d")).ToArray(), null);
    PersonalYouTubeVideoBuffer Buffer() => new(root, exe, exe, exe) { RetryDelays = fast };
    const string id0 = "abcdefghijk"; var pidFile = Path.Combine(root, "pids");
    void Mode(string mode) { Environment.SetEnvironmentVariable("YT_G_MODE", mode); Environment.SetEnvironmentVariable("YT_G_PIDS", pidFile); File.Delete(pidFile); }
    async Task<int[]> Started()
    {
        for (var i = 0; ; i++)
        {
            try
            {
                var ids = JsonSerializer.Deserialize<int[]>(File.ReadAllText(pidFile))!;
                foreach (var id in ids) tracked.Add(id);
                return ids;
            }
            // On Windows the file can be visible while the move still owns it.
            catch (IOException) when (i < 200) { await Task.Delay(50); }
        }
    }
    bool Staged() => Directory.Exists(Path.Combine(root, "buffer")) && Directory.EnumerateFiles(Path.Combine(root, "buffer"), "*", SearchOption.AllDirectories).Any();
    foreach(var reason in new[] { "cancel", "timeout", "profile" })
    {
        Mode("hang"); using var cts = new CancellationTokenSource(); var buffer = Buffer(); if(reason == "timeout") buffer.DownloadLimit = TimeSpan.FromSeconds(3);
        var pending = buffer.DownloadAsync(owner, Page(owner, id0), id0, 4096, cts.Token); var ids = await Started();
        if(reason == "cancel") cts.Cancel(); if(reason == "profile") { store.Save(owner.OwnerUserId, owner.Revision, owner.Channels, "synthetic-next", false); owner = store.Prepare(owner.OwnerUserId); }
        var error = await Failure(() => pending.WaitAsync(TimeSpan.FromSeconds(20)));
        Check("G2 running tool tree ends on " + reason, (reason switch { "cancel" => error is OperationCanceledException, "timeout" => error is PersonalYouTubeJobFailure { Code: "MediaToolTimeout" }, _ => error is InvalidOperationException }) && await Gone(ids) && !Staged(), new { Error = error is PersonalYouTubeJobFailure f ? f.Code : error.GetType().Name });
    }
    {
        PersonalYouTubeToolProcess.PipeGrace = TimeSpan.FromSeconds(1); Mode("orphan"); var watch = Stopwatch.StartNew();
        var video = await Buffer().DownloadAsync(owner, Page(owner, id0), id0, 4096, default).WaitAsync(TimeSpan.FromSeconds(30)); var ids = await Started();
        Check("G2 helper holding pipes after its parent ended is removed and the job continues", video.Bytes == 1024 && await Gone(ids), new { watch.ElapsedMilliseconds });
        Buffer().Release(video);
        PersonalYouTubeToolProcess.PipeGrace = TimeSpan.FromSeconds(60); Mode("orphan"); using var cts = new CancellationTokenSource();
        var pending = Buffer().DownloadAsync(owner, Page(owner, id0), id0, 4096, cts.Token); ids = await Started();
        for(var i = 0; i < 100 && Alive(ids[0]); i++) await Task.Delay(50);
        var orphaned = !Alive(ids[0]) && Alive(ids[1]); cts.Cancel();
        Check("G2 cancellation while an orphan holds the pipes", orphaned && await Failure(() => pending.WaitAsync(TimeSpan.FromSeconds(20))) is OperationCanceledException && await Gone(ids) && !Staged());
        PersonalYouTubeToolProcess.PipeGrace = TimeSpan.FromSeconds(5);
        Mode("hang"); var other = Path.Combine(root, "other-server"); Directory.CreateDirectory(other);
        using var host = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--host", root } })!; tracked.Add(host.Id); ids = await Started();
        host.Kill(false); await host.WaitForExitAsync();
        if(OperatingSystem.IsLinux())
        {
            await Task.Delay(500); var survived = ids.All(Alive);
            PersonalYouTubeToolProcess.KillAbandoned(other); var kept = ids.All(Alive);
            PersonalYouTubeToolProcess.KillAbandoned(root);
            Check("G2 tools surviving a killed server are removed at start, for that storage root only", survived && kept && await Gone(ids), new { survived, kept });
        }
        else Check("G2 Windows ends the tool tree with a killed server", await Gone(ids));
    }
    var failures = new Dictionary<string, string> {
        ["Private video. Sign in if you've been granted access to this video"] = "VideoLoginRequired", ["Sign in to confirm your age."] = "VideoLoginRequired",
        ["Sign in to confirm you\u2019re not a bot."] = "YouTubeDownloadBlocked", ["unable to download video data: HTTP Error 429: Too Many Requests"] = "YouTubeDownloadBlocked",
        ["Video unavailable. This video has been removed by the uploader"] = "VideoUnavailable", ["Requested format is not available. Use --list-formats"] = "VideoFormatUnsupported",
        ["This live event will begin in 3 hours."] = "VideoNotReady", ["unable to write data: [Errno 28] No space left on device"] = "StorageFull",
        ["Unable to download webpage: <urlopen error [Errno -2] Name or service not known>"] = "YouTubeUnavailable", ["unable to download video data: HTTP Error 403: Forbidden"] = "YouTubeDownloadBlocked", ["something new"] = "VideoDownloadFailed" };
    foreach(var (text, expected) in failures)
    {
        Mode("stderr:" + text); var error = await Failure(() => Buffer().DownloadAsync(owner, Page(owner, id0), id0, 4096, default));
        Check("G4 downloader failure " + expected + " is sanitized: " + text[..Math.Min(24, text.Length)], error is PersonalYouTubeJobFailure f && f.Code == expected && !error.ToString().Contains("synthetic-") && !Staged());
    }
    foreach(var (refusals, expected, attempts) in new[] { (1, "ok", 2), (2, "ok", 3), (9, "YouTubeDownloadBlocked", 3) })
    {
        Mode("refused:" + refusals); File.Delete(pidFile + ".attempts"); var tried = Buffer(); string outcome;
        try { tried.Release(await tried.DownloadAsync(owner, Page(owner, id0), id0, 4096, default)); outcome = "ok"; } catch(PersonalYouTubeJobFailure error) { outcome = error.Code; }
        Check("G4 " + refusals + " refused media downloads end as " + expected + " after " + attempts + " attempts", outcome == expected && new FileInfo(pidFile + ".attempts").Length == attempts && !Staged(), new { outcome });
    }
    foreach(var mode in new[] { "toolarge", "oversize" }) { Mode(mode); Check("G4 " + mode + " has its own code", await Code(() => Buffer().DownloadAsync(owner, Page(owner, id0), id0, 4096, default)) == "VideoTooLarge" && !Staged()); }
    { var text = Path.Combine(root, "not-a-program"); File.WriteAllText(text, "x"); Check("G4 a tool that cannot start is a configuration failure", await Code(() => new PersonalYouTubeVideoBuffer(root, text, exe, exe).DownloadAsync(owner, Page(owner, id0), id0, 4096, default)) == "MediaToolsUnavailable" && !Staged()); }

    // ---- Actual FFmpeg validation
    if(ffmpeg != null)
    {
        var samples = Path.Combine(root, "samples"); Directory.CreateDirectory(samples);
        async Task Make(string name, string arguments) { using var p = Process.Start(new ProcessStartInfo(ffmpeg, "-nostdin -v error -y " + arguments + " \"" + Path.Combine(samples, name) + "\"") { UseShellExecute = false, CreateNoWindow = true })!; await p.WaitForExitAsync(); if(p.ExitCode != 0) throw new Exception("Sample " + name); }
        const string v = "-f lavfi -i testsrc2=s=320x180:r=25:d=12", s = "-f lavfi -i sine=d=12";
        await Make("good.mp4", v + " " + s + " -c:v libx264 -pix_fmt yuv420p -c:a aac"); await Make("silent.mp4", v + " -c:v libx264 -pix_fmt yuv420p");
        await Make("title.mp4", v + " " + s + " -c:v libx264 -pix_fmt yuv420p -c:a aac -metadata title=\"x\n  Stream #0:9: Video: vp9\"");
        await Make("vp9.mp4", v + " " + s + " -c:v libvpx-vp9 -deadline realtime -c:a aac"); await Make("mp3.mp4", v + " " + s + " -c:v libx264 -pix_fmt yuv420p -c:a libmp3lame");
        await Make("audio.mp4", s + " -c:a aac"); await Make("webm.mp4", v + " -c:v libvpx-vp9 -deadline realtime -f webm"); await Make("two.mp4", v + " " + v + " -map 0:v -map 1:v -c:v libx264 -pix_fmt yuv420p");
        await Make("fast.mp4", "-i \"" + Path.Combine(samples, "good.mp4") + "\" -c copy -movflags +faststart");
        File.WriteAllBytes(Path.Combine(samples, "zero.mp4"), new byte[1024]);
        var whole = File.ReadAllBytes(Path.Combine(samples, "fast.mp4")); File.WriteAllBytes(Path.Combine(samples, "cut.mp4"), whole[..(whole.Length * 2 / 3)]); File.WriteAllText(Path.Combine(samples, "html.mp4"), "<html>" + new string('x', 2000));
        async Task<string> Validate(string name)
        {
            var fake = new PersonalYouTubeVideoBuffer(root, exe, ffmpeg, exe); Mode("copy");
            var method = typeof(PersonalYouTubeVideoBuffer).GetMethod("ValidateAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            try { await (Task)method.Invoke(fake, new object[] { Path.Combine(samples, name), CancellationToken.None })!; return "ok"; } catch(PersonalYouTubeJobFailure e) { return e.Code; }
        }
        foreach(var name in new[] { "good.mp4", "silent.mp4", "fast.mp4", "title.mp4" }) { var result = await Validate(name); Check("G4 real FFmpeg accepts " + name, result == "ok", new { result }); }
        foreach(var name in new[] { "vp9.mp4", "mp3.mp4", "audio.mp4", "webm.mp4", "two.mp4", "zero.mp4", "cut.mp4", "html.mp4" }) { var result = await Validate(name); Check("G4 real FFmpeg rejects " + name, result == "VideoFormatUnsupported", new { result }); }
    }
    // ---- Actual yt-dlp, Node and FFmpeg against YouTube
    if(ytdlp != null && node != null && ffmpeg != null)
    {
        var real = new PersonalYouTubeVideoBuffer(root, ytdlp, ffmpeg, node); const string sample = "DTi8wZ1a1TA"; var watch = Stopwatch.StartNew();
        var video = await real.DownloadAsync(owner, Page(owner, sample), sample, 64L << 20, default);
        Check("G4 real public video downloads and validates", video.Bytes > 10000 && File.Exists(video.Path), new { video.Bytes, watch.ElapsedMilliseconds }); real.Release(video);
        foreach(var (name, id, expected) in new[] { ("nonexistent", "aaaaaaaaaaa", "VideoUnavailable"), ("removed", "6SJNVb0GnPI", "VideoUnavailable"), ("country restricted", "sJL6WA-aGkQ", "VideoUnavailable"),
            ("age restricted", "Tq92D6wQ1mg", "VideoLoginRequired"), ("private", "yZIXLfi8CZQ", "VideoLoginRequired") })
        { var code = await Code(async () => real.Release(await real.DownloadAsync(owner, Page(owner, id), id, 512L << 20, default))); Check("G4 real provider failure: " + name, code == expected && !Staged(), new { code }); }
        Check("G4 real maximum size", await Code(() => real.DownloadAsync(owner, Page(owner, sample), sample, 1024, default)) == "VideoTooLarge" && !Staged());
        var started = Stopwatch.StartNew(); using var cts = new CancellationTokenSource(); var pending = real.DownloadAsync(owner, Page(owner, sample), sample, 64L << 20, cts.Token); await Task.Delay(1500);
        var names = new[] { Path.GetFileNameWithoutExtension(ytdlp) }; var live = names.SelectMany(Process.GetProcessesByName).Select(p => p.Id).ToArray(); foreach(var id in live) tracked.Add(id); cts.Cancel();
        Check("G2 real yt-dlp tree ends on cancellation", live.Length > 0 && await Failure(() => pending.WaitAsync(TimeSpan.FromSeconds(20))) is OperationCanceledException && await Gone(live) && !Staged(), new { Processes = live.Length });
        real.DownloadLimit = TimeSpan.FromSeconds(1.5);
        Check("G2 real yt-dlp time limit", await Code(() => real.DownloadAsync(owner, Page(owner, sample), sample, 64L << 20, default)) == "MediaToolTimeout" && !Staged());
    }

    // ---- A busy owner is not a storage fault
    Check("G5 a wait limit has its own code", PersonalYouTubeJobFailure.StorageCode(new InvalidOperationException("x", new PersonalYouTubeTransferLease.WaitTimeoutException())) == "StorageBusy" && PersonalYouTubeJobFailure.StorageCode(new IOException()) == "StorageUnavailable");
    // ---- A failed status report does not end the owner's queue
    {
        var dir = Path.Combine(root, "queue"); var queue = new PersonalYouTubeStore(dir); var saver = Guid.NewGuid(); var channel = "UC" + new string('q', 22);
        queue.Save(saver, 0, new[] { channel }, "synthetic-queue", false); var runs = 0; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var block = new ManualResetEventSlim();
        using var jobs = new PersonalYouTubeJobs(dir, async (snapshot, _, token) => {
            if(Interlocked.Increment(ref runs) == 1) { using var callback = token.Register(() => { block.Wait(TimeSpan.FromSeconds(20)); throw new InvalidOperationException("callback"); }); entered.SetResult(); await Task.Delay(Timeout.Infinite, token); }
            return new(new(9, Guid.NewGuid()), new[] { new PersonalYouTubeNativeBindings.NativeItem(10, Guid.NewGuid()) }, snapshot.Revision); });
        jobs.Notify(saver); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for(var revision = 1; revision <= 20; revision++) { queue.Save(saver, revision, new[] { channel }, null, false); await Task.Run(() => jobs.Notify(saver)).WaitAsync(TimeSpan.FromSeconds(2)); }
        var waited = runs == 1 && jobs.Read(saver).State == "Queued"; block.Set(); await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check("G6 repeated saves pass a blocked and failing cancellation callback; one newest job follows", waited && runs == 2 && jobs.Read(saver).State == "Ready" && jobs.Read(saver).ProfileRevision == 21, new { runs });
        // Hold the status monitor past its limit while the job reports.

        var hold = new ManualResetEventSlim(); var held = new TaskCompletionSource(); var report = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var second = 0;
        using var stuck = new PersonalYouTubeJobs(dir, async (snapshot, _, _) => { if(Interlocked.Increment(ref second) == 1) { report.SetResult(); await go.Task; } return new(new(9, Guid.NewGuid()), new[] { new PersonalYouTubeNativeBindings.NativeItem(10, Guid.NewGuid()) }, snapshot.Revision); });
        var gate = typeof(PersonalYouTubeJobs).GetField("_gate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(stuck)!;
        queue.Save(saver, 21, new[] { channel }, null, false); stuck.Notify(saver); await report.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var thread = new Thread(() => { lock(gate) { held.SetResult(); hold.Wait(TimeSpan.FromSeconds(90)); } }) { IsBackground = true }; thread.Start(); await held.Task; go.SetResult();
        await Task.Delay(PersonalYouTubeTransferLease.MaximumWait * 2 + TimeSpan.FromSeconds(3)); hold.Set(); thread.Join();
        queue.Save(saver, 22, new[] { channel }, null, false); stuck.Notify(saver); await stuck.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check("G6 a status monitor held past its limit does not end the owner's queue", second == 2 && stuck.Read(saver).State == "Ready" && stuck.Read(saver).ProfileRevision == 23, new { runs = second });
    }

    // ---- Storage turns and reservations
    {
        var dir = Path.Combine(root, "budget"); Directory.CreateDirectory(dir);
        // Cancellation completes on the thread pool, so await the cancelled
        // waiters before inspecting them. "Late" counts rounds that needed it.
        int misordered = 0, lost = 0, notCancelled = 0, late = 0; const int rounds = 300;
        for(var round = 0; round < rounds; round++)
        {
            var order = new ConcurrentQueue<int>(); var first = await PersonalYouTubeStorageBudget.EnterAsync(dir, default);
            var waiting = new List<Task>(); using var cancelled = new CancellationTokenSource(); var stopped = new List<Task>();
            for(var i = 0; i < 1000; i++) { var n = i; if(i % 10 == 5) stopped.Add(PersonalYouTubeStorageBudget.EnterAsync(dir, cancelled.Token)); else waiting.Add(Wait(n)); }
            async Task Wait(int n) { using var turn = await PersonalYouTubeStorageBudget.EnterAsync(dir, default); order.Enqueue(n); }
            cancelled.Cancel(); first.Dispose(); first.Dispose(); await Task.WhenAll(waiting).WaitAsync(TimeSpan.FromSeconds(20));
            if(!stopped.All(t => t.IsCanceled)) late++;
            try { await Task.WhenAll(stopped).WaitAsync(TimeSpan.FromSeconds(20)); } catch(OperationCanceledException) { }
            if(!order.SequenceEqual(order.OrderBy(n => n))) misordered++;
            if(order.Count != 900) lost++;
            if(!stopped.All(t => t.IsCanceled)) notCancelled++;
        }
        Check("G6 900 waiters are served in arrival order; 100 cancelled waiters lose nothing", misordered + lost + notCancelled == 0, new { rounds, misordered, lost, notCancelled, late });
        long free = 1L << 40; PersonalYouTubeStorageBudget.VolumeReader = _ => (free, 1L << 41);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(); Task<PersonalYouTubeStorageBudget.Reservation> R(Guid o, long limit = 1 << 20, long collection = 1 << 18, CancellationToken t = default) => PersonalYouTubeStorageBudget.ReserveAsync(dir, o, limit, collection, t);
        var ra = await R(a); var rc = R(b, (1 << 20) - 1, 1 << 18);
        await Task.Delay(100); Check("G5 two reservations do not share the same bytes", ra.Allowance == 1 << 18 && !rc.IsCompleted); // One byte short of room for both.
        using(var giveUp = new CancellationTokenSource(50)) Check("G5 waiting reservation can be cancelled", await Failure(() => R(c, t: giveUp.Token)) is OperationCanceledException);
        ra.Dispose(); var rb = await rc.WaitAsync(TimeSpan.FromSeconds(5)); Check("G5 released reservation admits the next owner in full", rb.Allowance == 1 << 18);
        Directory.CreateDirectory(Path.Combine(dir, "media")); File.WriteAllText(Path.Combine(dir, "media", "kept"), "x"); var media = Path.Combine(dir, "media", "external"); File.WriteAllBytes(media, new byte[900000]);
        Check("G5 growth from outside after the reservation stops before publication", await Code(() => { rb.Require(200000); return Task.CompletedTask; }) == "StorageBudgetExceeded"); File.Delete(media);
        free = 4096; PersonalYouTubeStorageBudget.VolumeReader = _ => (free, 4096); Check("G5 disk filled by another process stops the next step", await Code(() => { rb.Require(200000); return Task.CompletedTask; }) == "StorageFull"); rb.Dispose();
        free = 0; Check("G5 full disk is reported before any download", await Code(() => R(a)) == "StorageFull"); PersonalYouTubeStorageBudget.VolumeReader = null;
        Check("G5 disk errors map to owner codes", PersonalYouTubeJobFailure.StorageCode(new Exception("x", new IOException("x", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28))) == "StorageFull" && PersonalYouTubeJobFailure.StorageCode(new DirectoryNotFoundException()) == "StorageUnavailable" && PersonalYouTubeJobFailure.StorageCode(new InvalidDataException()) == null);
        // Vanished media volume with a published current collection.
        var vol = Path.Combine(root, "volume"); var profiles = new PersonalYouTubeStore(vol); var p = Owner(profiles, c0); var journal = new PersonalYouTubePublicationJournal(vol);
        // A new installation: reserving must leave media to the first publication.
        using(var initial = await PersonalYouTubeStorageBudget.ReserveAsync(vol, p.OwnerUserId, 1 << 20, 1 << 18, default)) { initial.Require(1024); }
        Check("G5 the first reservation leaves a new installation publishable", !Directory.Exists(Path.Combine(vol, "media")) && journal.Entries().Length == 0);
        journal.Begin(p); var native = new PersonalYouTubeNativeBindings.NativeItem(41, Guid.NewGuid()); journal.ReserveRootIdentity(p, native.ItemId); new PersonalYouTubeNativeBindings(vol).Register(p, new[] { native }); 
        var running = await PersonalYouTubeStorageBudget.ReserveAsync(vol, p.OwnerUserId, 1 << 20, 1 << 18, default); var alongside = await PersonalYouTubeStorageBudget.ReserveAsync(vol, Guid.NewGuid(), 1 << 20, 1 << 18, default);
        Directory.CreateDirectory(Path.Combine(vol, "media", "owner")); File.WriteAllText(Path.Combine(vol, "media", "owner", "v.mp4"), "x");
        Check("G5 published state is recorded in the fixture journal", journal.Activate(p, native));
        await Task.WhenAll(Task.Run(running.Dispose), Task.Run(alongside.Dispose));
        Check("G5 finished jobs agree on one volume identity", File.ReadAllText(Path.Combine(vol, "media-volume.id")) == File.ReadAllText(Path.Combine(vol, "media", ".media-volume.id")) && PersonalYouTubeStorageBudget.VolumeAvailable(vol));
        Directory.Move(Path.Combine(vol, "media"), Path.Combine(vol, "away"));
        Check("G5 missing media volume is not an empty budget", !PersonalYouTubeStorageBudget.VolumeAvailable(vol) && await Code(() => PersonalYouTubeStorageBudget.ReserveAsync(vol, p.OwnerUserId, 1 << 20, 1 << 18, default)) == "StorageUnavailable");
        var gate = typeof(PersonalYouTubeStorageBudget).GetField("VolumeGate", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        var parallel = Enumerable.Range(0, 8).Select(_ => Task.Run(() => PersonalYouTubeStorageBudget.VolumeAvailable(vol))).ToArray();
        await Task.WhenAny(Task.WhenAll(parallel), Task.Delay(10000));
        Check("G5 a missing volume is reported to jobs on every thread", !Monitor.IsEntered(gate) && parallel.All(t => t.IsCompletedSuccessfully && !t.Result), new { Done = parallel.Count(t => t.IsCompleted) });
        // Job status uses a similar lock; invalid files must not hold it.
        using(var jobs = new PersonalYouTubeJobs(vol, (_, _, _) => throw new InvalidOperationException()))
        {
            var status = Path.Combine(vol, "jobs", p.OwnerUserId.ToString("N") + ".json"); Directory.CreateDirectory(Path.GetDirectoryName(status)!);
            var jobGate = typeof(PersonalYouTubeJobs).GetField("_gate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(jobs)!; var held = false;
            foreach(var text in new[] { "{", "{}" }) { File.WriteAllText(status, text); try { jobs.Read(p.OwnerUserId); } catch(InvalidDataException) { } held |= Monitor.IsEntered(jobGate); }
            File.Delete(status); Check("G7 invalid job status does not hold the status lock", !held);
        }
        // The same when the journal itself is unreadable.
        var journalFile = Path.Combine(vol, "publication-journal.required"); var intact = File.ReadAllBytes(journalFile); File.WriteAllText(journalFile, "{");
        var unreadable = await Code(() => PersonalYouTubeStorageBudget.ReserveAsync(vol, p.OwnerUserId, 1 << 20, 1 << 18, default)); File.WriteAllBytes(journalFile, intact);
        var after = Task.Run(() => PersonalYouTubeStorageBudget.VolumeAvailable(vol)); await Task.WhenAny(after, Task.Delay(10000));
        Check("G5 an unreadable journal does not block later jobs", unreadable == "InvalidDataException" && !Monitor.IsEntered(gate) && after.IsCompletedSuccessfully && !after.Result, new { unreadable, Held = Monitor.IsEntered(gate), Status = after.Status.ToString(), Error = after.Exception?.InnerException?.GetType().Name });
        Directory.CreateDirectory(Path.Combine(vol, "media")); Check("G5 an empty replacement directory is not accepted either", !PersonalYouTubeStorageBudget.VolumeAvailable(vol)); Directory.Delete(Path.Combine(vol, "media"));
        Directory.Move(Path.Combine(vol, "away"), Path.Combine(vol, "media")); Check("G5 returned volume is usable without changes", PersonalYouTubeStorageBudget.VolumeAvailable(vol));
        Directory.Delete(Path.Combine(vol, "media"), true); profiles.Delete(p.OwnerUserId, p.Revision);
        (await PersonalYouTubeStorageBudget.ReserveAsync(vol, p.OwnerUserId, 1 << 20, 1 << 18, default)).Dispose(); Check("G5 a deleted collection does not block storage forever", PersonalYouTubeStorageBudget.VolumeAvailable(vol));
    }
    // ---- Cleanup isolation, with the publisher deliberately absent
    if(OperatingSystem.IsWindows())
    {
        Mode("slow"); string[] ids = { Vid(0, 0), Vid(0, 1), Vid(0, 2) }; FileStream? held = null; var turns = 0;
        using var http = new HttpClient(new Handler((r, t) => Task.FromResult(Json(IsChannel(r) ? Channel(r) : new { items = ids.Select(i => Item(c0, i)).ToArray() }))));
        var refresh = new PersonalYouTubeInitialRefresh(root, Catalog(http), Buffer(), null!, null!) { Turn = t => { turns++; if(turns == 4) held = new FileStream(Directory.EnumerateFiles(Path.Combine(root, "buffer"), ids[0] + ".mp4", SearchOption.AllDirectories).Single(), FileMode.Open, FileAccess.Read, FileShare.None);
            return Task.FromResult<IDisposable>(turns == 4 ? throw new PersonalYouTubeJobFailure("StorageFull") : new Nothing()); } };
        var code = await Code(() => refresh.RunPreparedAsync(owner, 3, 4096, 65536, null, default));
        var left = Directory.EnumerateFiles(Path.Combine(root, "buffer"), "*.mp4", SearchOption.AllDirectories).Select(Path.GetFileNameWithoutExtension).ToArray(); held!.Dispose();
        Check("G5 one locked staging file neither keeps the others nor hides the original failure", code == "StorageFull" && left.SequenceEqual(new[] { ids[0] }), new { code, Left = left.Length });
        var lifecycle = new PersonalYouTubeLifecycle(root, null!, null); lifecycle.DeleteStaging(owner.OwnerUserId, owner.CollectionId, owner.GenerationId); Check("G5 remaining staging is removed by the next cleanup", !Staged());
    }

    // ---- Jobs
    {
        var dir = Path.Combine(root, "jobs-root"); var profiles = new PersonalYouTubeStore(dir); var a = Owner(profiles, c0); var b = Owner(profiles, c0); var stuck = new TaskCompletionSource(); var started = new TaskCompletionSource(); var runs = new ConcurrentQueue<long>();
        PersonalYouTubeInitialRefresh.Result Done(PersonalYouTubeStore.Prepared s) => new(new(9, Guid.NewGuid()), new[] { new PersonalYouTubeNativeBindings.NativeItem(10, Guid.NewGuid()) }, s.Revision);
        using var jobs = new PersonalYouTubeJobs(dir, async (s, progress, token) => { runs.Enqueue(s.Revision); if(s.OwnerUserId == a.OwnerUserId && s.Revision == 1) { started.TrySetResult(); await stuck.Task; } return Done(s); });
        jobs.Notify(a.OwnerUserId); await started.Task;
        var revision = 1L; for(var i = 0; i < 500; i++) { if(i % 100 == 0) revision = profiles.Save(a.OwnerUserId, revision, a.Channels, null, false).Revision; jobs.Notify(a.OwnerUserId); }
        jobs.Notify(b.OwnerUserId); for(var i = 0; i < 100 && jobs.Read(b.OwnerUserId).State != "Ready"; i++) await Task.Delay(20);
        var owners = (System.Collections.IDictionary)typeof(PersonalYouTubeJobs).GetField("_owners", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(jobs)!;
        Check("G6 500 saves behind a stuck job keep one waiting job; B completes", owners.Count == 1 && jobs.Read(a.OwnerUserId).State == "Queued" && jobs.Read(b.OwnerUserId).State == "Ready");
        stuck.SetResult(); await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check("G6 only the newest save runs afterwards and the owner entries are released", runs.Count == 3 && jobs.Read(a.OwnerUserId).ProfileRevision == revision && jobs.Read(a.OwnerUserId).State == "Ready" && owners.Count == 0, new { Runs = runs.Count });
        var everyone = Enumerable.Range(0, 1000).Select(_ => Owner(profiles, c0).OwnerUserId).ToArray(); var watch = Stopwatch.StartNew(); var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        foreach(var id in everyone) jobs.Notify(id); await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(120));
        Check("G6 1000 owners complete and leave no job state in memory", owners.Count == 0 && everyone.All(id => jobs.Read(id).State == "Ready"), new { watch.ElapsedMilliseconds, CpuMs = (int)(Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds });
        var statusFile = Path.Combine(dir, "jobs", b.OwnerUserId.ToString("N") + ".json"); File.Delete(statusFile); Directory.CreateDirectory(statusFile);
        jobs.Notify(b.OwnerUserId); await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10)); Check("G5 unwritable status is still shown to its owner", jobs.Read(b.OwnerUserId).State == "Ready"); Directory.Delete(statusFile);
    }
    complete = true;
}
catch(Exception error) { failed = error.GetType().Name + ": " + error.Message; Console.WriteLine(error); }
finally
{
    foreach(var id in tracked.Where(Alive)) try { using var p = Process.GetProcessById(id); p.Kill(true); p.WaitForExit(5000); } catch(Exception) { }
    if(!Path.GetFileName(root).StartsWith("youtube-g-closure-")) throw new Exception("Unsafe cleanup");
    for(var i = 0; i < 20 && Directory.Exists(root); i++) try { Directory.Delete(root, true); } catch(IOException) { Thread.Sleep(250); }
    File.WriteAllText(evidence, JsonSerializer.Serialize(new { Complete = complete, Failure = failed, Runtime = Environment.Version.ToString(), Platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        ProductionDLLSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PersonalYouTubeStore).Assembly.Location))), RealFfmpeg = ffmpeg != null, RealYtDlp = ytdlp != null,
        Observations = rows, Cleanup = new { FixtureRemoved = !Directory.Exists(root), AllTrackedProcessesExited = !tracked.Any(Alive) } }, new JsonSerializerOptions { WriteIndented = true }));
}
return complete ? 0 : 1;

sealed class Nothing : IDisposable { public void Dispose() { } }
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> execute) : HttpMessageHandler
{ protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => execute(request, token); }
sealed class StalledStream : Stream
{
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void Flush() { } public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) { await Task.Delay(Timeout.Infinite, token); return 0; }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
