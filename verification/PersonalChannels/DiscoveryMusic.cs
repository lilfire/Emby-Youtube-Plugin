using HarmonyLib;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using MediaBrowser.Model.Services;
using MediaBrowser.Model.Configuration;
using System.Diagnostics;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/DiscoveryMusic", "POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryMusic : IReturn<object> { public long RootKey {get;set;} public string Owner {get;set;}=""; public bool SeparateLibrary {get;set;} }
[Route("/PersonalChannelsFixture/DiscoveryCredits", "GET")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryCredits : IReturn<object> {
 internal static bool Installed;
 internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string,int> Calls=new();
 public static bool Credits(Person __0, ref Task<RemoteSearchResult[]> __result) {
  if(!__0.Name.StartsWith("Discovery",StringComparison.Ordinal)) return true;
  Calls.AddOrUpdate(__0.Name,1,(_,n)=>n+1);
  var actor=new RemoteSearchResult{Name="SyntheticActorCredit_"+__0.Name};
  var director=new RemoteSearchResult{Name="SyntheticDirectorCredit_"+__0.Name};
  typeof(RemoteSearchResult).GetProperty("PersonType")!.SetValue(actor,PersonType.Actor);
  typeof(RemoteSearchResult).GetProperty("PersonType")!.SetValue(director,PersonType.Director);
  __result=Task.FromResult(new[]{actor,director});
  return false;
 }
}
public sealed partial class FixtureService {
 public object Get(DiscoveryCredits request) {
  if(!DiscoveryCredits.Installed) {
   var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Providers.Manager.ProviderManager")).Single(t=>t!=null)!;
   var method=type.GetMethod("GetCredits",new[]{typeof(Person),typeof(CancellationToken)})!;
   new Harmony("isolated-discovery-credits-transport").Patch(method,prefix:new HarmonyMethod(typeof(DiscoveryCredits),nameof(DiscoveryCredits.Credits)));
   DiscoveryCredits.Installed=true;
  }
  return new{DiscoveryCredits.Installed,Calls=DiscoveryCredits.Calls.ToDictionary(p=>p.Key,p=>p.Value),Transport="Synthetic external credits; native HTTP service and grouping"};
 }
 public object Post(DiscoveryMusic request) {
  if(request.Owner is not ("a" or "b" or "p")) throw new ArgumentException("Synthetic owner only");
  var root=_library.GetItemById(request.RootKey);
  if(root is not Folder || root.Name!=(request.Owner=="p"?"Public Inventory Fixture":"Private Native Fixture "+request.Owner)) throw new ArgumentException("Synthetic root only");
  var source=_library.GetItemList(new InternalItemsQuery{Recursive=true,AncestorIds=new[]{root.InternalId},IncludeItemTypes=new[]{"Movie"}}).First();
  if(source.Path==null || !source.Path.Contains(Path.Combine("verification","PersonalChannels","bin","native-client")+Path.DirectorySeparatorChar)) throw new ArgumentException("Synthetic paths only");
  var parent=_library.GetItemById(source.ParentId);
  var audioPath=Path.Combine(Path.GetDirectoryName(source.Path)!,"DiscoverySong_"+request.Owner+".mp3");
  if(request.SeparateLibrary) {
   var directory=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(source.Path)!)!,"music-"+request.Owner);
   Directory.CreateDirectory(directory);audioPath=Path.Combine(directory,"DiscoverySong_"+request.Owner+".mp3");
   var options=new LibraryOptions { ContentType="music",EnableRealtimeMonitor=false,SaveLocalMetadata=false,PathInfos=new[]{new MediaPathInfo{Path=directory}},TypeOptions=new[]{new TypeOptions{Type="Audio",MetadataFetchers=Array.Empty<string>(),ImageFetchers=Array.Empty<string>()}} };
   root=_library.AddVirtualFolder("Synthetic Music Fixture "+request.Owner,"music",options,false);
   parent=_library.GetItemById(_library.GetNewItemId(directory,typeof(Folder)))??root;
   var ffmpeg=OperatingSystem.IsWindows()?Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!,"ffmpeg.exe"):"/bin/ffmpeg";
   var start=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardError=true,RedirectStandardOutput=true};
   foreach(var arg in new[]{"-hide_banner","-loglevel","error","-f","lavfi","-i","sine=frequency=440:duration=1","-t","1","-c:a","libmp3lame","-metadata","title=DiscoverySong_"+request.Owner,"-metadata","artist="+request.Owner.ToUpperInvariant()+"Artist_Private","-metadata","album_artist="+request.Owner.ToUpperInvariant()+"AlbumArtist_Private","-metadata","genre=DiscoveryMusicGenre_"+request.Owner,"-metadata","date=2004","-y",audioPath}) start.ArgumentList.Add(arg);
   using var process=Process.Start(start)!;var error=process.StandardError.ReadToEnd();process.WaitForExit();
   if(process.ExitCode!=0)throw new InvalidOperationException("Synthetic audio generation failed");
  } else File.Copy(source.Path,audioPath,true);
  var audio=new Audio {Id=request.SeparateLibrary?_library.GetNewItemId(audioPath,typeof(Audio)):Guid.NewGuid(),Name="DiscoverySong_"+request.Owner,Parent=(Folder)parent,ParentId=parent.InternalId,Path=audioPath,Artists=new[]{request.Owner.ToUpperInvariant()+"Artist_Private","SharedArtist_PublicAndPrivate"},AlbumArtists=new[]{request.Owner.ToUpperInvariant()+"AlbumArtist_Private"},Genres=new[]{"DiscoveryMusicGenre_"+request.Owner,"DiscoverySharedMusicGenre"},ProductionYear=2004};
  var create=_library.GetType().GetMethods().Single(m=>m.Name=="CreateItems" && m.GetParameters().Length==6);
  create.Invoke(_library,new object?[]{new List<BaseItem>{audio},parent,new MetadataRefreshOptions(_files),new BaseItem[]{root},true,CancellationToken.None});
  _library.UpdateItem(audio,parent,ItemUpdateType.MetadataEdit);
  if(request.Owner!="p") {
   var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin");var flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
   object New(string name)=>Activator.CreateInstance(asm.GetType("Emby.YouTubePlugin."+name,true)!,flags,null,new object[]{Path.Combine(Path.GetDirectoryName(FixturePlugin.StatePath)!,"youtube-personal")},null)!;
   var store=New("PersonalYouTubeStore");var user=_users.GetUserByName("native-privacy-fixture-"+request.Owner);
   var prepared=store.GetType().GetMethod("Prepare",flags)!.Invoke(store,new object[]{user.Id})!;
   var ledger=New("PersonalYouTubeNativeBindings");var type=ledger.GetType().GetNestedType("NativeItem",BindingFlags.NonPublic)!;
   var nativeItems=request.SeparateLibrary?new[]{audio,root,parent}.DistinctBy(item=>item.InternalId).ToArray():new BaseItem[]{audio};
   var pairs=Array.CreateInstance(type,nativeItems.Length);
   for(var i=0;i<nativeItems.Length;i++)pairs.SetValue(Activator.CreateInstance(type,new object[]{nativeItems[i].InternalId,nativeItems[i].Id}),i);
   if(!(bool)ledger.GetType().GetMethod("Register",flags)!.Invoke(ledger,new[]{prepared,pairs})!)throw new Exception("Synthetic binding failed");
  }
  return new{Id=audio.InternalId.ToString(),audio.Name,Root=root.InternalId.ToString(),request.SeparateLibrary};
 }
}
