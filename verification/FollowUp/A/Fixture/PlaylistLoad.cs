using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Services;
using MediaBrowser.Controller.Net;

namespace FollowUpBFixture;

[Route("/FollowUpA/PlaylistLoad", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class PlaylistLoad : IReturn<object>
{
    public long Source { get; set; }
    public int Count { get; set; }
}

public sealed partial class FixtureService
{
    // Exercise real Emby playlist storage in an isolated synthetic library.
    public object Post(PlaylistLoad request)
    {
        if (!OperatingSystem.IsLinux() || _paths.DataPath != "/config/data" ||
            !File.Exists("/config/data/followup-b-software-only.fixture") ||
            request.Count < 0 || request.Count > 100 ||
            _library.GetItemById(request.Source) is not Video source ||
            source.Path != "/config/d-native-media/a/PrivateNativeVideo_a_client.mp4")
            throw new ArgumentException("Isolated public fixture only.");
        var parent = source.Parent;
        var root = _library.GetCollectionFolders(source).Single();
        var create = _library.GetType().GetMethods().Single(m => m.Name == "CreateItems" && m.GetParameters().Length == 6);
        var repository = _library.GetType().GetProperty("ItemRepository")!.GetValue(_library)!;
        var add = repository.GetType().GetMethod("AddListItems", Any, null,
            new[] { typeof(BaseItem), typeof(ListItem[]), typeof(bool) }, null)!;
        var sources = _library.GetItemList(new InternalItemsQuery {
            Recursive = true, IncludeItemTypes = new[] { "Video" }, EnableTotalRecordCount = false
        }).Where(i => i.Name.StartsWith("Inventory public ", StringComparison.Ordinal) &&
            i.ParentId == source.ParentId).OrderBy(i => i.InternalId).ToArray();
        if (sources.Length < 248) throw new InvalidOperationException("Seed public fixture first.");
        Playlist[] Lists() => _library.GetItemList(new InternalItemsQuery {
            Recursive = true, IncludeItemTypes = new[] { "Playlist" }, EnableTotalRecordCount = false
        }).OfType<Playlist>().Where(p => p.Name.StartsWith("List bench ", StringComparison.Ordinal)).ToArray();
        var first = Lists().Length;
        if (first + request.Count > 1100) throw new InvalidOperationException("Fixture too large.");
        if (request.Count > 0)
        {
            var lists = Enumerable.Range(first, request.Count).Select(n => (BaseItem)new Playlist {
                Id = Guid.NewGuid(), Name = "List bench " + n, Parent = parent, ParentId = parent.InternalId,
                Path = Path.Combine(Path.GetDirectoryName(source.Path)!, $"ListBench{n}.m3u")
            }).ToList();
            create.Invoke(_library, new object?[] { lists, parent, new MetadataRefreshOptions(_files),
                new BaseItem[] { root }, true, CancellationToken.None });
            foreach (var entry in lists)
            {
                var index = first++;
                var members = Enumerable.Range(0, index < 851 ? 3 : 2)
                    .Select(i => new ListItem { ListItemId = sources[(index * 3 + i) % 248].InternalId }).ToArray();
                add.Invoke(repository, new object[] { entry, members, false });
            }
        }
        var rows = Lists();
        long[] Members(long[] ids) => _library.GetItemList(new InternalItemsQuery {
            Recursive = true, ListIds = ids, EnableTotalRecordCount = false, GroupByPresentationUniqueKey = false
        }).Select(i => i.InternalId).ToArray();
        var observed = rows.Length > 0 && request.Count == 0
            ? rows.SelectMany(p => Members(new[] { p.InternalId })).ToArray() : Array.Empty<long>();
        var batched = observed.Length == 0 ? Array.Empty<long>() :
            rows.Select(p => p.InternalId).Chunk(128).SelectMany(Members).ToArray();
        return new { Count = rows.Length, Links = observed.Length, UniqueSources = observed.Distinct().Count(),
            GroupMatches = observed.ToHashSet().SetEquals(batched) };
    }
}
