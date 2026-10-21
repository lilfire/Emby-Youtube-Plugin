using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Controller.Sync;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;
using MediaBrowser.Model.Sync;

namespace FollowUpBFixture;

[Route("/FollowUpB/CloudProvider", "POST,GET,DELETE")]
[MediaBrowser.Controller.Net.Authenticated(Roles = "Admin")]
public sealed class CloudProviderRequest : IReturn<object> { public string OwnerUserId { get; set; } = ""; }
[Route("/FollowUpB/ProviderProbe", "POST")]
[MediaBrowser.Controller.Net.Authenticated(Roles = "Admin")]
public sealed class ProviderProbeRequest : IReturn<object>
{
    public long JobId { get; set; }
    public string TargetId { get; set; } = "";
    public string Stamp { get; set; } = "";
    public bool Delete { get; set; }
    public string Path { get; set; } = "";
}

public class CloudProviderProxy : DispatchProxy, IRemoteSyncProvider
{
    internal long Owner;
    internal string Target = "", Directory = "";
    internal int Sends, Deletes;
    internal readonly ConcurrentDictionary<string, string> Files = new();
    internal static string Hash(string path) { using var input=File.OpenRead(path); using var sha=SHA256.Create(); return Convert.ToHexString(sha.ComputeHash(input)); }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case "get_Name": return "B isolated cloud transport";
            case "GetSyncTargets":
                var query=args![0]!;var user=(long)query.GetType().GetProperty("UserId")!.GetValue(query)!;
                var target=query.GetType().GetProperty("TargetId")!.GetValue(query) as string;
                return (user==0 || user==Owner) && (string.IsNullOrEmpty(target) || target==Target)
                    ? new List<SyncTarget> { new() { Id=Target,Name="B isolated cloud receiver" } } : new List<SyncTarget>();
            case "SendFile": return Receive(args!);
            case "DeleteFile":
                Interlocked.Increment(ref Deletes);
                var path=(string)args![1]!;
                if (!Files.TryGetValue(path,out var hash) || !File.Exists(path) || Hash(path)!=hash) throw new InvalidDataException("Owned provider output required.");
                File.Delete(path);Files.TryRemove(path,out _);return Task.FromResult(true);
            case "GetFiles": return Task.FromResult(new QueryResult<FileSystemMetadata> { Items=Array.Empty<FileSystemMetadata>() });
            default: throw new NotSupportedException("Controlled native provider contract only.");
        }
    }
    private async Task<SyncedFileInfo> Receive(object?[] args)
    {
        Interlocked.Increment(ref Sends);
        if (args[2] is not Stream source || (long)args[0]!.GetType().GetProperty("UserId")!.GetValue(args[0])! != Owner)
            throw new InvalidDataException("Synthetic owner and actual provider stream required.");
        System.IO.Directory.CreateDirectory(Directory);
        var path=System.IO.Path.Combine(Directory,Guid.NewGuid().ToString("N")+".mp4");
        await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            await source.CopyToAsync(output,(CancellationToken)args[7]!).ConfigureAwait(false);
        Files[path]=Hash(path);
        return new SyncedFileInfo { Path=path,Id=path,PathParts=new[] { System.IO.Path.GetFileName(path) },Protocol=MediaProtocol.File };
    }
}

