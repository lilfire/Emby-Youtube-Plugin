using HarmonyLib;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/DiscoverySeed", "POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoverySeed : IReturn<object> { public long RootKey { get; set; } public string Owner { get; set; }=""; }
public sealed partial class FixtureService {
 public object Post(DiscoverySeed request) {
  if(!DiscoveryDiagnostic.Installed) {
   var c=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Server.Implementations.Services.ServiceController")).Single(t=>t!=null)!;
   new Harmony("isolated-discovery-diagnostics").Patch(c.GetMethod("Execute",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)!,finalizer:new HarmonyMethod(typeof(DiscoveryDiagnostic),nameof(DiscoveryDiagnostic.Capture)){priority=1000});
   foreach(var m in _library.GetType().GetMethods().Where(m=>m.Name is "GetItemsResult" or "GetItemList" && m.GetParameters().FirstOrDefault()?.ParameterType==typeof(InternalItemsQuery)))
    new Harmony("isolated-discovery-diagnostics").Patch(m,postfix:new HarmonyMethod(typeof(DiscoveryDiagnostic),nameof(DiscoveryDiagnostic.Items)));
   DiscoveryDiagnostic.Installed=true;
  }
  if(request.Owner is not ("a" or "b" or "p")) throw new ArgumentException("Synthetic owner only");
  var root=_library.GetItemById(request.RootKey);
  if(root is not Folder || root.Name!=(request.Owner=="p"?"Public Inventory Fixture":"Private Native Fixture "+request.Owner)) throw new ArgumentException("Synthetic root only");
  var items=_library.GetItemList(new InternalItemsQuery{Recursive=true,AncestorIds=new[]{root.InternalId},IncludeItemTypes=new[]{"Movie"}});
  foreach(var item in items) {
   if(item.Path==null || !item.Path.Contains(Path.Combine("verification","PersonalChannels","bin","native-client",request.Owner=="p"?"public":request.Owner)+Path.DirectorySeparatorChar)) throw new ArgumentException("Synthetic path only");
   item.ProductionYear=request.Owner=="a"?2001:request.Owner=="b"?2002:2003;
   item.OfficialRating="DiscoveryRating_"+request.Owner;
   item.Genres=new[]{"DiscoverySharedGenre","DiscoverySharedGenre2","DiscoverySharedGenre3"}; item.CommunityRating=8;
   item.ProviderIds["Imdb"]="tt"+item.InternalId.ToString("D7");
   _library.UpdatePeople(item,new List<PersonInfo>{new(){Name="DiscoveryPerson_"+request.Owner,Type=PersonType.Actor},new(){Name="DiscoveryDirector_"+request.Owner,Type=PersonType.Director},new(){Name="DiscoverySharedPerson",Type=PersonType.Actor}},true);
   _library.UpdateItem(item,item.Parent,ItemUpdateType.MetadataEdit);
  }
  return new{Updated=items.Length};
 }
}

[Route("/PersonalChannelsFixture/DiscoveryDiagnostic", "GET")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryDiagnostic : IReturn<object> {
 internal static bool Installed; internal static string Error=""; internal static object? Result;
 internal static readonly System.Collections.Concurrent.ConcurrentQueue<object> SimilarResults=new();
 public static void Items(object __result,InternalItemsQuery __0) {
  if(__0.SimilarTo!=null) {
   var values=__result is BaseItem[] b?b:(__result as MediaBrowser.Model.Querying.QueryResult<BaseItem>)?.Items;
   SimilarResults.Enqueue(new{Seed=__0.SimilarTo.Name,Genres=__0.SimilarTo.Genres,__0.IncludeItemTypes,__0.EnableGroupByMetadataKey,Count=values?.Length});
   while(SimilarResults.Count>100)SimilarResults.TryDequeue(out _);
  }
  if(__0.GroupBy.Length==0)return;
  var items=__result is BaseItem[] a?a:(__result as MediaBrowser.Model.Querying.QueryResult<BaseItem>)?.Items;
  Result=new {__0.GroupBy,__0.IncludeItemTypes,Fields=__0.DtoOptions.Fields.Select(f=>f.ToString()).ToArray(),Items=items?.Select(x=>new{x.Name,x.ProductionYear,x.OfficialRating}).ToArray()};
 }
 public static Exception? Capture(Exception? __exception) {if(__exception!=null) Error=__exception.ToString(); return __exception;}
}
public sealed partial class FixtureService {public object Get(DiscoveryDiagnostic request)=>new{DiscoveryDiagnostic.Error,DiscoveryDiagnostic.Result,Similar=DiscoveryDiagnostic.SimilarResults.ToArray()};}
