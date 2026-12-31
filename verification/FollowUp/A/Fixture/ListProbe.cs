using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpA/ListProbe", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class ListProbe : IReturn<object>
{
    public bool HoldWriter { get; set; }
    public string Section { get; set; } = "";
    public string PrivateId { get; set; } = "";
    public string PublicId { get; set; } = "";
}

public sealed partial class FixtureService
{
    private sealed class Samples : IObserver<KeyValuePair<string,object?>>
    {
        internal readonly ConcurrentQueue<object> Values = new();
        public void OnNext(KeyValuePair<string,object?> item)
        {
            if (item.Key == "List" && item.Value != null && Values.Count < 2048) Values.Enqueue(item.Value);
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }

    private static readonly Samples Observer = new();
    private static IDisposable? Subscription;
    private static readonly ConcurrentDictionary<string,BaseItemDto[]> Sections = new();
    private static readonly ConcurrentQueue<string> Requests = new();

    public object Post(ListProbe request)
    {
        if (!OperatingSystem.IsLinux() || _paths.DataPath != "/config/data" ||
            !File.Exists("/config/data/followup-b-software-only.fixture"))
            throw new InvalidOperationException("Isolated A server required.");
        lock (Observer)
        {
            var listener = (DiagnosticListener)Production("PersonalYouTubeItemListGate")
                .GetField("Timings", Any)!.GetValue(null)!;
            Subscription ??= listener.Subscribe(Observer);
            if (request.HoldWriter)
            {
                // Model a native write longer than a single 250 ms reader wait.
                var writer = (IDisposable)Production("PersonalYouTubeNativeSourceBarrier")
                    .GetMethod("Begin", Any)!.Invoke(null, new object[] { true })!;
                _ = Task.Delay(1500).ContinueWith(_ => writer.Dispose(), TaskScheduler.Default);
            }
            if (!string.IsNullOrEmpty(request.Section))
            {
                if (Sections.IsEmpty) InstallPages();
                Sections[request.Section] = Enumerable.Range(0, 156).Select(index =>
                    index is 4 or 57 or 120 ? new BaseItemDto { Id = request.PrivateId, Name = "A restricted", Type = "Video" }
                    : new BaseItemDto { Id = index == 0 ? request.PublicId : (-600000 - index).ToString(),
                        Name = "A sample " + index.ToString("D3"), Type = "Movie" }).ToArray();
            }
            var rows = new List<object>();
            while (Observer.Values.TryDequeue(out var row)) rows.Add(row);
            var pages = new List<string>();
            while (Requests.TryDequeue(out var page)) pages.Add(page);
            return new { Rows = rows, Pages = pages };
        }
    }

    private static void InstallPages()
    {
        var api = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.Api");
        var service = api.GetType("Emby.Api.UserLibrary.ContentService", true)!;
        var dto = api.GetType("Emby.Api.UserLibrary.GetSectionItems", true)!;
        var handler = service.GetMethod("Get", new[] { dto })!;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
        var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
        var method = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
        var prefix = Activator.CreateInstance(method, typeof(FixtureService).GetMethod(nameof(ServePage), Any)!)!;
        harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
            .Invoke(Activator.CreateInstance(harmony, "fixture.a.pages"), new object?[] { handler, prefix, null, null, null });
    }

    private static bool ServePage(object __0, ref object __result)
    {
        var id = Get(__0, "SectionId") as string ?? Get(__0, "Id") as string;
        if (id == null || !Sections.TryGetValue(id, out var all)) return true;
        var start = Convert.ToInt32(Get(__0, "StartIndex") ?? 0);
        var limit = Convert.ToInt32(Get(__0, "Limit") ?? 50);
        Requests.Enqueue($"{start}+{limit}");
        __result = new QueryResult<BaseItemDto> {
            Items = all.Skip(start).Take(limit).ToArray(), TotalRecordCount = all.Length
        };
        return false;
    }
}
