using HarmonyLib;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/DiscoveryPatch", "POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryPatch : IReturn<object> {
 public string Mode {get;set;}="Conflict";
 public static bool Skip()=>false;
}
public sealed partial class FixtureService {
 public object Post(DiscoveryPatch request) {
  if(!_library.GetVirtualFolders().Any(f=>f.Name=="Public Inventory Fixture"))throw new ArgumentException("Isolated fixture only");
  var repository=_library.GetType().GetProperty("ItemRepository")!.GetValue(_library)!;
  var save=repository.GetType().GetMethod("SaveItems",new[]{typeof(List<BaseItem>),typeof(CancellationToken)})!;
  const string conflict="isolated-discovery-conflicting-prefix",owner="emby.youtubeplugin.private-source-barrier";
  var harmony=new Harmony(conflict);
  if(request.Mode=="Conflict")harmony.Patch(save,prefix:new HarmonyMethod(typeof(DiscoveryPatch),nameof(DiscoveryPatch.Skip)));
  else if(request.Mode=="ClearConflict")harmony.Unpatch(save,HarmonyPatchType.Prefix,conflict);
  else if(request.Mode=="Lose")harmony.Unpatch(save,HarmonyPatchType.Prefix,owner);
  else if(request.Mode=="Restore") {
   var type=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Emby.YouTubePlugin").GetType("Emby.YouTubePlugin.PersonalYouTubeNativeSourceBarrier",true)!;
   new Harmony(owner).Patch(save,prefix:new HarmonyMethod(type.GetMethod("BeforeMutation",BindingFlags.Static|BindingFlags.NonPublic)!){priority=800});
  } else throw new ArgumentException("Unknown isolated patch action");
  return ProductionBindingBridge.ItemListStatus();
 }
}
