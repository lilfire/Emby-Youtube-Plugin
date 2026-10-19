using HarmonyLib;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/DiscoveryCache", "POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryCache : IReturn<object> {
 public string Mode {get;set;}="Off";
 internal static string Current="Off";
 internal static RecommendationDto[]? Cached;
 internal static int Hits;
 internal static bool Installed;
 public static bool Before(ref IEnumerable<RecommendationDto> __result) {
  if(Current!="Cached" || Cached==null)return true;
  Interlocked.Increment(ref Hits);__result=Cached;return false;
 }
 public static void After(ref IEnumerable<RecommendationDto> __result) {
  if(Current!="Capture")return;
  Cached=__result.ToArray();__result=Cached;
 }
}
public sealed partial class FixtureService {
 public object Post(DiscoveryCache request) {
  if(request.Mode is not ("Off" or "Capture" or "Cached"))throw new ArgumentException("Invalid fixture cache mode");
  if(!DiscoveryCache.Installed) {
   var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("Emby.Api.Movies.MoviesService")).Single(t=>t!=null)!;
   var method=type.GetMethod("GetRecommendationCategories",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!;
   new Harmony("isolated-native-recommendation-cache-adapter").Patch(method,prefix:new HarmonyMethod(typeof(DiscoveryCache),nameof(DiscoveryCache.Before)),postfix:new HarmonyMethod(typeof(DiscoveryCache),nameof(DiscoveryCache.After)));
   DiscoveryCache.Installed=true;
  }
  DiscoveryCache.Current=request.Mode;
  return new{Mode=DiscoveryCache.Current,Hits=DiscoveryCache.Hits,Items=DiscoveryCache.Cached?.Sum(c=>c.Items.Length)??0,Transport="Fixture cache shortcut of actual native recommendation DTOs; not a claim that Emby has this result cache"};
 }
}
