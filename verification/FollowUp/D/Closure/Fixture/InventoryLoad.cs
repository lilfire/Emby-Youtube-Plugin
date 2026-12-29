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
    public int Videos { get; set; }
    public int WriteIntervalMs { get; set; } = 40;
    public bool WriteImages { get; set; }
    public bool WriteFolder { get; set; }
    public bool LinkFixturePerson { get; set; }
    public bool? PausePersonReads { get; set; }
    public bool Stop { get; set; }
}

public sealed partial class FixtureService
{
    private static Task? InventoryWork;
    private static volatile bool StopInventoryWork;
    private static int InventoryPeople;
    private static int InventoryVideos;
    private static int InventoryWrites;
    private static readonly object PersonReadPatchGate = new();
    private static readonly ManualResetEventSlim ResumePersonReads = new(true);
    private static bool PersonReadPatchInstalled;
    private static int PausedPersonReads;

    public object Get(InventoryLoad request) => new {
        Running = InventoryWork?.IsCompleted == false,
        Error = InventoryWork?.Exception?.GetBaseException().GetType().Name,
        People = InventoryPeople, Videos = InventoryVideos, Writes = InventoryWrites,
        PersonReadBlocked = Volatile.Read(ref PausedPersonReads) > 0,
        Barrier = Production("PersonalYouTubeNativeSourceBarrier").GetMethod("Snapshot", Any)!.Invoke(null, null)
    };

    public object Post(InventoryLoad request)
    {
        if (request.Stop)
        {
            StopInventoryWork = true;
            return Get(request);
        }
        var isolated = File.Exists(Path.Combine(_paths.DataPath, "followup-b-software-only.fixture"));
        if (request.PausePersonReads.HasValue)
        {
            if (!isolated) throw new ArgumentException("Isolated fixture only.");
            if (request.PausePersonReads.Value)
            {
                InstallPersonReadPause();
                ResumePersonReads.Reset();
            }
            else ResumePersonReads.Set();
            return Get(request);
        }
        var video = _library.GetItemById(request.SourceId) as Video;
        if (request.LinkFixturePerson)
        {
            var media = Path.Combine(_paths.DataPath, "youtube-personal", "media") + Path.DirectorySeparatorChar;
            var person = Path.GetFileName(video?.Path) switch {
                "JHomeTestA1.mp4" => "JInventoryActorA",
                "JHomeTestB1.mp4" => "JInventoryActorB",
                _ => null
            };
            if (!isolated || video?.Path == null || person == null || !Path.GetFullPath(video.Path).StartsWith(media, StringComparison.Ordinal))
                throw new ArgumentException("Isolated published fixture only.");
            _library.UpdatePeople(video, new List<PersonInfo> { new() { Name = person, Type = PersonType.Actor } }, false);
            var link = _library.GetItemPeople(new InternalPeopleQuery {
                ItemIds = new[] { video.InternalId }, EnableIds = true, EnableGroupByName = false
            }).Single(row => row.Name == person);
            return new { Linked = link.Id > 0, PersonId = link.Id.ToString() };
        }
        if (video?.Path != "/config/d-native-media/a/PrivateNativeVideo_a_client.mp4"
            || !isolated
            || request.People is < 0 or > 65000 || request.Videos is < 0 or > 40000
            || request.WriteIntervalMs is < 20 or > 2000 || InventoryWork?.IsCompleted == false)
            throw new ArgumentException("Isolated public media only.");
        StopInventoryWork = false;
        InventoryWork = Task.Run(() =>
        {
            if (request.People > 0 || request.Videos > 0)
            {
                var parent = video.Parent;
                var root = _library.GetCollectionFolders(video).Single();
                var create = _library.GetType().GetMethods().Single(m => m.Name == "CreateItems" && m.GetParameters().Length == 6);
                var refresh = new MetadataRefreshOptions(_files);
                var count = Math.Max(request.Videos, (request.People + 999) / 1000);
                for (var offset = 0; offset < count && !StopInventoryWork; offset += 500)
                {
                    var sources = new List<BaseItem>();
                    foreach (var index in Enumerable.Range(offset, Math.Min(500, count - offset)))
                    {
                        var source = new Video {
                            Id = Guid.NewGuid(), Name = "Inventory public " + index,
                            Parent = parent, ParentId = parent.InternalId,
                            Path = Path.Combine(Path.GetDirectoryName(video.Path)!, $"Inventory{index:D6}.mp4")
                        };
                        File.Copy(video.Path, source.Path);
                        sources.Add(source);
                    }
                    create.Invoke(_library, new object?[] { sources, parent, refresh, new BaseItem[] { root }, true, CancellationToken.None });
                    InventoryVideos += sources.Count;
                    foreach (var source in sources.TakeWhile(_ => InventoryPeople < request.People))
                    {
                        var people = Enumerable.Range(InventoryPeople, Math.Min(1000, request.People - InventoryPeople))
                            .Select(i => new PersonInfo { Name = $"InventoryPerson{i:D6}", Type = PersonType.Actor }).ToList();
                        _library.UpdatePeople(source, people, false);
                        InventoryPeople += _library.GetItemPeople(source).Count(p => p.Name.StartsWith("InventoryPerson", StringComparison.Ordinal));
                    }
                }
                return;
            }
            Action write = () => _library.UpdateItem(video, video.Parent, ItemUpdateType.MetadataEdit, null);
            if (request.WriteFolder)
            {
                // Unlike a leaf edit, a folder update invalidates descendants.
                var folder = video.Parent;
                write = () => _library.UpdateItem(folder, folder.Parent, ItemUpdateType.MetadataEdit, null);
            }
            if (request.WriteImages)
            {
                var folder = _library.GetCollectionFolders(video).Single();
                var repository = _library.GetType().GetProperty("ItemRepository", Any)!.GetValue(_library)!;
                var saveImages = repository.GetType().GetMethod("SaveImages", Any)!;
                write = () => saveImages.Invoke(repository, new object[] { folder.InternalId, folder.ImageInfos });
            }
            var until = Environment.TickCount64 + 90000;
            while (!StopInventoryWork && Environment.TickCount64 < until)
            {
                write();
                Interlocked.Increment(ref InventoryWrites);
                Thread.Sleep(request.WriteIntervalMs);
            }
        });
        return Get(request);
    }

