using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Dto;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;
using NativeItem = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;

namespace Emby.YouTubePlugin;

// Emby playlists can acquire private members through native library updates.
// Classify both playlist and container aliases before resolving listing access.
internal sealed partial class PersonalYouTubeNativeAccess
{
    internal bool IsNativePlaylistOwner(BaseItem playlist,User user)
    {
        if(playlist is not Playlist || user.InternalId<=0) return false;
        var repository=(IItemRepository)_library.GetType().GetProperty("ItemRepository")!.GetValue(_library)!;
        return repository.GetUserItemShares(new UserItemShareQuery { ItemIds=new[]{playlist.InternalId} },CancellationToken.None)
            .Any(share=>share.ItemId==playlist.InternalId && share.UserId==user.InternalId && share.ShareLevel==(UserItemShareLevel)10000);
    }
    private BaseItem[] PlaylistSources(BaseItem item) => PersonalYouTubeItemListGate.NativeScan(_library,
        new InternalItemsQuery { Recursive=true, ListIds=new[]{item.InternalId}, EnableTotalRecordCount=false });
    private bool PlaylistDirectory(BaseItem item)
    {
        if(item is not Folder || item is CollectionFolder || string.IsNullOrEmpty(item.Path)) return false;
        var data=Path.GetDirectoryName(_directory)!;
        var path=Path.GetFullPath(item.Path);
        var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        return new[]{"userplaylists","playlists"}.Any(name=>path.StartsWith(Path.Combine(data,name)+Path.DirectorySeparatorChar,comparison));
    }
    private BaseItem[] ChildPlaylists(BaseItem item) => PersonalYouTubeItemListGate.NativeScan(_library,
        new InternalItemsQuery { ParentIds=new[]{item.InternalId}, IncludeItemTypes=new[]{"Playlist"}, Recursive=false });
    private NativeItem[] PlaylistAliases(BaseItem playlist)
    {
        var aliases=new List<NativeItem>{new(playlist.InternalId,playlist.Id)};
        var parent=_library.GetItemById(playlist.ParentId);
        if(parent!=null && PlaylistDirectory(parent) && SameSourcePath(parent.Path,Path.GetDirectoryName(playlist.Path)))
            aliases.Add(new(parent.InternalId,parent.Id));
        return aliases.ToArray();
    }
    private NativeItem[] SourceIdentities(BaseItem source)
    {
        var found=new Dictionary<long,BaseItem>{{source.InternalId,source}};
        foreach(var root in _library.GetCollectionFolders(source)) found.TryAdd(root.InternalId,root);
        var current=source;var visited=new HashSet<long>{source.InternalId};
        while(current.ParentId!=0)
        {
            if(!visited.Add(current.ParentId) || visited.Count>513) throw new InvalidDataException("Invalid playlist source ancestry.");
            current=_library.GetItemById(current.ParentId)??throw new InvalidDataException("Missing playlist source ancestor.");
            found.TryAdd(current.InternalId,current);
        }
        return found.Values.Select(item=>new NativeItem(item.InternalId,item.Id)).ToArray();
    }
    internal readonly record struct PlaylistScan(int Total, int Detailed, int Unstable, long WaitMs);
    private enum BatchStatus { Ordinary, Mixed, Unstable }

    internal PlaylistScan ClassifyNativePlaylists(User? user, CancellationToken token)
        => PersonalYouTubeItemListGate.NativeRead(() => ClassifyNativePlaylistsCore(user, token));

