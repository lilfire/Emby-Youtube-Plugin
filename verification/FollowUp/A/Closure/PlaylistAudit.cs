using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using System.Reflection;
using HarmonyLib;

namespace PersonalChannelsFixture;

[Route("/PersonalChannelsFixture/PlaylistState", "GET")]
[Authenticated(Roles="Admin")]
public sealed class PlaylistState : IReturn<object> { public long Id {get;set;} }

[Route("/PersonalChannelsFixture/PlaylistCommitSwap", "POST")]
[Authenticated(Roles="Admin")]
public sealed class PlaylistCommitSwap : IReturn<object> { public long Source {get;set;} public bool Clear {get;set;} }
[Route("/PersonalChannelsFixture/PlaylistGateStatus", "GET")]
[Authenticated(Roles="Admin")]
public sealed class PlaylistGateStatus : IReturn<object> { }
[Route("/PersonalChannelsFixture/PlaylistCleanup", "POST")]
[Authenticated(Roles="Admin")]
public sealed class PlaylistCleanup : IReturn<object> { public string OwnerUserId {get;set;}=""; }

// Fixture-only substitution of an expanded source just before the production
// commit guard. This never enters the shipped plugin.
public sealed partial class FixtureService
{
    private static long _playlistSwap;
    private static int _playlistSwapped;
    private static string _nativePlaylistFailure = "";
    public async Task<object> Post(PlaylistCleanup request)
    {
        var user=_users.GetUserById(request.OwnerUserId);
        if(user?.Name is not ("native-privacy-fixture-a" or "native-privacy-fixture-b")) throw new ArgumentException("Synthetic owners only");
        var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");
        var t=asm.GetType("Emby.YouTubePlugin.PersonalYouTubeLifecycle",true)!;
        var flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var directory=Path.Combine(Path.GetDirectoryName(FixturePlugin.StatePath)!,"youtube-personal");
        var lifecycle=Activator.CreateInstance(t,flags,null,new object[]{directory,_library,_users},null)!;
        await ((Task)t.GetMethod("CleanupAsync",flags)!.Invoke(lifecycle,new object[]{user.Id,CancellationToken.None})!).ConfigureAwait(false);
        return new { Completed=true };
    }
    public object Get(PlaylistGateStatus request)
    {
        var method=typeof(Folder).GetMethod("AddChild",new[]{typeof(BaseItem),typeof(BaseItem[])})!;
        var observer=new Harmony("isolated-playlist-error-observer");
        if(Harmony.GetPatchInfo(method)?.Finalizers.Any(p=>p.owner=="isolated-playlist-error-observer")!=true)
            observer.Patch(method,finalizer:new HarmonyMethod(typeof(FixtureService),nameof(ObservePlaylistError)));
        var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");
        var t=asm.GetType("Emby.YouTubePlugin.PersonalYouTubePlaylistGate");
        if(t==null)return new { LastFailure="NoPlaylistGate", NativeFailure=_nativePlaylistFailure };
        var lists=asm.GetType("Emby.YouTubePlugin.PersonalYouTubeItemListGate",true)!;
        var barrier=asm.GetType("Emby.YouTubePlugin.PersonalYouTubeNativeSourceBarrier",true)!;
        return new { LastFailure=t.GetProperty("LastFailure",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null), NativeFailure=_nativePlaylistFailure,
            Lists=lists.GetProperty("LastDiagnostic",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null),
            SourceFailure=lists.GetProperty("LastSourceFailure",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null),
            Barrier=barrier.GetMethod("Snapshot",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null) };
    }
    public static Exception? ObservePlaylistError(Exception? __exception, BaseItem __0, Folder __instance)
    {
        if(__exception!=null) _nativePlaylistFailure=__exception+"\nChild="+__0.GetType().Name+" "+__0.InternalId+" Parent="+__0.ParentId+" ActualParent="+__instance.InternalId+" "+__instance.GetType().Name;
        return __exception;
    }
    public object Get(PlaylistState request)
    {
        if(request.Id==0)
        {
            var rejected=_library.GetItemList(new InternalItemsQuery { Recursive=true, IncludeItemTypes=new[]{"Playlist"}, SearchTerm="A-closure-rejected" });
            return new { RejectedCount=rejected.Count(i=>i.Name=="A-closure-rejected") };
        }
        var item=_library.GetItemById(request.Id);
        if(item==null || !item.Name.StartsWith("A-closure-",StringComparison.Ordinal)) throw new ArgumentException("Synthetic playlists only");
        var result=_library.GetItemsResult(new InternalItemsQuery { ListIds=new[]{item.InternalId}, Recursive=true, EnableTotalRecordCount=true });
        var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");
        var t=asm.GetType("Emby.YouTubePlugin.PersonalYouTubeNativeBindings",true)!;
        var flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var directory=Path.Combine(Path.GetDirectoryName(FixturePlugin.StatePath)!,"youtube-personal");
        var bindings=Activator.CreateInstance(t,flags,null,new object[]{directory},null)!;
        var binding=t.GetMethod("Find",flags)!.Invoke(bindings,new object[]{item.InternalId.ToString()});
        return new { Id=item.InternalId.ToString(), ParentId=item.ParentId.ToString(), Items=result.Items.Select(i=>i.InternalId.ToString()).ToArray(), Total=result.TotalRecordCount,
            Bound=binding!=null, Derived=binding?.GetType().GetProperty("Derived")?.GetValue(binding), Swapped=_playlistSwapped };
    }
    public object Post(PlaylistCommitSwap request)
    {
        if(!_library.GetVirtualFolders().Any(f=>f.Name=="Public Inventory Fixture")) throw new ArgumentException("Isolated fixture only");
        var method=_library.GetType().GetMethod("AddListItems",new[]{typeof(BaseItem),typeof(ListItem[]),typeof(bool)})!;
        var harmony=new Harmony("isolated-playlist-source-swap");
        if(request.Clear) { harmony.Unpatch(method,HarmonyPatchType.Prefix,"isolated-playlist-source-swap");_playlistSwap=0; }
        else
        {
            var source=_library.GetItemById(request.Source);
            if(source==null || !(source.Name.StartsWith("PrivateNativeVideo_",StringComparison.Ordinal) || source.Name.StartsWith("restore00",StringComparison.Ordinal))) throw new ArgumentException("Synthetic sources only");
            _playlistSwap=request.Source;_playlistSwapped=0;
            harmony.Patch(method,prefix:new HarmonyMethod(typeof(FixtureService),nameof(SwapPlaylistCommit)){priority=1000});
        }
        return new { Armed=_playlistSwap!=0, Swapped=_playlistSwapped };
    }
    public static void SwapPlaylistCommit(ListItem[] __1)
    {
        if(_playlistSwap!=0 && __1.Length>0) { __1[0].ListItemId=_playlistSwap;Interlocked.Increment(ref _playlistSwapped); }
    }
}