    private void InstallPersonReadPause()
    {
        lock (PersonReadPatchGate)
        {
            if (PersonReadPatchInstalled) return;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "0Harmony");
            var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
            var method = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
            var query = _library.GetType().GetMethod("GetItemPeople", new[] { typeof(InternalPeopleQuery) })!;
            var prefix = Activator.CreateInstance(method, typeof(FixtureService).GetMethod(nameof(BeforeInventoryPeople), Any)!)!;
            harmony.GetMethods().Single(value => value.Name == "Patch" && value.GetParameters().Length == 5)
                .Invoke(Activator.CreateInstance(harmony, "emby.youtube.fixture.inventory.people-delay"),
                        new object?[] { query, prefix, null, null, null });
            PersonReadPatchInstalled = true;
        }
    }

    private static void BeforeInventoryPeople(InternalPeopleQuery __0)
    {
        if (ResumePersonReads.IsSet || __0 is not { ItemIds.Length: > 0, EnableIds: true,
                EnableImages: false, EnableProviderIds: false, EnableGroupByName: false }) return;
        if (!new System.Diagnostics.StackTrace().GetFrames().Any(frame =>
                frame.GetMethod() is { Name: "CapturePersonSources", DeclaringType.FullName: "Emby.YouTubePlugin.PersonalYouTubeNativeAccess+SourceInventory" }))
            return;
        Interlocked.Increment(ref PausedPersonReads);
        try { ResumePersonReads.Wait(TimeSpan.FromSeconds(40)); }
        finally { Interlocked.Decrement(ref PausedPersonReads); }
    }
}
