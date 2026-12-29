using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/InventoryLoad", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class InventoryLoad : IReturn<object>
{
    public long SourceId { get; set; }
    public int People { get; set; }
    public bool Stop { get; set; }
}

public sealed partial class FixtureService
{
    private static Task? InventoryWork;
    private static volatile bool StopInventoryWork;
    private static int InventoryPeople;
    private static int InventoryWrites;

    public object Get(InventoryLoad request) => new {
        Running = InventoryWork?.IsCompleted == false,
        Error = InventoryWork?.Exception?.GetBaseException().GetType().Name,
        People = InventoryPeople, Writes = InventoryWrites,
        Barrier = Production("PersonalYouTubeNativeSourceBarrier").GetMethod("Snapshot", Any)!.Invoke(null, null)
    };

    public object Post(InventoryLoad request)
    {
        if (request.Stop)
        {
            StopInventoryWork = true;
            return Get(request);
        }
        var video = _library.GetItemById(request.SourceId) as Video;
        if (video?.Path != "/config/d-native-media/a/PrivateNativeVideo_a_client.mp4"
            || !File.Exists(Path.Combine(_paths.DataPath, "followup-b-software-only.fixture"))
            || request.People is < 0 or > 65000 || InventoryWork?.IsCompleted == false)
            throw new ArgumentException("Isolated public media only.");
        StopInventoryWork = false;
        InventoryWork = Task.Run(() =>
        {
            if (request.People > 0)
            {
                var parent = video.Parent;
                var root = _library.GetCollectionFolders(video).Single();
                var sources = new List<BaseItem>();
                for (var offset = 0; offset < request.People; offset += 1000)
                {
                    var source = new Video {
                        Id = Guid.NewGuid(), Name = "Inventory public " + offset,
                        Parent = parent, ParentId = parent.InternalId,
                        Path = Path.Combine(Path.GetDirectoryName(video.Path)!, $"Inventory{offset}.mp4")
                    };
                    File.Copy(video.Path, source.Path);
                    sources.Add(source);
                }
                _library.GetType().GetMethods().Single(m => m.Name == "CreateItems" && m.GetParameters().Length == 6)
                    .Invoke(_library, new object?[] { sources, parent, new MetadataRefreshOptions(_files),
                        new BaseItem[] { root }, true, CancellationToken.None });
                foreach (var source in sources)
                {
                    var count = Math.Min(1000, request.People - InventoryPeople);
                    var people = Enumerable.Range(InventoryPeople, count)
                        .Select(i => new PersonInfo { Name = $"InventoryPerson{i:D6}", Type = PersonType.Actor }).ToList();
                    _library.UpdatePeople(source, people, false);
                    InventoryPeople += _library.GetItemPeople(source).Count(p => p.Name.StartsWith("InventoryPerson", StringComparison.Ordinal));
                }
                return;
            }
            var until = Environment.TickCount64 + 25000;
            while (!StopInventoryWork && Environment.TickCount64 < until)
            {
                _library.UpdateItem(video, video.Parent, ItemUpdateType.MetadataEdit, null);
                Interlocked.Increment(ref InventoryWrites);
                Thread.Sleep(40);
            }
        });
        return Get(request);
    }
}
