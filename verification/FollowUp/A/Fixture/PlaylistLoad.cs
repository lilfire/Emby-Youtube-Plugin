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
    public bool ProbeMembership { get; set; }
    public Guid MarkForOwner { get; set; }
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
                Path = Path.Combine(Path.GetDirectoryName(source.Path)!, $"List bench {n}.m3u")
            }).ToList();
            BaseItem[] MembersFor(int index) => Enumerable.Range(0, index < 851 ? 3 : 2)
                .Select(i => sources[(index * 3 + i) % 248]).ToArray();
            // Emby reconciles missing playlist files on the first real HTTP
            // creation. Preserve the synthetic rows through that refresh.
            for (var i = 0; i < lists.Count; i++)
            {
                using var stream = new FileStream(lists[i].Path, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream);
                writer.WriteLine("#EXTM3U");
                foreach (var item in MembersFor(first + i)) writer.WriteLine(item.Path);
            }
            create.Invoke(_library, new object?[] { lists, parent, new MetadataRefreshOptions(_files),
                new BaseItem[] { root }, true, CancellationToken.None });
            foreach (var entry in lists)
            {
                var members = MembersFor(first++).Select(item => new ListItem { ListItemId = item.InternalId }).ToArray();
                add.Invoke(repository, new object[] { entry, members, false });
            }
        }
        var rows = Lists();
        long[] Members(long[] ids) => _library.GetItemList(new InternalItemsQuery {
            Recursive = true, ListIds = ids, EnableTotalRecordCount = false, GroupByPresentationUniqueKey = false
        }).Select(i => i.InternalId).ToArray();
        if (request.Count > 0) return new { Count = rows.Length };

        if (request.ProbeMembership)
        {
            // A cache keyed by the general inventory revision would need
            // this native membership-only write to change the revision.
            var playlist = rows.Single(p => p.Name == "List bench p0001x");
            var ids = new[] { playlist.InternalId };
            var existing = Members(ids);
            var targetId = sources[0].InternalId;
            if (existing.Length != 3 || existing.Contains(targetId))
                throw new InvalidOperationException("Expected a fresh synthetic playlist.");
            var barrier = Production("PersonalYouTubeNativeSourceBarrier").GetMethod("Snapshot", Any)!;
            object Inspect() => barrier.Invoke(null, null)!;
            var path = Path.Combine(_paths.DataPath, "userplaylists",
                "List bench p0001x [playlist]", "List bench p0001x.m3u");
            if (playlist.Path != path || !File.Exists(path) ||
                Path.GetDirectoryName(sources[0].Path) != Path.GetDirectoryName(source.Path))
                throw new ArgumentException("Expected native synthetic M3U.");
            var before = Inspect();
            add.Invoke(repository, new object[] { playlist, new[] { new ListItem { ListItemId = targetId } }, false });
            var after = Inspect();
            var updated = Members(ids);
            // Keep the native file in sync after sampling the DB-only
            // operation. Otherwise a later import can remove the new row.
            File.AppendAllText(path, Environment.NewLine + sources[0].Path + Environment.NewLine);
            return new { Before = existing.Length, After = updated.Length,
                Added = updated.ToHashSet().SetEquals(existing.Append(targetId)),
                Installed = (bool)Get(before, "Installed")! && (bool)Get(after, "Installed")!,
                VersionChanged = (long)Get(before, "Version")! != (long)Get(after, "Version")! };
        }
        var observed = rows.ToDictionary(p => p.InternalId, p => Members(new[] { p.InternalId }));
        var groupMatches = observed.Keys.Chunk(128).All(ids =>
            ids.SelectMany(id => observed[id]).ToHashSet().SetEquals(Members(ids)));
        var scopes = Create(Production("PersonalYouTubePrivateScopes"), Personal);
        // Simulate a previously private identity discovered after importing
        // the lists. The synthetic source itself has no owner binding.
        var target = sources[0];
        if (request.MarkForOwner != Guid.Empty)
        {
            if (_users.GetUserById(request.MarkForOwner)?.Name != "native-privacy-fixture-a")
                throw new ArgumentException("Synthetic owner required.");
            var prepared = Call(Create(Production("PersonalYouTubeStore"), Personal), "Prepare", request.MarkForOwner)!;
            var native = Production("PersonalYouTubeNativeBindings").GetNestedType("NativeItem", Any)!;
            var aliases = Array.CreateInstance(native, 1);
            aliases.SetValue(Create(native, target.InternalId, target.Id), 0);
            Call(scopes, "Remember", prepared, null, aliases);
        }
        var known = ((long[])Get(Call(scopes, "ReadComplete"), "Numbers")!).ToHashSet();
        var affected = observed.Where(pair => pair.Value.Contains(target.InternalId)).Select(pair => pair.Key).ToArray();
        return new { Count = rows.Length, Links = observed.Values.Sum(ids => ids.Length),
            UniqueSources = observed.Values.SelectMany(ids => ids).Distinct().Count(), GroupMatches = groupMatches,
            Affected = affected.Length, Classified = affected.Count(known.Contains), TotalClassified = observed.Keys.Count(known.Contains),
            MemberClassified = known.Contains(target.InternalId) };
    }
}
