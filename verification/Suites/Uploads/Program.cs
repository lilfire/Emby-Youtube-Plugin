using Emby.YouTubePlugin;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;

static void Check(bool passed, string label)
{
    if (!passed) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}

const string channel = "UCaaaaaaaaaaaaaaaaaaaaaa";
const string playlist = "UUaaaaaaaaaaaaaaaaaaaaaa";
var dir = Path.Combine(Path.GetTempPath(), "g-uploads-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    var store = new PersonalYouTubeStore(dir);
    QuotaTracker.Initialize(dir, () => new PluginConfiguration());
    var handler = new Catalog();
    using var client = new HttpClient(handler);
    var shared = typeof(YouTubeApi).GetField("Http", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
    typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shared, handler);

    async Task<string> Personal(string server, string? personal = null, CancellationToken token = default)
    {
        var id = Guid.NewGuid();
        store.Save(id, 0, new[] { channel }, personal, false);
        var catalog = new PersonalYouTubeCatalog(store, client) { ServerApiKey = () => server };
        try { await catalog.ReadPageAsync(store.Prepare(id), channel, null, token); return "OK"; }
        catch (PersonalYouTubeJobFailure ex) { return ex.Code; }
    }

    async Task<string> Public(string server)
    {
        try { await YouTubeApi.GetPlaylistSnapshotFreshAsync(server, playlist, 50, default); return "OK"; }
        catch (InvalidOperationException ex) when (ex.InnerException is PersonalYouTubeJobFailure error)
        { return error.Code; }
    }

    foreach (var status in new[] { 429, 503, 403 })
    {
        var key = "fixture-" + status;
        handler.Status = status;
        handler.Calls.Clear();
        var first = status == 503 ? Personal(key) : Public(key);
        await handler.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var others = new[] { Public(key), Personal(key), Personal("unused", key) };
        handler.Continue.SetResult();
        var results = await Task.WhenAll(others.Append(first)).WaitAsync(TimeSpan.FromSeconds(12));
        var calls = handler.Calls.ToArray();
        if (status == 403)
        {
            Check(calls.Length == 1 && results.All(r => r == "YouTubeQuotaExceeded"), "One daily rejection across public, server and owner callers");
            Check(await Public(key) == "YouTubeQuotaExceeded" && handler.Calls.Count == 1, "Daily exhaustion remains closed");
            Check(await Personal("other") == "OK", "Independent credential still serves requests");
        }
        else
        {
            Check(calls.Length == (status == 503 ? 8 : 7) && results.All(r => r == "OK"), status + " concurrent recovery");
            Check(calls.Skip(1).All(c => c.When >= handler.RetryAt), status + " no HTTP before Retry-After");
        }
        handler.Reset();
    }
    foreach (var status in new[] { 429, 503 })
    {
        var key = "persistent-" + status;
        handler.Status = status;
        handler.Persistent = true;
        var first = Personal("unused", key);
        await handler.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiting = Enumerable.Range(0, 5).Select(_ => Public(key)).ToArray();
        handler.Continue.SetResult();
        var results = await Task.WhenAll(waiting.Append(first)).WaitAsync(TimeSpan.FromSeconds(15));
        Check(results.All(r => r == "YouTubeUnavailable") && handler.Calls.Count == 3,
            status + " one retry sequence for six queued callers");
        handler.Persistent = false;
        Check(await Public(key) == "OK", status + " later scan recovers");
        handler.Reset();
    }
    handler.Status = 400;
    handler.Continue.SetResult();
    Check(await Personal("server", "rejected") == "YouTubeKeyRejected" &&
        handler.Calls.Single().Key == "rejected", "Rejected personal key never falls back");
    handler.Calls.Clear();
    handler.Status = 599;
    Check(await Public("long") == "YouTubeUnavailable" && await Personal("long") == "YouTubeUnavailable" &&
        handler.Calls.Count == 1, "Long Retry-After blocks subsequent attempts without parking workers");
    Check(QuotaTracker.NextResetUtc() > DateTimeOffset.UtcNow &&
        QuotaTracker.NextResetUtc() <= DateTimeOffset.UtcNow.AddHours(25), "Pacific quota reset bounded");
    var rejected = false;
    try { YouTubeUploadWatcher.ReadFeed(Encoding.UTF8.GetBytes("<!DOCTYPE feed [<!ENTITY x 'x'>]><feed>&x;</feed>")); }
    catch (System.Xml.XmlException) { rejected = true; }
    Check(rejected, "Feed DTD rejected");
}
finally { Directory.Delete(dir, true); }

sealed class Catalog : HttpMessageHandler
{
    internal int Status;
    internal bool Persistent;
    internal DateTimeOffset RetryAt;
    internal readonly ConcurrentQueue<(DateTimeOffset When, string Key)> Calls = new();
    internal TaskCompletionSource Arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Reset()
    {
        Calls.Clear();
        Arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Calls.Enqueue((DateTimeOffset.UtcNow, query["key"]!));
        if (Calls.Count == 1 || Persistent)
        {
            Arrived.TrySetResult();
            await Continue.Task.WaitAsync(token);
            var reason = Status switch { 403 => "quotaExceeded", 400 => "keyInvalid", _ => "backendError" };
            var response = new HttpResponseMessage((HttpStatusCode)(Status == 599 ? 503 : Status))
            {
                Content = new StringContent(JsonSerializer.Serialize(new { error = new { errors = new[] { new { reason } } } }))
            };
            if (Status == 429)
            {
                RetryAt = DateTimeOffset.UtcNow.AddSeconds(1);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            }
            if (Status is 503 or 599)
            {
                RetryAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (Status == 599 ? 300 : 2));
                response.Headers.RetryAfter = new RetryConditionHeaderValue(RetryAt);
            }
            return response;
        }
        object body = uri.AbsolutePath.EndsWith("/channels")
            ? new { items = new[] { new { id = query["id"], contentDetails = new { relatedPlaylists = new { uploads = "UUaaaaaaaaaaaaaaaaaaaaaa" } } } } }
            : new { items = Array.Empty<object>(), pageInfo = new { totalResults = 0 } };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
    }
}
