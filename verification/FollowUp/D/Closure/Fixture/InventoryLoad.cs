using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Channels;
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
    public int ChannelStage { get; set; }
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
        if (request.ChannelStage != 0) return SeedChannelStage(video, request.ChannelStage);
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

    // Use the real native folder and video persistence path without Google.
    private static readonly Dictionary<string, BaseItem> ChannelItems = new();
    private object SeedChannelStage(Video source, int stage)
    {
        var root = _library.GetCollectionFolders(source).Single();
        var create = _library.GetType().GetMethods().Single(m => m.Name == "CreateItems" && m.GetParameters().Length == 6);
        void Add(string name, BaseItem parent, string? externalId = null)
        {
            BaseItem item = externalId == null ? new Video() : new Folder();
            item.Id = Guid.NewGuid();
            item.Name = name;
            item.Parent = (Folder)parent;
            item.ParentId = parent.InternalId;
            item.Path = Path.Combine(parent == source.Parent ? Path.GetDirectoryName(source.Path)! : parent.Path,
                name + (externalId == null ? ".mp4" : ""));
            if (externalId == null) File.Copy(source.Path, item.Path);
            else
            {
                Directory.CreateDirectory(item.Path);
                item.ExternalId = externalId;
                item.SetProviderId("YouTubeChannel", "youtube_channel_10");
            }
            create.Invoke(_library, new object?[] { new List<BaseItem> { item }, parent,
                new MetadataRefreshOptions(_files), new BaseItem[] { root }, true, CancellationToken.None });
            ChannelItems.Add(name, item);
        }
        switch (stage)
        {
            case 1:
                Add("ChannelTest", source.Parent, "playlist_x_fixture");
                Add("Direct", ChannelItems["ChannelTest"], "channel_x_direct");
                Add("Grouped", ChannelItems["ChannelTest"], "channel_x_grouped");
                Add("Videos", ChannelItems["Grouped"], "channelvideos_x_grouped");
                Add("Shorts", ChannelItems["Grouped"], "channelshorts_x_grouped");
                break;
            case 2: Add("DirectVideo", ChannelItems["Direct"]); break;
            case 3: Add("NestedVideo", ChannelItems["Videos"]); break;
            case 6:
                Add("ShortVideo", ChannelItems["Shorts"]);
                const string shortId = "ShortTest01";
                var mixed = ChannelItems["Direct"];
                var reel = new Video {
                    Id = Guid.NewGuid(), Name = "A short", ExternalId = "REEL_" + shortId,
                    Parent = (Folder)mixed, ParentId = mixed.InternalId,
                    Path = "https://www.youtube.com/watch?v=" + shortId,
                    RunTimeTicks = TimeSpan.FromSeconds(45).Ticks
                };
                reel.SetProviderId("YouTube", shortId);
                create.Invoke(_library, new object?[] { new List<BaseItem> { reel }, mixed,
                    new MetadataRefreshOptions(_files), new BaseItem[] { root }, true, CancellationToken.None });
                ChannelItems.Add("Reel", reel);
                break;
            case 4:
            case 5:
            case 7:
                // Legacy shared channel item, as persisted before the player
                // parameters were removed from newly created watch URLs.
                const string id = "JSharedTv01";
                var channel = stage == 4 ? source.Parent : _library.GetItemList(new InternalItemsQuery {
                    Recursive = true, IncludeItemTypes = new[] { "Channel" }
                }).OfType<Channel>().Single(c => c.Name == "YouTube");
                var parent = channel;
                if (stage is 5 or 7)
                {
                    parent = new Folder { Id = Guid.NewGuid(), Name = "Shared TV", Parent = channel,
                        ParentId = channel.InternalId, ExternalId = "channel_x_fixture" };
                    if (stage == 7) parent.SetProviderId("YouTubeChannel", "youtube_channel_10");
                    create.Invoke(_library, new object?[] { new List<BaseItem> { parent }, channel,
                        new MetadataRefreshOptions(_files), new BaseItem[] { channel }, true, CancellationToken.None });
                }
                Video legacy = stage == 7 ? new MediaBrowser.Controller.Entities.TV.Episode() : new Video();
                legacy.Id = Guid.NewGuid();
                legacy.Name = "Legacy shared TV";
                legacy.ExternalId = id;
                legacy.Parent = parent;
                legacy.ParentId = parent.InternalId;
                legacy.Path = "https://www.youtube.com/watch?v=" + id + "&playsinline=1&enablejsapi=1";
                legacy.RunTimeTicks = TimeSpan.FromMinutes(10).Ticks;
                legacy.SetProviderId("YouTube", id);
                if (stage == 7)
                    legacy.PremiereDate = legacy.DateCreated = new DateTimeOffset(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);
                if (stage == 5) legacy.AddStudio("Fixture YouTube studio");
                create.Invoke(_library, new object?[] { new List<BaseItem> { legacy }, parent,
                    new MetadataRefreshOptions(_files), new BaseItem[] { stage == 4 ? root : channel }, true, CancellationToken.None });
                return new { Id = legacy.InternalId.ToString(), Parent = parent.InternalId.ToString() };
            default: throw new ArgumentOutOfRangeException(nameof(stage));
        }
        return new { Ids = ChannelItems.ToDictionary(p => p.Key, p => p.Value.InternalId.ToString()) };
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