public sealed partial class FixtureService
{
    private static object? _cloudProvider;
    private static readonly ConcurrentDictionary<string,string> ExportedFiles=new();
    private object SyncManager => Native("Emby.Server.Sync.SyncManager").GetField("Current",Any)!.GetValue(null)!;
    public object Post(CloudProviderRequest request)
    {
        var user=_users.GetUserById(request.OwnerUserId);
        if (_cloudProvider!=null || user?.Name.StartsWith("native-privacy-fixture-",StringComparison.Ordinal)!=true) throw new ArgumentException("Fresh synthetic provider owner required.");
        var contract=Native("MediaBrowser.Controller.Sync.IServerSyncProvider");
        var provider=typeof(DispatchProxy).GetMethods().Single(m=>m.Name=="Create" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(contract,typeof(CloudProviderProxy)).Invoke(null,null)!;
        var proxy=(CloudProviderProxy)provider;proxy.Owner=user.InternalId;proxy.Target="b-isolated-cloud-"+user.InternalId;
        var taskRoot=Path.GetDirectoryName(_paths.ProgramDataPath)!;
        if (!Path.GetFullPath(taskRoot).StartsWith(@"D:\CodexFixtures\Emby-Youtube-Plugin-B-20261019\",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Dedicated Windows B fixture required.");
        proxy.Directory=Path.Combine(taskRoot,"provider-exports");
        var manager=SyncManager;var field=manager.GetType().GetField("_providers",Any)!;
        var old=((Array)field.GetValue(manager)!).Cast<object>().ToArray();
        var next=Array.CreateInstance(field.FieldType.GetElementType()!,old.Length+1);
        for(var i=0;i<old.Length;i++)next.SetValue(old[i],i);next.SetValue(provider,old.Length);
        field.SetValue(manager,next);_cloudProvider=provider;return Get(request);
    }
    public object Get(CloudProviderRequest request)
    {
        var state=_cloudProvider as CloudProviderProxy;
        return new { Attached=state!=null,TargetId=state?.Target,Sends=state?.Sends??0,Deletes=state?.Deletes??0,Files=state?.Files.Count??0 };
    }
    public object Delete(CloudProviderRequest request)
    {
        if (_cloudProvider is CloudProviderProxy state && !state.Files.IsEmpty) throw new InvalidOperationException("Controlled provider files remain.");
        var manager=SyncManager;var field=manager.GetType().GetField("_providers",Any)!;
        var kept=((Array)field.GetValue(manager)!).Cast<object>().Where(value=>!ReferenceEquals(value,_cloudProvider)).ToArray();
        var next=Array.CreateInstance(field.FieldType.GetElementType()!,kept.Length);
        for(var i=0;i<kept.Length;i++)next.SetValue(kept[i],i);field.SetValue(manager,next);_cloudProvider=null;
        return new { Detached=true };
    }
    public async Task<object> Post(ProviderProbeRequest request)
    {
        if (!Guid.TryParse(request.Stamp,out _)) throw new ArgumentException("Fixture stamp required.");
        var manager=SyncManager;var repository=manager.GetType().GetField("SyncRepository",Any)!.GetValue(manager)!;
        var raw=repository.GetType().GetMethod("GetJob",new[] { typeof(long),typeof(CancellationToken) })!
            .Invoke(repository,new object[] { request.JobId,CancellationToken.None })??throw new ArgumentException("Native job required.");
        var user=_users.GetUserById((long)Get(raw,"UserId")!);
        if(user?.Name.StartsWith("native-privacy-fixture-",StringComparison.Ordinal)!=true)throw new ArgumentException("Synthetic native job required.");
        var job=(SyncJob)_json.DeserializeFromString(_json.SerializeToString(raw),typeof(SyncJob));
        var sourceId=job.ItemId>0?job.ItemId:job.RequestedItemIds.First();
        var item=_library.GetItemById(sourceId)??throw new ArgumentException("Native source required.");
        var provider=manager.GetType().GetMethod("GetSyncProvider",new[] { typeof(string) })!.Invoke(manager,new object[] { request.TargetId })
            ??throw new ArgumentException("Actual provider target required.");
        var logs=ResolveNative(Native("MediaBrowser.Model.Logging.ILogManager"));
        var logger=logs.GetType().GetMethod("GetLogger",new[] { typeof(string) })!.Invoke(logs,new object[] { "B isolated providers" })!;
        var mediaType=Native("Emby.Server.Sync.MediaSync");
        var constructor=mediaType.GetConstructors(Any).Single(candidate=>!candidate.IsStatic);
        var media=constructor.Invoke(constructor.GetParameters().Select(parameter =>
            parameter.ParameterType.IsInstanceOfType(manager)?manager:
            parameter.ParameterType.IsInstanceOfType(_library)?_library:
            parameter.ParameterType.IsInstanceOfType(_files)?_files:
            parameter.ParameterType.IsInstanceOfType(logger)?logger:
            manager.GetType().GetFields(Any).Select(field=>field.GetValue(manager)).FirstOrDefault(parameter.ParameterType.IsInstanceOfType)
                ?? ResolveNative(parameter.ParameterType)).ToArray());
        var target=new SyncTarget { Id=request.TargetId,Name="B controlled native target" };
        var beforeHash=CloudProviderProxy.Hash(item.Path);
        object? result=null;var denied=false;
        try
        {
            Task task;
            if(request.Delete)
            {
                if (!ExportedFiles.TryGetValue(request.Path,out var hash) || !File.Exists(request.Path) || CloudProviderProxy.Hash(request.Path)!=hash)
                    throw new ArgumentException("Previously observed owned export required.");
                task=(Task)mediaType.GetMethod("TryDeleteFile",Any)!.Invoke(media,new object?[] { provider,request.Path,job,target,logger,CancellationToken.None })!;
            }
            else
            {
                var options=Activator.CreateInstance(Native("Emby.Server.Sync.Model.SyncOptions"))!;
                task=(Task)mediaType.GetMethod("SendFile",Any)!.Invoke(media,new object[] { job,item.Path,provider,item.Path,true,
                    new[] { "BProvider_"+request.Stamp+".mp4" },target,options,new Progress<double>(),CancellationToken.None })!;
            }
            await task.ConfigureAwait(false);result=task.GetType().GetProperty("Result")?.GetValue(task);
        }
        catch(Exception error) when(error.GetBaseException() is MediaBrowser.Common.Extensions.ResourceNotFoundException) { denied=true; }
        var path=result is SyncedFileInfo file?file.Path:request.Delete?request.Path:null;
        if(!denied && !request.Delete && path!=null)ExportedFiles[path]=CloudProviderProxy.Hash(path);
        if(!denied && request.Delete && path!=null && !File.Exists(path))ExportedFiles.TryRemove(path,out _);
        return new { Denied=denied,Path=path,FileExists=path!=null && File.Exists(path),
            SHA256=path!=null && File.Exists(path)?CloudProviderProxy.Hash(path):null,
            OriginalPreserved=File.Exists(item.Path) && CloudProviderProxy.Hash(item.Path)==beforeHash,Provider=Get(new CloudProviderRequest()) };
    }
}
