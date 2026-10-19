using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/DiscoveryPersonScale", "GET,POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryPersonScale : IReturn<object> {
 public long RootKey {get;set;} public int Count {get;set;}
 public bool DetachOwner {get;set;}
 internal static Task? Work; internal static string State="Idle", Error=""; internal static int Actual;
}
public sealed partial class FixtureService {
 public object Get(DiscoveryPersonScale request)=>new{State=DiscoveryPersonScale.State,Error=DiscoveryPersonScale.Error,Count=DiscoveryPersonScale.Actual};
 public object Post(DiscoveryPersonScale request) {
  var root=_library.GetItemById(request.RootKey);
  if(request.DetachOwner) {
   if(root is not Folder || root.Name!="Private Native Fixture a")throw new ArgumentException("Synthetic A only");
   var items=_library.GetItemList(new InternalItemsQuery{Recursive=true,AncestorIds=new[]{root.InternalId},IncludeItemTypes=new[]{"Movie"}});
   foreach(var item in items)_library.UpdatePeople(item,new List<PersonInfo>{new(){Name="ScaleReplacedPerson_a",Type=PersonType.Actor}},false);
   return new{Updated=items.Length};
  }
  if(root is not Folder || root.Name!="Public Inventory Fixture" || request.Count<1 || request.Count>65000 || DiscoveryPersonScale.Work!=null)throw new ArgumentException("Synthetic public person scale only");
  var sources=_library.GetItemList(new InternalItemsQuery{Recursive=true,AncestorIds=new[]{root.InternalId},IncludeItemTypes=new[]{"Movie"}});
  if(sources.Length<(request.Count+999)/1000 || sources.Any(source=>source.Path==null || !source.Path.Contains(Path.Combine("verification","PersonalChannels","bin","native-client","public")+Path.DirectorySeparatorChar)))throw new ArgumentException("Synthetic sources only; at most 1,000 people per movie");
  DiscoveryPersonScale.State="Running";
  DiscoveryPersonScale.Work=Task.Run(()=>{
   try {
    for(var offset=0;offset<request.Count;offset+=1000) {
     var source=sources[offset/1000];
     var people=_library.GetItemPeople(source);
     people.AddRange(Enumerable.Range(offset,Math.Min(1000,request.Count-offset)).Select(i=>new PersonInfo{Name="ScalePerson_"+i.ToString("D6"),Type=PersonType.Actor}));
     _library.UpdatePeople(source,people,false);
     DiscoveryPersonScale.Actual+=_library.GetItemPeople(source).Count(p=>p.Name.StartsWith("ScalePerson_",StringComparison.Ordinal));
    }
    DiscoveryPersonScale.State="Ready";
   } catch(Exception error){DiscoveryPersonScale.Error=error.GetType().Name;DiscoveryPersonScale.State="Failed";}
  });
  return new{Started=true,Count=request.Count};
 }
}
