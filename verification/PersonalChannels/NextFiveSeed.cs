using MediaBrowser.Controller.Library;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/NextFiveSeed", "POST")]
[Authenticated(Roles="Admin")]
public sealed class NextFiveSeed : IReturn<object> { public string OwnerUserId {get;set;}=""; public long RootKey {get;set;} public int Count {get;set;}=4; public string MediaKind {get;set;}="Movie"; public bool PreparePublic {get;set;} public bool Public {get;set;} }
public sealed partial class FixtureService {
 public object Post(NextFiveSeed request) {
  var root=_library.GetItemById(request.RootKey); var user=_users.GetUserById(request.OwnerUserId);
  if (user==null || user.Policy.IsAdministrator || user.Name is not ("native-privacy-fixture-a" or "native-privacy-fixture-b") || root is not Folder || root.Name!=(request.Public?"Public Inventory Fixture":"Private Native Fixture "+user.Name[^1]) || request.Count<1 || request.Count>2000) throw new ArgumentException("Isolated synthetic roots only");
  if(request.PreparePublic) {
   var publicItem=_library.GetItemList(new InternalItemsQuery{Recursive=true,IncludeItemTypes=new[]{"Movie"}}).Single(x=>x.Name=="PublicInventoryVideo");
   if(publicItem.Path==null || !publicItem.Path.Contains(Path.Combine("native-client","public")+Path.DirectorySeparatorChar)) throw new ArgumentException("Synthetic public source only");
   publicItem.Genres=new[]{"NextFiveSharedGenre","NextFiveSharedGenre2"}; publicItem.Tags=new[]{"NextFiveSharedTag"}; publicItem.Studios=new[]{"NextFiveSharedStudio"};
   _library.UpdateItem(publicItem,publicItem.Parent,ItemUpdateType.MetadataEdit); return new{Prepared=true};
  }
  var owner=request.Public?'p':user.Name[^1]; var source=_library.GetItemList(new InternalItemsQuery{Recursive=true,AncestorIds=new[]{root.InternalId}}).Single(x=>x.Name==(request.Public?"PublicInventoryVideo":"PrivateNativeVideo_"+owner+"_client"));
  if (source.Path==null || !source.Path.Contains(Path.Combine("verification","PersonalChannels","bin","native-client",request.Public?"public":owner.ToString())+Path.DirectorySeparatorChar)) throw new ArgumentException("Synthetic paths only");
  if(request.MediaKind is not ("Movie" or "Trailer" or "LiveTvProgram"))throw new ArgumentException("Synthetic media kinds only");
  var items=Enumerable.Range(0,request.Count).Select(i=>{
   BaseItem item=request.MediaKind switch {"Trailer"=>new Trailer(),"LiveTvProgram"=>new MediaBrowser.Controller.LiveTv.LiveTvProgram(),_=>new Movie()};
   item.Id=Guid.NewGuid();item.Name=request.MediaKind=="Movie"?$"NextFive_{owner}_{i:D5}":$"NextFive_{owner}_{request.MediaKind}_{i:D5}";
   item.Path=Path.Combine(Path.GetDirectoryName(source.Path)!, $"NextFive_{owner}_{Guid.NewGuid():N}.mp4");item.ParentId=source.ParentId;
   item.Genres=new[]{"NextFiveSharedGenre","NextFiveSharedGenre2"};item.Tags=new[]{"NextFiveSharedTag"};item.Studios=new[]{"NextFiveSharedStudio"};item.ProductionYear=2020;item.CommunityRating=8;item.DateCreated=DateTime.UtcNow;
   return item;
  }).ToList();
  var parent=_library.GetItemById(source.ParentId);
  foreach(var item in items) { item.Parent=(Folder)parent; File.Copy(source.Path,item.Path); }
  var create=_library.GetType().GetMethods().Single(m=>m.Name=="CreateItems" && m.GetParameters().Length==6);
  create.Invoke(_library,new object?[]{items,parent,new MetadataRefreshOptions(_files),new BaseItem[]{root},true,CancellationToken.None});
  foreach(var item in items) _library.UpdateItem(item,parent,ItemUpdateType.MetadataEdit);
  if(request.Public) return new{Registered=false,Items=items.Select(i=>new {Id=i.InternalId.ToString(),Guid=i.Id.ToString("N"),i.Name}).ToArray()};
  var asm=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin"); var flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
  object New(string name)=>Activator.CreateInstance(asm.GetType("Emby.YouTubePlugin."+name,true)!,flags,null,new object[]{Path.Combine(Path.GetDirectoryName(FixturePlugin.StatePath)!,"youtube-personal")},null)!;
  var store=New("PersonalYouTubeStore"); var prepared=store.GetType().GetMethod("Prepare",flags)!.Invoke(store,new object[]{user.Id})!;
  var ledger=New("PersonalYouTubeNativeBindings"); var type=ledger.GetType().GetNestedType("NativeItem",BindingFlags.NonPublic)!;
  var pairs=Array.CreateInstance(type,items.Count); for(int i=0;i<items.Count;i++) pairs.SetValue(Activator.CreateInstance(type,new object[]{items[i].InternalId,items[i].Id}),i);
  var registered=(bool)ledger.GetType().GetMethod("Register",flags)!.Invoke(ledger,new[]{prepared,pairs})!;
  return new{Registered=registered,Items=items.Select(i=>new {Id=i.InternalId.ToString(),Guid=i.Id.ToString("N"),i.Name}).ToArray()};
 }
}




