using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Services;

namespace PersonalChannelsFixture;

[Route("/PersonalChannelsFixture/DiscoveryStreams","GET,POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryStreams : IReturn<object> { public long ItemId {get;set;} public bool Contracts {get;set;} }
public sealed partial class FixtureService
{
    private object StreamsRepository()=>_library.GetType().GetProperty("ItemRepository",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.GetValue(_library)!;
    private string StreamOwner(long id)
    {
        var item=_library.GetItemById(id)??throw new ArgumentException("Missing synthetic source");
        return item.Name switch {"PrivateNativeVideo_a_client"=>"a","PrivateNativeVideo_b_client"=>"b","PublicInventoryVideo"=>"p",_=>throw new ArgumentException("Synthetic sources only")};
    }
    public object Post(DiscoveryStreams request)
    {
        var owner=StreamOwner(request.ItemId);
        var metadata=owner=="a"?("h264","aac","srt","eng","stereo"):owner=="b"?("hevc","opus","ass","nor","5.1"):("vp9","vorbis","webvtt","jpn","mono");
        var streams=new List<MediaStream> {
            new(){Index=0,Type=MediaStreamType.Video,Codec=metadata.Item1,Width=16,Height=16},
            new(){Index=1,Type=MediaStreamType.Audio,Codec=metadata.Item2,Language=metadata.Item4,ChannelLayout=metadata.Item5,Channels=owner=="a"?2:owner=="b"?6:1},
            new(){Index=2,Type=MediaStreamType.Subtitle,Codec=metadata.Item3,Language=metadata.Item4}
        };
        var extended=typeof(MediaStream).GetProperty("ExtendedVideoType")!;
        extended.SetValue(streams[0],Enum.Parse(extended.PropertyType,owner=="a"?"Hdr10":owner=="b"?"DolbyVision":"HyperLogGamma"));
        var repository=StreamsRepository();
        var save=repository.GetType().GetMethod("SaveMediaStreams",new[]{typeof(long),typeof(List<MediaStream>),typeof(CancellationToken)})!;
        save.Invoke(repository,new object[]{request.ItemId,streams,CancellationToken.None});
        return new{Saved=true,Owner=owner,MetadataOnly=true,NativeMethod=save.ToString(),Readback=Get(request)};
    }
    public object Get(DiscoveryStreams request)
    {
        if(request.Contracts) {
            var targets=new[]{_library,(object)StreamsRepository()};
            var names=new[]{"GetAudioCodecs","GetVideoCodecs","GetSubtitleCodecs","GetAudioLayouts","GetStreamLanguages","GetExtendedVideoTypes","GetMediaStreamValuesFromItemQuery"};
            return targets.SelectMany(t=>t.GetType().GetMethods(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Where(m=>names.Contains(m.Name)).Select(m=>new{Type=t.GetType().FullName,Method=m.ToString(),Hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(m.GetMethodBody()!.GetILAsByteArray()!))})).ToArray();
        }
        var owner=StreamOwner(request.ItemId);var repository=StreamsRepository();
        var method=repository.GetType().GetMethods().Single(m=>m.Name=="GetMediaStreams"&&m.GetParameters().Length==2);
        var query=Activator.CreateInstance(method.GetParameters()[0].ParameterType)!;
        query.GetType().GetProperty("ItemId")!.SetValue(query,request.ItemId);
        var result=(IEnumerable<MediaStream>)method.Invoke(repository,new[]{query,(object)CancellationToken.None})!;
        return new{Owner=owner,Streams=result.Select(s=>new{s.Index,Type=s.Type.ToString(),s.Codec,s.Language,s.ChannelLayout,ExtendedVideoType=s.GetType().GetProperty("ExtendedVideoType")?.GetValue(s)?.ToString()}).ToArray()};
    }
}

[Route("/PersonalChannelsFixture/AHomeState","GET")]
[Authenticated(Roles="Admin")]
public sealed class AHomeState : IReturn<object> { public string UserId {get;set;}=""; public long ItemId {get;set;} }
public sealed partial class FixtureService
{
    public object Get(AHomeState request)
    {
        var user=_users.GetUserById(request.UserId);
        if(user?.Name is not ("native-privacy-fixture-a" or "native-privacy-fixture-b"))throw new ArgumentException("Synthetic users only");
        var source=_library.GetItemById(request.ItemId);
        if(source?.Name!="PrivateNativeVideo_"+user.Name[^1]+"_client")throw new ArgumentException("Synthetic own source only");
        var getter=typeof(MediaBrowser.Controller.Library.IUserDataManager).GetMethods().Single(m=>m.Name=="GetUserData"&&m.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{typeof(MediaBrowser.Controller.Entities.User),typeof(MediaBrowser.Controller.Entities.BaseItem),typeof(CancellationToken)}));
        var data=getter.Invoke(_historyData,new object[]{user,source,CancellationToken.None})!;
        var searched=data.GetType().GetProperties().Where(p=>p.Name.Contains("Search",StringComparison.OrdinalIgnoreCase)).ToDictionary(p=>p.Name,p=>p.GetValue(data));
        foreach(var field in data.GetType().GetFields().Where(f=>f.Name.Contains("Search",StringComparison.OrdinalIgnoreCase)))searched[field.Name]=field.GetValue(data);
        return new{Sections=_users.GetHomeSections(user.InternalId,CancellationToken.None)?.Sections,Searched=searched};
    }
}

[Route("/PersonalChannelsFixture/AReferenceMetadata","GET")]
[Authenticated(Roles="Admin")]
public sealed class AReferenceMetadata : IReturn<object> { public long ItemId {get;set;} }
public sealed partial class FixtureService
{
    public object Get(AReferenceMetadata request)
    {
        var item=_library.GetItemById(request.ItemId);
        if(item==null)return new{Exists=false};
        if(item.Name is not ("PrivateNativeVideo_a_client" or "PrivateNativeVideo_b_client")&&!item.Name.StartsWith("PublicInventoryVideo",StringComparison.Ordinal))throw new ArgumentException("Synthetic sources only");
        return new{Exists=true,Id=item.InternalId.ToString(),Guid=item.Id.ToString("N"),item.Name,item.ParentId,item.Path,item.Overview,item.Genres,item.Tags,item.Studios,item.ProductionYear,item.ProviderIds};
    }
}
