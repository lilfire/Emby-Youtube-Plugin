using System.Reflection;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;

[Route("/PersonalChannelsFixture/MutationAudit", "GET,POST")]
[Authenticated(Roles="Admin")]
public sealed class MutationAudit : IReturn<object>
{
    public long ItemId {get;set;}
    public string UserId {get;set;}="";
    public long SwapFrom {get;set;}
    public long SwapTo {get;set;}
    public bool ClearSwap {get;set;}
    public string Patch {get;set;}="";
    public string PlaylistHook {get;set;}="";
    public string MemoryField {get;set;}="";
    public bool RestoreMemory {get;set;}
    internal static readonly ConcurrentDictionary<long,int> Entered=new(),Completed=new();
    internal static string NativeHash="";
    internal static long From,To;
    internal static int Swapped;
    internal static BaseItem? MemoryItem;
    internal static PropertyInfo? MemoryProperty;
    internal static object? MemoryOriginal;
    public static void Swap(object __0)
    {
        var field=__0.GetType().GetProperty("Id")!;
        if(From!=0 && field.GetValue(__0)?.ToString()==From.ToString()) { field.SetValue(__0,To.ToString());Interlocked.Increment(ref Swapped); }
    }
    public static void Competitor() { }
    public static void Before(long __0) { if(Entered.ContainsKey(__0)) Entered.AddOrUpdate(__0,1,(_,n)=>n+1); }
    public static void After(long __0) { if(Completed.ContainsKey(__0)) Completed.AddOrUpdate(__0,1,(_,n)=>n+1); }
}
public sealed partial class FixtureService
{
    private BaseItem MutationItem(long id)
    {
        var item=_library.GetItemById(id);
        if(item?.Name is not ("PublicInventoryVideo" or "PrivateNativeVideo_a_client" or "PrivateNativeVideo_b_client"))
            throw new ArgumentException("Synthetic mutation sources only");
        return item;
    }
    public object Post(MutationAudit request)
    {
        if(request.RestoreMemory)
        {
            if(MutationAudit.MemoryItem==null || MutationAudit.MemoryProperty==null) throw new ArgumentException("No memory mutation pending");
            MutationAudit.MemoryProperty.SetValue(MutationAudit.MemoryItem,MutationAudit.MemoryOriginal);
            MutationAudit.MemoryItem=null;MutationAudit.MemoryProperty=null;MutationAudit.MemoryOriginal=null;
            return new { Restored=true };
        }
        if(request.MemoryField.Length!=0)
        {
            if(MutationAudit.MemoryItem!=null || request.MemoryField is not ("Id" or "InternalId" or "ParentId" or "Path" or "Name")) throw new ArgumentException("Invalid memory mutation");
            var libraryItem=MutationItem(request.ItemId);
            var production=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");
            var gate=production.GetType("Emby.YouTubePlugin.PersonalYouTubeItemListGate",true)!;
            var access=gate.GetField("_access",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            var inventory=access.GetType().GetField("_inventory",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(access)!;
            var items=(IReadOnlyDictionary<long,BaseItem>)inventory.GetType().GetField("ById",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(inventory)!;
            var target=items[request.ItemId];
            var property=target.GetType().GetProperty(request.MemoryField)!;
            var original=property.GetValue(target);
            object replacement=request.MemoryField switch { "Id"=>Guid.NewGuid(), "InternalId" or "ParentId"=>long.MaxValue, "Path"=>target.Path+".isolated-memory", _=>"IsolatedMemoryChangedSource" };
            MutationAudit.MemoryItem=target;MutationAudit.MemoryProperty=property;MutationAudit.MemoryOriginal=original;
            property.SetValue(target,replacement);
            return new { Changed=!Equals(original,property.GetValue(target)),Field=request.MemoryField,InventoryObject=true,SameLibraryObject=ReferenceEquals(target,libraryItem) };
        }
        if(request.SwapFrom!=0 || request.ClearSwap)
        {
            var api=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Api.ItemRefreshService")).Single(t=>t!=null)!;
            var post=api.GetMethod("Post",new[]{api.Assembly.GetType("Emby.Api.RefreshItem",true)!})!;
            var swap=new Harmony("isolated-refresh-source-swap");
            if(request.ClearSwap) { swap.Unpatch(post,HarmonyPatchType.Prefix,"isolated-refresh-source-swap");MutationAudit.From=0;MutationAudit.To=0; }
            else
            {
                MutationItem(request.SwapFrom);MutationItem(request.SwapTo);
                MutationAudit.From=request.SwapFrom;MutationAudit.To=request.SwapTo;MutationAudit.Swapped=0;
                swap.Patch(post,prefix:new HarmonyMethod(typeof(MutationAudit),nameof(MutationAudit.Swap)){priority=1000});
            }
            return new { Armed=MutationAudit.From!=0,MutationAudit.Swapped };
        }
        if(request.Patch.Length!=0)
        {
            var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");
            if(request.PlaylistHook.Length!=0)
            {
                if(request.PlaylistHook is not ("AddListItems" or "CreateItem" or "GetChildFolder")) throw new ArgumentException("Unexpected playlist hook");
                var playlist=asm.GetType("Emby.YouTubePlugin.PersonalYouTubePlaylistGate",true)!;
                var reflection=BindingFlags.Static|BindingFlags.NonPublic;
                var hooks=(System.Collections.IDictionary)playlist.GetField("Hooks",reflection)!.GetValue(null)!;
                var target=hooks.Keys.Cast<MethodInfo>().Single(m=>m.Name==request.PlaylistHook);
                var callback=request.PlaylistHook switch { "AddListItems"=>"BeforeCommit", "CreateItem"=>"BeforeChild", _=>"BeforeFolder" };
                const string playlistOwner="emby.youtubeplugin.personal-playlists",competitor="isolated-playlist-competitor";
                if(request.Patch=="Lose") new Harmony(playlistOwner).Unpatch(target,HarmonyPatchType.Prefix,playlistOwner);
                else if(request.Patch=="Restore") new Harmony(playlistOwner).Patch(target,prefix:new HarmonyMethod(playlist.GetMethod(callback,reflection)!){priority=800});
                else if(request.Patch=="Compete") new Harmony(competitor).Patch(target,prefix:new HarmonyMethod(typeof(MutationAudit),nameof(MutationAudit.Competitor)));
                else if(request.Patch=="ClearCompetitor") new Harmony(competitor).Unpatch(target,HarmonyPatchType.Prefix,competitor);
                else throw new ArgumentException("Unexpected patch action");
                return new { Installed=playlist.GetMethod("Installed",reflection)!.Invoke(null,null),Hook=request.PlaylistHook };
            }
            var gate=asm.GetType("Emby.YouTubePlugin.PersonalYouTubeRefreshGate",true)!;
            var flags=BindingFlags.Static|BindingFlags.NonPublic;
            var queue=(MethodInfo)gate.GetField("_queue",flags)!.GetValue(null)!;
            const string refreshOwner="emby.youtubeplugin.personal-refresh";
            var patcher=new Harmony(refreshOwner);
            if(request.Patch=="Lose") patcher.Unpatch(queue,HarmonyPatchType.Finalizer,refreshOwner);
            else if(request.Patch=="Restore") patcher.Patch(queue,finalizer:new HarmonyMethod(gate.GetMethod("QueueFinished",flags)!));
            else if(request.Patch=="Compete") new Harmony("isolated-refresh-competitor").Patch(queue,prefix:new HarmonyMethod(typeof(MutationAudit),nameof(MutationAudit.Competitor)));
            else if(request.Patch=="ClearCompetitor") new Harmony("isolated-refresh-competitor").Unpatch(queue,HarmonyPatchType.Prefix,"isolated-refresh-competitor");
            else throw new ArgumentException("Unexpected patch action");
            return new { Installed=gate.GetMethod("Installed",flags)!.Invoke(null,null) };
        }
        var item=MutationItem(request.ItemId);
        var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Providers.Manager.ProviderManager")).Single(t=>t!=null)!;
        var method=type.GetMethods(BindingFlags.Public|BindingFlags.Instance).Single(m=>m.Name=="QueueRefresh" && m.GetParameters().Length==3 && m.GetParameters()[0].ParameterType==typeof(long));
        const string owner="isolated-mutation-queue-observer";
        if(Harmony.GetPatchInfo(method)?.Prefixes.Any(p=>p.owner==owner)!=true)
            new Harmony(owner).Patch(method,prefix:new HarmonyMethod(typeof(MutationAudit),nameof(MutationAudit.Before)),postfix:new HarmonyMethod(typeof(MutationAudit),nameof(MutationAudit.After)));
        MutationAudit.NativeHash=Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
        MutationAudit.Entered[item.InternalId]=0;MutationAudit.Completed[item.InternalId]=0;
        return new { Armed=true,Method=method.ToString(),MutationAudit.NativeHash };
    }
    public object Get(MutationAudit request)
    {
        var item=MutationItem(request.ItemId);
        var user=_users.GetUserById(request.UserId);
        if(user?.Name is not ("native-privacy-fixture-a" or "native-privacy-fixture-b") || user.Policy.IsAdministrator)
            throw new ArgumentException("Synthetic ordinary users only");
        var getter=typeof(IUserDataManager).GetMethods().Single(m=>m.Name=="GetUserData" && m.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{typeof(User),typeof(BaseItem),typeof(CancellationToken)}));
        var data=getter.Invoke(_historyData,new object[]{user,item,CancellationToken.None})!;
        var state=new[]{"Played","PlayCount","PlaybackPositionTicks","IsFavorite","Rating"}.ToDictionary(name=>name,name=>data.GetType().GetProperty(name)?.GetValue(data)??data.GetType().GetField(name)?.GetValue(data));
        return new { State=state,QueueEntered=MutationAudit.Entered.GetValueOrDefault(item.InternalId),QueueCompleted=MutationAudit.Completed.GetValueOrDefault(item.InternalId),MutationAudit.NativeHash,MutationAudit.Swapped };
    }
}
