using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/RecoveryPublish", "POST")]
[Authenticated(Roles="Admin")]
public sealed class RecoveryPublish : IReturn<object> { public string OwnerUserId {get;set;}=""; public bool ProofOnly {get;set;} public bool PauseBeforePublish {get;set;} }
// Test-only interruption point: Preparing root and staged media exist; the
// request waits until the server process is killed. Never released.
[Route("/PersonalChannelsFixture/RecoveryPublishPause", "GET")]
[Authenticated(Roles="Admin")]
public sealed class RecoveryPublishPause : IReturn<object> { }
public sealed partial class FixtureService {
 private static volatile object? _recoveryPause;
 public object Get(RecoveryPublishPause request) => _recoveryPause ?? new{Paused=false};
 public async Task<object> Post(RecoveryPublish request) {
  var user=_users.GetUserById(request.OwnerUserId);
  if(user==null || user.Policy.IsAdministrator || user.Name is not ("native-privacy-fixture-a" or "native-privacy-fixture-b"))throw new ArgumentException("Synthetic users only");
  var flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
  var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");
  var directory=Path.Combine(Path.GetDirectoryName(FixturePlugin.StatePath)!,"youtube-personal");
  Type T(string name)=>asm.GetType("Emby.YouTubePlugin."+name,true)!;
  object New(string name,params object[] args)=>Activator.CreateInstance(T(name),flags,null,args,null)!;
  object? Call(object value,string name,params object[] args)=>value.GetType().GetMethod(name,flags)!.Invoke(value,args);
  object? Read(object value,string name)=>value.GetType().GetProperty(name)!.GetValue(value);
  var store=New("PersonalYouTubeStore",directory);var prepared=Call(store,"Prepare",user.Id)!;
  var key=(string?)Read(prepared,"ApiKey");var proof=key==null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
  if(request.ProofOnly)return new{HasKey=key!=null,KeySHA256=proof};
  var owner=user.Name[^1];var source=_library.GetItemList(new InternalItemsQuery{Recursive=true}).Single(x=>x.Name=="PrivateNativeVideo_"+owner+"_client");
  if(source.Path==null || !source.Path.Contains(Path.Combine("verification","PersonalChannels","bin","native-client",owner.ToString())+Path.DirectorySeparatorChar))throw new ArgumentException("Synthetic media only");
  var publisher=New("PersonalYouTubeNativePublisher",directory,_library);
  var preparing=Call(publisher,"CreatePreparingLibrary",prepared,"RecoveryNative_"+owner)!;
  var collection=(Guid)Read(prepared,"CollectionId")!;var generation=(Guid)Read(prepared,"GenerationId")!;
  // Production VideoBuffer layout: generation/<task GUID>/<video id>.mp4.
  var path=Path.Combine(directory,"buffer",user.Id.ToString("N"),collection.ToString("N"),generation.ToString("N"),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);
  var id="restore00"+owner+"1";var file=Path.Combine(path,id+".mp4");File.Copy(source.Path,file,false);
  var record=T("PersonalYouTubeVideoBuffer").GetNestedType("BufferedVideo",BindingFlags.NonPublic)!;
  var records=Array.CreateInstance(record,1);records.SetValue(Activator.CreateInstance(record,flags,null,new object[]{user.Id,collection,generation,Read(prepared,"Revision")!,id,file,new FileInfo(file).Length,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))},null),0);
  if(request.PauseBeforePublish){
   var reserved=Read(preparing,"Root")!;
   _recoveryPause=new{Paused=true,Root=Read(reserved,"InternalId")!.ToString(),RootGuid=((Guid)Read(reserved,"ItemId")!).ToString("N"),MediaPath=(string)Read(preparing,"MediaPath")!,StagedFile=file,Generation=generation.ToString("N")};
   await Task.Delay(Timeout.Infinite).ConfigureAwait(false);
  }
  var task=(Task)Call(publisher,"PublishInitialVideosAsync",prepared,preparing,records,_files,CancellationToken.None)!;await task.ConfigureAwait(false);
  var result=(Array)task.GetType().GetProperty("Result")!.GetValue(task)!;var item=result.GetValue(0)!;
  var root=Read(preparing,"Root")!;
  return new{HasKey=key!=null,KeySHA256=proof,Video=Read(item,"InternalId")!.ToString(),Root=Read(root,"InternalId")!.ToString(),MediaSHA256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))};
 }
}