    private PlaylistScan ClassifyNativePlaylistsCore(User? user, CancellationToken token)
    {
        var detailed = 0;
        var unstable = 0;
        long waitMs = 0;
        var playlists=PersonalYouTubeItemListGate.NativeScan(_library,new InternalItemsQuery {
            Recursive=true, IncludeItemTypes=new[]{"Playlist"}, EnableTotalRecordCount=false });
        foreach (var batch in playlists.Chunk(128))
            ClassifyBatch(batch);
        return new(playlists.Length, detailed, unstable, waitMs);

        void ClassifyBatch(BaseItem[] batch)
        {
            token.ThrowIfCancellationRequested();
            var status = batch.Length == 1 ? BatchStatus.Mixed : CheckPlaylistBatch(batch, token, ref waitMs);
            if (status == BatchStatus.Ordinary) return;
            // Only split a mixed group. A moving inventory would otherwise
            // keep invalidating the same work at every level of the split.
            if (status == BatchStatus.Mixed && batch.Length > 8)
            {
                var split = batch.Length / 2;
                ClassifyBatch(batch[..split]);
                ClassifyBatch(batch[split..]);
                return;
            }
            if (status == BatchStatus.Unstable) unstable += batch.Length;
            detailed += batch.Length;
            foreach (var playlist in batch)
            {
                token.ThrowIfCancellationRequested();
                ClassifyNativePlaylist(playlist, user, new HashSet<long>());
            }
        }
    }

    // A union of members can prove absence of private sources. It cannot
    // attribute them or grant access. Nested lists, known aliases and any
    // ambiguous result still need the original per-list classification.
    private BatchStatus CheckPlaylistBatch(BaseItem[] batch, CancellationToken token, ref long waitMs)
    {
        var stamp = PersonalYouTubeSourceAuthorityStamp.Read(_directory, null);
        var snapshot = _journal.ReadSnapshot();

        // Join a completed revision between writes. Never hold this lease
        // while reading the journal, acquiring an owner or registering playlist aliases.
        // Queued writers have priority between batches.
        IDisposable? reader;
        long revision;
        // A channel refresh can outlast a 250 ms reader turn. Retry admission
        // instead of expanding one busy batch into 128 individual scans. Share
        // a five-second wait budget across the request. Even after it runs
        // out, give each later batch its original single reader turn.
        var started = Environment.TickCount64;
        var deadline = started + Math.Max(250, 5000 - waitMs);
        try
        {
            do
            {
                reader = PersonalYouTubeNativeSourceBarrier.TryEnterNextRead(deadline, token, out revision);
            } while (reader == null && Environment.TickCount64 < deadline);
        }
        catch (IOException) { return BatchStatus.Unstable; }
        finally { waitMs += Environment.TickCount64 - started; }
        if (reader == null) return BatchStatus.Unstable;
        using var lease = reader;
        bool Classified(BaseItem item) => item.InternalId <= 0 || item.Id == Guid.Empty
            || snapshot.Classifications.Contains(new NativeItem(item.InternalId, item.Id));
        if (batch.Any(p => p is not Playlist || Classified(p))) return BatchStatus.Mixed;

        // Each user playlist can have its own directory alias. Check both
        // identities of every parent without opening one query per folder.
        // A classified parent is sufficient to require the exact alias walk.
        var parentIds = batch.Select(p => p.ParentId).Where(id => id != 0).ToHashSet();
        if (parentIds.Count > 0)
        {
            var parents = PersonalYouTubeItemListGate.NativeScan(_library, new InternalItemsQuery {
                Recursive = true, ItemIds = parentIds.ToArray(), GroupByPresentationUniqueKey = false,
                EnableTotalRecordCount = false
            });
            if (parents.Any(Classified) || !parentIds.SetEquals(parents.Select(p => p.InternalId))) return BatchStatus.Mixed;
        }

        // No user filter, page limit or presentation grouping: distinct
        // versions of the same video can have different privacy origins.
        var members = PersonalYouTubeItemListGate.NativeScan(_library, new InternalItemsQuery {
            Recursive = true, ListIds = batch.Select(p => p.InternalId).ToArray(),
            GroupByPresentationUniqueKey = false, EnableTotalRecordCount = false
        });
        if (members.Length == 0) return BatchStatus.Mixed;
        var folders = FolderLocations(_library.GetVirtualFolders());
        // Sibling videos frequently share their entire ancestry. Reuse only
        // parent lookups within this reader lease, never playlist membership.
        var ancestors = new Dictionary<long, BaseItem?>();
        BaseItem? Parent(long id) => ancestors.TryGetValue(id, out var item)
            ? item : ancestors[id] = _library.GetItemById(id);
        foreach (var source in members)
        {
            token.ThrowIfCancellationRequested();
            if (source is Playlist || DecideOrdinaryItem(source, null, Parent, folders, snapshot)
                != Access.Unknown) return BatchStatus.Mixed;
        }
        return stamp == PersonalYouTubeSourceAuthorityStamp.Read(_directory, null)
            && PersonalYouTubeNativeSourceBarrier.IsCurrent(revision)
            ? BatchStatus.Ordinary : BatchStatus.Unstable;
    }

