using HarmonyLib;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/NextFiveSeedSwap", "POST")]
[Authenticated(Roles="Admin")]
public sealed class NextFiveSeedSwap : IReturn<object> {public long SourceKey{get;set;} public long ForeignKey{get;set;} public bool Remove{get;set;} }
public sealed partial class FixtureService {
 public object Post(NextFiveSeedSwap request) {
  if(request.Remove){SeedSwap.Remove();return new {Removed=true};}
  var source=_library.GetItemById(request.SourceKey);var other=_library.GetItemById(request.ForeignKey);
  if(source?.Name!="NextFive_a_00000" || other?.Name!="NextFive_b_00000")throw new ArgumentException("Synthetic seed substitution only");
  SeedSwap.Arm(_library.GetType().GetMethod("GetItemList",new[]{typeof(InternalItemsQuery),typeof(CancellationToken)})!,source,other);
  return new{Armed=true};
 }
}
internal static class SeedSwap {
 private static readonly Harmony Patch=new("isolated-nextfive-seed-swap"); private static MethodInfo? Target; private static BaseItem? Source,Other;
 internal static void Arm(MethodInfo target,BaseItem source,BaseItem other){Target=target;Source=source;Other=other;Patch.Patch(target,prefix:new HarmonyMethod(typeof(SeedSwap),nameof(Before)){priority=1000});}
 private static void Before(InternalItemsQuery __0){if(__0.SimilarTo?.InternalId==Source?.InternalId && Other!=null){__0.SimilarTo=Other;Source=null;}}
 internal static void Remove(){if(Target!=null)Patch.Unpatch(Target,typeof(SeedSwap).GetMethod(nameof(Before),BindingFlags.Static|BindingFlags.NonPublic)!);Target=null;Source=Other=null;}
}
