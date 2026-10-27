using System.Reflection;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Request validation plus the synchronous native ListItems commit boundary.
// Derived playlists keep their generation binding after removing the last
// private member, so deletion/restart cannot turn old metadata into public data.
internal static class PersonalYouTubePlaylistGate
{
    private const string Owner = "emby.youtubeplugin.personal-playlists";
    private static readonly AsyncLocal<RequestContext?> Current = new();
    private static readonly SemaphoreSlim CreationGate = new(1,1);
    private static readonly Dictionary<MethodInfo, (string Prefix, string? Postfix, string? Finalizer)> Hooks = new();
    private static Type? _harmony;
    private static ILibraryManager? _library;
    private static IAuthorizationContext? _authorization;
    private static PersonalYouTubeNativeAccess? _access;
    private static string? _directory;
    private static MethodInfo? _expand;
    private static MethodInfo? _playlistPath;
    private static IHttpResultFactory? _results;
    private static string _lastFailure = "";
    internal static string LastFailure => Volatile.Read(ref _lastFailure);
    internal static bool Installed()
    {
        try { RequireAvailable(); return true; }
        catch(Exception) { return false; }
    }

    internal sealed class RequestContext : IDisposable
    {
        internal readonly User User;
        internal readonly string[] References;
        internal readonly string PlaylistReference;
        internal readonly bool Create;
        internal readonly IRequest Request;
        internal readonly RequestContext? Previous;
        internal readonly IDisposable Lease;
        internal readonly long Started;
        internal PersonalYouTubeStore.Prepared? Prepared;
        internal Guid Created;
        internal Guid Container;
        internal string Name = "";
        internal bool HoldsCreationGate;
        private int _disposed;
        internal RequestContext(User user, string[] references, string playlist, bool create, IRequest request, IDisposable lease, long started)
        { User=user; References=references; PlaylistReference=playlist; Create=create; Request=request; Lease=lease; Started=started; Previous=Current.Value; }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                if(HoldsCreationGate) CreationGate.Release();
                Lease.Dispose();
            }
            if (ReferenceEquals(Current.Value, this)) Current.Value = Previous;
        }
    }

    internal static bool IsTarget(Type type) => type.FullName is "Emby.Api.CreatePlaylist" or "Emby.Api.AddToPlaylist" or "Emby.Api.GetAddToPlaylistInfo";
    private static string Hash(MethodInfo method) => Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
    private static ResourceNotFoundException Denied() => new("Item not found.");
    private static TimeSpan Remaining(long started)
    {
        var elapsed=TimeSpan.FromSeconds((Stopwatch.GetTimestamp()-started)/(double)Stopwatch.Frequency);
        var remaining=PersonalYouTubeServiceReferenceGate.LeaseTimeout-elapsed;
        return remaining>TimeSpan.Zero?remaining:TimeSpan.Zero;
    }
    private static void RequireAvailable()
    {
        if (_expand == null || Hooks.Count != 3 || _harmony == null) throw Denied();
        foreach (var pair in Hooks)
        {
            var info = _harmony.GetMethod("GetPatchInfo", BindingFlags.Static|BindingFlags.Public)!.Invoke(null, new object[]{pair.Key});
            foreach(var field in new[]{"Prefixes","Postfixes","Finalizers","Transpilers"})
            {
                if(info?.GetType().GetField(field)!.GetValue(info) is not System.Collections.IEnumerable patches) throw Denied();
                foreach(var entry in patches.Cast<object>())
                {
                    var owner=(string?)entry.GetType().GetField("owner")!.GetValue(entry);
                    var method=(MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry);
                    if(owner==Owner) continue;
                    if(pair.Key.Name=="CreateItem" && field=="Prefixes" && owner=="emby.youtubeplugin.personal-native-creation"
                        && method==typeof(PersonalYouTubeNativeCreationHook).GetMethod("BeforeCreate",BindingFlags.Static|BindingFlags.NonPublic)) continue;
                    throw Denied();
                }
            }
            foreach (var (field, callback) in new[]{("Prefixes",pair.Value.Prefix),("Postfixes",pair.Value.Postfix),("Finalizers",pair.Value.Finalizer)})
            {
                if (callback == null) continue;
                var patches = info?.GetType().GetField(field)!.GetValue(info) as System.Collections.IEnumerable;
                if (patches == null || !patches.Cast<object>().Any(p =>
                    (string?)p.GetType().GetField("owner")!.GetValue(p)==Owner
                    && (MethodInfo?)p.GetType().GetProperty("PatchMethod")!.GetValue(p)==typeof(PersonalYouTubePlaylistGate).GetMethod(callback, BindingFlags.Static|BindingFlags.NonPublic)))
                    throw Denied();
            }
        }
    }
    internal static void Install(ILibraryManager library, IAuthorizationContext authorization, string directory, IHttpResultFactory results)
    {
        _library=library; _authorization=authorization; _directory=directory; _access=new(directory,library); _results=results;
        if (Hooks.Count != 0) { RequireAvailable(); return; }
        var flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
        var repository=library.GetType().GetProperty("ItemRepository",flags)!.GetValue(library)!;
        var add=repository.GetType().GetMethod("AddListItems",flags,null,new[]{typeof(BaseItem),typeof(ListItem[]),typeof(bool)},null)!;
        var wrapper=library.GetType().GetMethod("AddListItems",new[]{typeof(BaseItem),typeof(ListItem[]),typeof(bool)})!;
        var wrapperBody=wrapper.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType.GetMethod("MoveNext",flags)!;
        var child=library.GetType().GetMethod("CreateItem",new[]{typeof(BaseItem),typeof(BaseItem),typeof(BaseItem[])})!;
        var expand=typeof(Playlist).GetMethod("GetPlaylistItems",flags,null,new[]{typeof(string),typeof(BaseItem[]),typeof(User),typeof(CancellationToken)},null)!;
        var manager=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Server.Implementations.Playlists.PlaylistManager")).Single(t=>t!=null)!;
        var folder=manager.GetMethods(flags).Single(m=>m.Name=="GetChildFolder");
        var playlistPath=manager.GetMethod("GetPlaylistPathFromFolder",flags)!;
        if (repository.GetType().FullName!="Emby.Server.Implementations.Data.SqliteItemRepository"
            || Hash(add) is not ("73B14DA4916C262ADA236CEF666501F9CBE2BE68BA062A9038B7823B0C1540E3" or "74CE204F78668B8876C3A30073D347D01AB74B3C77B281881FEF9D71B2640BE5")
            || Hash(wrapperBody) is not ("235E0E41D567E83542B5822B8FE0C44DBEFE377764B08C9F957CFC7AB6AF76CB" or "6B945D0D45744CD94726E06A1C8422191B0C0519602C3BEFF2BBA4D03D9EACD0")
            || Hash(child)!="9ACE3CB9AA9B9E8B3E139ABB3660A4112FF73DB10C3058D1B9C7E113D0EB491F"
            || Hash(expand)!="93D8E0A75CE1098EA85A1C2B2FB5F0F84A0218DE4618519E673D42E54BCC9857"
            || Hash(folder)!="6DE6963EB5F0866F957AAC9FB83B96DBCB890E934E813C7D51D22AF1D33A4222"
            || Hash(playlistPath)!="4B0C109C55335A5AD334AE890C4B3BD6EF7E8533293B2775A2F8BD25AEB5749B") throw Denied();
        var assembly=EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
        _harmony=assembly.GetType("HarmonyLib.Harmony",true)!;
        var methodType=assembly.GetType("HarmonyLib.HarmonyMethod",true)!;
        var instance=Activator.CreateInstance(_harmony,Owner)!;
        object? Callback(string? name)
        {
            if (name==null) return null;
            var result=Activator.CreateInstance(methodType,typeof(PersonalYouTubePlaylistGate).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!)!;
            methodType.GetField("priority")!.SetValue(result,800); return result;
        }
        var patch=_harmony.GetMethods().Single(m=>m.Name=="Patch" && m.GetParameters().Length==5);
        Hooks.Add(add,(nameof(BeforeCommit),null,nameof(CommitFinished)));
        Hooks.Add(child,(nameof(BeforeChild),nameof(AfterChild),null));
        Hooks.Add(folder,(nameof(BeforeFolder),null,null));
        foreach(var pair in Hooks) patch.Invoke(instance,new[]{pair.Key,Callback(pair.Value.Prefix),Callback(pair.Value.Postfix),null,Callback(pair.Value.Finalizer)});
        _expand=expand; _playlistPath=playlistPath; RequireAvailable();
    }

    // A missing/deleted reference is never an ordinary public fallback.
    private static Access Decision(string reference, User user)
    {
        if (!_access!.ReferenceExists(reference)) throw Denied();
        var access=_access.DecideReference(reference,user);
        if(access==Access.Denied) throw Denied();
        return access;
    }
    private static bool Allowed(RequestContext context)
    {
        try
        {
            RequireAvailable();
            if(context.User.Policy.IsDisabled || !PersonalYouTubeItemListGate.UserTokenActive(
                _authorization!.GetAuthorizationInfo(context.Request).Token,context.User.InternalId)) return false;
            foreach(var reference in context.References) Decision(reference,context.User);
            if(context.PlaylistReference.Length!=0) Decision(context.PlaylistReference,context.User);
            if(context.Created!=Guid.Empty) Decision(context.Created.ToString("N"),context.User);
            if(context.Prepared!=null && !new PersonalYouTubeStore(_directory!).IsCurrent(context.Prepared)) return false;
            return true;
        }
        catch(Exception) { return false; }
    }
    private static void Prepare(RequestContext context)
        => context.Prepared ??= new PersonalYouTubeStore(_directory!).Prepare(context.User.Id);
    private static void Bind(RequestContext context, BaseItem playlist)
    {
        Prepare(context);
        if(!new PersonalYouTubeNativeBindings(_directory!).RegisterDerived(context.Prepared!,new[]{new PersonalYouTubeNativeBindings.NativeItem(playlist.InternalId,playlist.Id)}))
            throw Denied();
    }
    internal static bool BeforeExecute(object dto, IRequest request, ref Task<object> result, out object? state)
    {
        state=null; IDisposable? lease=null; RequestContext? context=null;
        var started=Stopwatch.GetTimestamp();
        var phase="contract";
        try
        {
            RequireAvailable();
            phase="identity";
            var user=_authorization!.GetAuthorizationInfo(request).User;
            if(user==null || user.Policy.IsDisabled) throw Denied();
            var type=dto.GetType();
            var userId=type.GetProperty("UserId")!;
            var claim=(string?)userId.GetValue(dto);
            if(!string.IsNullOrEmpty(claim) && (!Guid.TryParse(claim,out var claimed) || claimed!=user.Id)) throw Denied();
            var references=((string?)type.GetProperty("Ids")!.GetValue(dto)??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(references.Length>2048) throw Denied();
            var create=type.FullName=="Emby.Api.CreatePlaylist";
            var playlist=create?"":(string?)type.GetProperty("Id")!.GetValue(dto)??"";
            if(!create && _library!.GetItemById(_access!.ResolveInternalId(playlist)) is not Playlist) throw Denied();
            lease=PersonalYouTubeTransferLease.TryEnterCancellable(_directory!,user.Id,Remaining(started),request.CancellationToken)??throw Denied();
            phase="sources";
            context=new RequestContext(user,references,playlist,create,request,lease,started);
            if(create)
            {
                if(!CreationGate.Wait(Remaining(started))) throw Denied();
                context.HoldsCreationGate=true;
            }
            if(create) context.Name=(string?)type.GetProperty("Name")!.GetValue(dto)??"";
            if(!Allowed(context)) throw Denied();
            foreach(var reference in references) if(Decision(reference,user)==Access.Allowed) Prepare(context);
            if(playlist.Length!=0 && Decision(playlist,user)==Access.Allowed) Prepare(context);
            var items=references.Select(reference=>_library!.GetItemById(_access!.ResolveInternalId(reference))!).ToArray();
            var media=(string?)type.GetProperty("MediaType")?.GetValue(dto)??"";
            var expanded=(long[])_expand!.Invoke(null,new object[]{media,items,user,request.CancellationToken})!;
            phase="expanded-sources";
            foreach(var id in expanded)
                if(Decision(id.ToString(System.Globalization.CultureInfo.InvariantCulture),user)==Access.Allowed) Prepare(context);
            if(context.Prepared!=null && type.FullName=="Emby.Api.AddToPlaylist")
            {
                var item=_library!.GetItemById(_access!.ResolveInternalId(playlist));
                if(!_access!.IsNativePlaylistOwner(item,user)) throw Denied();
                Bind(context,item);
            }
            userId.SetValue(dto,user.Id.ToString("N"));
            type.GetProperty("Ids")!.SetValue(dto,string.Join(",",references.Select(_access!.ResolveInternalId)));
            Current.Value=context; state=context; lease=null;
            return true;
        }
        catch(Exception error) { Volatile.Write(ref _lastFailure,phase+":"+error.GetType().Name); if(context!=null)context.Dispose();else lease?.Dispose(); result=Task.FromException<object>(Denied()); return false; }
    }
    internal static Task<object> AfterExecute(Task<object> task, RequestContext context)
    {
        if(ReferenceEquals(Current.Value,context)) Current.Value=context.Previous;
        return Finish(task,context);
    }
    private static async Task<object> Finish(Task<object> task, RequestContext context)
    {
        object? result=null;
        try
        {
            result=await task.ConfigureAwait(false);
            if(!Allowed(context)) throw Denied();
            if(context.Prepared!=null)
            {
                if(result is AddToPlaylistResult added) result=_results!.GetResult(context.Request,added,new Dictionary<string,string>());
                if(result is AddToPlaylistInfo info) result=_results!.GetResult(context.Request,info,new Dictionary<string,string>());
                if(result==null) throw Denied();
                PersonalYouTubeItemListGate.RegisterWriter(result,context.User.Id,()=>Allowed(context));
            }
            return result!;
        }
        catch(Exception error)
        {
            Volatile.Write(ref _lastFailure,"native-result:"+error.GetType().Name);
            PersonalYouTubeItemListGate.DiscardPrivateResult(result,context.Request.Response);
            throw Denied();
        }
        finally { context.Dispose(); }
    }
    private static void BeforeFolder(object __instance, string __1)
    {
        var context=Current.Value;
        if(context?.Create!=true || context.Prepared==null) return;
        if(context.Created!=Guid.Empty || !new PersonalYouTubeStore(_directory!).IsCurrent(context.Prepared)) throw Denied();
        var path=(string)_playlistPath!.Invoke(__instance,new object[]{__1,context.Name})!;
        var id=_library!.GetNewItemId(path,typeof(Playlist));
        if(id==Guid.Empty) throw Denied();
        // Flush classification before native creates/scans the initially
        // empty parent folder. No disk reservation is delayed until AddChild.
        new PersonalYouTubePrivateScopes(_directory!).Remember(context.Prepared,root:id);
        var container=_library.GetNewItemId(__1,typeof(Folder));
        new PersonalYouTubePrivateScopes(_directory!).Remember(context.Prepared,root:container);
        context.Created=id;
        context.Container=container;
        // Native GetChildFolder inserts a Folder before RefreshMetadata creates
        // its directory. The initial playlists scan can otherwise delete that
        // missing parent while the durable privacy reservation is being made.
        // Create the exact native-selected directory before the DB insert.
        var parent=Path.GetDirectoryName(Path.GetFullPath(__1));
        var data=Path.GetDirectoryName(Path.GetFullPath(_directory!))!;
        var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        if(!string.Equals(parent,Path.Combine(data,"userplaylists"),comparison) && !string.Equals(parent,Path.Combine(data,"playlists"),comparison)) throw Denied();
        Directory.CreateDirectory(__1);
    }
    private static void BeforeChild(BaseItem __0, out RequestContext? __state)
    {
        __state=null;
        var context=Current.Value;
        if(context?.Create!=true || context.Prepared==null || __0 is not Folder) return;
        if(__0 is not Playlist && __0.Id!=context.Container) return;
        // Native CreateItem may already hold a DB context. Do not open nested
        // native source queries here. The owner lease and prepared generation
        // cover this reservation; expanded sources are checked at commit.
        if(context.User.Policy.IsDisabled || (__0 is Playlist ? context.Created : context.Container)!=__0.Id
            || !new PersonalYouTubeStore(_directory!).IsCurrent(context.Prepared)) throw Denied();
        if(__0.Id==Guid.Empty) throw Denied();
        __state=context;
    }
    private static void AfterChild(BaseItem __0, RequestContext? __state)
    {
        if(__state!=null) Bind(__state,__0);
    }
    private static void BeforeCommit(BaseItem __0, ListItem[] __1, out IDisposable? __state)
    {
        __state=null;
        var context=Current.Value;
        if(__0 is not Playlist) return;
        if(context==null)
        {
            // Native imports/other entry points have no authenticated request
            // context here. They may persist ordinary sources, never private
            // references supplied through an unaudited shortcut.
            foreach(var item in __1)
                if(_access!.DecideReference(item.ListItemId.ToString(System.Globalization.CultureInfo.InvariantCulture),null)!=Access.Unknown) throw Denied();
            return;
        }
        IDisposable? reader=null;
        try
        {
            RequireAvailable();
            // No repository connection/transaction has been opened yet. Wait
            // for native metadata writers to drain, then authorize every source
            // under a fresh read admission. This retries admission, never a
            // query, response or already-authorized commit.
            while(reader==null)
            {
                var barrier=PersonalYouTubeNativeSourceBarrier.Snapshot();
                if(!barrier.Installed) throw Denied();
                try { reader=PersonalYouTubeNativeSourceBarrier.EnterRead(barrier.Version); }
                catch(IOException)
                {
                    var remaining=Remaining(context.Started);
                    if(remaining==TimeSpan.Zero || context.Request.CancellationToken.WaitHandle.WaitOne(
                        remaining<TimeSpan.FromMilliseconds(25)?remaining:TimeSpan.FromMilliseconds(25))) throw Denied();
                }
            }
            if(!Allowed(context) || __1.Length>100000) throw Denied();
            var privateSource=false;
            foreach(var item in __1)
                privateSource|=Decision(item.ListItemId.ToString(System.Globalization.CultureInfo.InvariantCulture),context.User)==Access.Allowed;
            if(privateSource)
            {
                if(context.Created!=__0.Id && !_access!.IsNativePlaylistOwner(__0,context.User)) throw Denied();
                Bind(context,__0);
            }
            __state=reader; reader=null;
        }
        catch(Exception) { reader?.Dispose(); throw Denied(); }
    }
    private static Exception? CommitFinished(Exception? __exception, IDisposable? __state)
    { __state?.Dispose(); return __exception; }
}