    private void ClassifyNativePlaylist(BaseItem playlist, User? user, HashSet<long> visiting)
    {
        if(!visiting.Add(playlist.InternalId) || visiting.Count>512) throw new InvalidDataException("Cyclic playlist sources.");
        try
        {
            var aliases=PlaylistAliases(playlist);
            var ledger=new PersonalYouTubeNativeBindings(_directory);
            var members=PlaylistSources(playlist);
            foreach(var nested in members.OfType<Playlist>()) ClassifyNativePlaylist(nested,user,visiting);
            var snapshot=_journal.ReadSnapshot();
            var origins=snapshot.Classifications.Origins(aliases).ToDictionary(scope=>scope.Generation);
            foreach(var source in members)
            {
                foreach(var origin in snapshot.Classifications.Origins(SourceIdentities(source))) origins[origin.Generation]=origin;
                if(DecideOrdinaryItem(source,null)==Access.Denied && snapshot.Classifications.Origins(SourceIdentities(source)).Length==0)
                    throw new InvalidDataException("Private playlist source has no recoverable classification origin.");
            }
            if(origins.Count==0) return;
            foreach(var origin in origins.Values)
                if(aliases.Any(alias=>!snapshot.Classifications.Origins(new[]{alias}).Any(known=>known.Generation==origin.Generation)))
                    new PersonalYouTubePrivateScopes(_directory).Remember(new(origin.Owner,origin.Collection,origin.Generation,0,0,Array.Empty<string>(),null),aliases:aliases);
            var missing=aliases.Where(alias=>ledger.Find(alias.InternalId.ToString())==null).ToArray();
            if(missing.Length==0) return;
            // Classification never grants. Only the actual native owner with
            // one matching live generation and all currently permitted sources
            // may acquire a derived binding. Mixed historic origins stay denied.
            if(user==null || user.Policy.IsDisabled || origins.Count!=1 || members.Any(source=>DecideItem(source,user)==Access.Denied)) return;
            var only=origins.Values.Single();
            if(only.Owner!=user.Id) return;
            PersonalYouTubeStore.Prepared prepared;
            try
            {
                prepared=new PersonalYouTubeStore(_directory).Prepare(user.Id);
                if(prepared.CollectionId!=only.Collection || prepared.GenerationId!=only.Generation) return;
                if(!IsNativePlaylistOwner(playlist,user)) return;
            }
            catch(Exception) { return; }
            if(missing.Length>0 && !ledger.RegisterDerived(prepared,missing)) throw new InvalidDataException("Playlist generation changed.");
        }
        finally { visiting.Remove(playlist.InternalId); }
    }
    private void ClassifyPlaylistReference(BaseItem item,User? user)
    {
        if(item is Playlist) ClassifyNativePlaylist(item,user,new HashSet<long>());
        else if(PlaylistDirectory(item)) foreach(var playlist in ChildPlaylists(item)) ClassifyNativePlaylist(playlist,user,new HashSet<long>());
    }
    internal bool CanRemoveQuarantinedPlaylist(string reference,User? user)
    {
        if(user==null || user.Policy.IsDisabled || Resolve(reference) is not Playlist playlist) return false;
        // An existing generation binding always retains its normal revocation
        // rules. This cleanup exception grants no read access or media access.
        if(new PersonalYouTubeNativeBindings(_directory).Find(playlist.InternalId.ToString())!=null) return false;
        if(!_journal.ReadSnapshot().Classifications.Contains(new(playlist.InternalId,playlist.Id))) return false;
        try { return IsNativePlaylistOwner(playlist,user); }
        catch(Exception) { return false; }
    }
}
