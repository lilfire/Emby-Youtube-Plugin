using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Services;
namespace PersonalChannelsFixture;
[Route("/PersonalChannelsFixture/DiscoveryMove", "POST")]
[Authenticated(Roles="Admin")]
public sealed class DiscoveryMove : IReturn<object>{public bool Restore{get;set;}}
public sealed partial class FixtureService{
 private static readonly object DiscoveryMoveLock=new();
 private static (long Id,long Parent,string Path)? DiscoveryOriginal;
 public object Post(DiscoveryMove request){
  lock(DiscoveryMoveLock){
   var items=_library.GetItemList(new InternalItemsQuery{Recursive=true});
   if(!request.Restore){
    if(DiscoveryOriginal!=null)throw new InvalidOperationException("Move already active");
    var item=items.Single(x=>x.Name=="NextFive_a_00000");var foreign=items.Single(x=>x.Name=="PrivateNativeVideo_b_client");
    if(item.Path==null || foreign.Path==null || !item.Path.Contains(Path.Combine("native-client","a")+Path.DirectorySeparatorChar) || !foreign.Path.Contains(Path.Combine("native-client","b")+Path.DirectorySeparatorChar))throw new ArgumentException("Synthetic sources only");
    DiscoveryOriginal=(item.InternalId,item.ParentId,item.Path);item.Parent=(Folder)_library.GetItemById(foreign.ParentId);item.ParentId=foreign.ParentId;item.Path=foreign.Path;
    _library.UpdateItem(item,item.Parent,ItemUpdateType.MetadataEdit);return new{Moved=true,Id=item.InternalId.ToString()};
   }
   if(DiscoveryOriginal==null)throw new InvalidOperationException("No active move");
   var old=DiscoveryOriginal.Value;var restored=_library.GetItemById(old.Id);restored.Parent=(Folder)_library.GetItemById(old.Parent);restored.ParentId=old.Parent;restored.Path=old.Path;
   _library.UpdateItem(restored,restored.Parent,ItemUpdateType.MetadataEdit);DiscoveryOriginal=null;
   return new{Restored=restored.ParentId==old.Parent && restored.Path==old.Path};
  }
 }
}
