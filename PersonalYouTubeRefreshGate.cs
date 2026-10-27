using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// HTTP refresh is distinct from trusted background library maintenance.
// The audited API can expand media sources and always queues recursive work.
// Only leaf API targets are supported until recursive worker provenance exists.
internal static class PersonalYouTubeRefreshGate
{
    private const string Owner="emby.youtubeplugin.personal-refresh";
    private static readonly AsyncLocal<Context?> Current=new();
    private static PersonalYouTubeNativeAccess? _access;
    private static ILibraryManager? _library;
    private static IAuthorizationContext? _authorization;
    private static string? _directory;
    private static Type? _harmony;
    private static MethodInfo? _queue;
    private static readonly MethodInfo Expand=typeof(BaseItem).GetMethod("GetAllItemsForMediaSources",new[]{typeof(User),typeof(bool)})!;
    internal sealed class Context : IDisposable
    {
        internal readonly Context? Previous=Current.Value;
        internal readonly User User;
        internal readonly IRequest Request;
        internal readonly string Token;
        internal readonly string Reference;
        internal readonly long Started=Stopwatch.GetTimestamp();
        internal readonly Dictionary<long,Access> Sources=new();
        internal Access Root;
        internal IDisposable? Lease;
        private int _disposed;
        internal Context(User user,IRequest request,string token,string reference)
        { User=user;Request=request;Token=token;Reference=reference; }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)==0) Lease?.Dispose();
            if(ReferenceEquals(Current.Value,this)) Current.Value=Previous;
        }
    }
    private static ResourceNotFoundException Denied()=>new("Item not found.");
    private static string Hash(MethodInfo method)=>Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
    internal static bool Installed()
    {
        try
        {
            if(_queue==null || _harmony==null) return false;
            var info=_harmony.GetMethod("GetPatchInfo",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object[]{_queue});
            foreach(var field in new[]{"Prefixes","Postfixes","Finalizers","Transpilers"})
            {
                if(info?.GetType().GetField(field)!.GetValue(info) is not System.Collections.IEnumerable values) return false;
                var patches=values.Cast<object>().ToArray();
                if(patches.Any(p=>(string?)p.GetType().GetField("owner")!.GetValue(p)!=Owner)) return false;
                var expected=field=="Prefixes"?nameof(BeforeQueue):field=="Finalizers"?nameof(QueueFinished):null;
                if(expected==null ? patches.Length!=0 : patches.Length!=1 || (MethodInfo?)patches[0].GetType().GetProperty("PatchMethod")!.GetValue(patches[0])!=typeof(PersonalYouTubeRefreshGate).GetMethod(expected,BindingFlags.Static|BindingFlags.NonPublic)) return false;
            }
            return true;
        }
        catch(Exception) { return false; }
    }
    internal static void Install(ILibraryManager library,IAuthorizationContext authorization,string directory)
    {
        _library=library;_authorization=authorization;_directory=directory;_access=new(directory,library);
        if(_queue!=null) { if(!Installed()) throw Denied();return; }
        var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Api.ItemRefreshService")).Single(t=>t!=null)!;
        var dto=type.Assembly.GetType("Emby.Api.RefreshItem",true)!;
        var queue=type.GetMethod("QueueRefresh",BindingFlags.Instance|BindingFlags.NonPublic,null,new[]{typeof(long),dto},null)!;
        var post=type.GetMethod("Post",new[]{dto})!;
        if(Hash(queue)!="B6CA31AE59095F188A84B3B65E5807E032B9CA93B629728E1C4FBB26B3A30BD7"
            || Hash(post)!="2E56EACA5861A5FDE6A8CDAFC446362D11FDA22A5952D222020D7DFC87D2F402" || dto.GetProperty("Id")?.PropertyType!=typeof(string)
            || dto.GetProperty("Recursive")?.PropertyType!=typeof(bool) || !PersonalYouTubeNativeAccess.StaticVideoSourceContractVerified()) throw Denied();
        var assembly=EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
        _harmony=assembly.GetType("HarmonyLib.Harmony",true)!;
        var methodType=assembly.GetType("HarmonyLib.HarmonyMethod",true)!;
        object Callback(string name)=>Activator.CreateInstance(methodType,typeof(PersonalYouTubeRefreshGate).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!)!;
        var instance=Activator.CreateInstance(_harmony,Owner)!;
        _harmony.GetMethods().Single(m=>m.Name=="Patch" && m.GetParameters().Length==5)
            .Invoke(instance,new object?[]{queue,Callback(nameof(BeforeQueue)),null,null,Callback(nameof(QueueFinished))});
        _queue=queue;
        if(!Installed()) throw Denied();
    }
    private static IDisposable Read(Context context)
    {
        while(true)
        {
            context.Request.CancellationToken.ThrowIfCancellationRequested();
            var elapsed=TimeSpan.FromSeconds((Stopwatch.GetTimestamp()-context.Started)/(double)Stopwatch.Frequency);
            if(elapsed>=PersonalYouTubeServiceReferenceGate.LeaseTimeout) throw Denied();
            var state=PersonalYouTubeNativeSourceBarrier.Snapshot();
            if(!state.Installed) throw Denied();
            if(state.Writers==0 && state.Waiting==0)
                try { return PersonalYouTubeNativeSourceBarrier.EnterRead(state.Version); } catch(IOException) { }
            if(context.Request.CancellationToken.WaitHandle.WaitOne(25)) context.Request.CancellationToken.ThrowIfCancellationRequested();
        }
    }
    private static Access Decide(long id,Context context)
    {
        var item=_library!.GetItemById(id)??throw Denied();
        var decision=_access!.DecideItem(item,context.User);
        if(decision==Access.Denied) throw Denied();
        if(item is Folder)
        {
            // Preserve administrative scans of ordinary library roots. Private
            // folder jobs need authorization inside the later recursive worker.
            if(decision!=Access.Unknown || !context.User.Policy.IsAdministrator) throw Denied();
            var inventory=PersonalYouTubeItemListGate.NativeScan(_library,new InternalItemsQuery { Recursive=true });
            var byId=inventory.ToDictionary(value=>value.InternalId);
            foreach(var candidate in inventory)
            {
                var parent=candidate;var visited=new HashSet<long>();
                while(parent.ParentId!=0 && parent.InternalId!=item.InternalId)
                {
                    if(!visited.Add(parent.InternalId) || visited.Count>512) throw Denied();
                    var next=byId.GetValueOrDefault(parent.ParentId)??_library.GetItemById(parent.ParentId);
                    if(next==null) break;
                    parent=next;
                }
                var member=parent.InternalId==item.InternalId || _library.GetCollectionFolders(candidate).Any(root=>root.InternalId==item.InternalId);
                if(member && _access.DecideItem(candidate,context.User)!=Access.Unknown) throw Denied();
            }
        }
        return decision;
    }
    internal static bool BeforeExecute(object dto,IRequest request,ref Task<object> result,out object? state)
    {
        state=null;Context? context=null;
        try
        {
            if(!Installed()) throw Denied();
            var auth=_authorization!.GetAuthorizationInfo(request);
            var user=auth.User;
            if(user==null || user.Policy.IsDisabled) throw Denied();
            var reference=(string?)dto.GetType().GetProperty("Id")!.GetValue(dto)??"";
            context=new(user,request,auth.Token,reference);
            context.Lease=PersonalYouTubeTransferLease.TryEnterCancellable(_directory!,user.Id,PersonalYouTubeServiceReferenceGate.LeaseTimeout,request.CancellationToken)??throw Denied();
            using(var read=Read(context))
            {
                var root=_library!.GetItemById(_access!.ResolveInternalId(reference))??throw Denied();
                context.Root=Decide(root.InternalId,context);
                var expanded=(List<Tuple<BaseItem,MediaSourceType>>)Expand.Invoke(root,new object?[]{null,true})!;
                if(expanded.Count>128) throw Denied();
                foreach(var source in expanded.Select(x=>x.Item1).DefaultIfEmpty(root)) context.Sources[source.InternalId]=Decide(source.InternalId,context);
            }
            Current.Value=context;state=context;return true;
        }
        catch(Exception) { context?.Dispose();result=Task.FromException<object>(Denied());return false; }
    }
    private static void BeforeQueue(long __0,out IDisposable? __state)
    {
        __state=null;IDisposable? reader=null;
        try
        {
            var context=Current.Value??throw Denied();
            if(!Installed() || context.User.Policy.IsDisabled || !PersonalYouTubeItemListGate.UserTokenActive(context.Token,context.User.InternalId)) throw Denied();
            reader=Read(context);
            if(!context.Sources.TryGetValue(__0,out var expected) || Decide(__0,context)!=expected
                || Decide(_access!.ResolveInternalId(context.Reference),context)!=context.Root) throw Denied();
            __state=reader;reader=null;
        }
        catch(Exception) { reader?.Dispose();throw Denied(); }
    }
    private static Exception? QueueFinished(Exception? __exception,IDisposable? __state)
    { __state?.Dispose();return __exception; }
    internal static Task<object> AfterExecute(Task<object> task,Context context)
    {
        if(ReferenceEquals(Current.Value,context)) Current.Value=context.Previous;
        return Finish(task,context);
    }
    private static async Task<object> Finish(Task<object> task,Context context)
    { try { return await task.ConfigureAwait(false); } finally { context.Dispose(); } }
}
