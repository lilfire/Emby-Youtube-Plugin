using Emby.YouTubePlugin;
using System.Reflection;
using System.Text.Json;
using System.Security.Cryptography;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Data;
using MediaBrowser.Model.Entities;
using NativeItem=Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;
var path=Directory.CreateTempSubdirectory("metadata-reader-check-").FullName;
var expectNested=args.Length>1&&args[1]=="--expect-nested-reader";
var rows=new List<object>();void Check(string label,bool pass){rows.Add(new{Label=label,Pass=pass});if(!pass)throw new Exception(label);}
try {
 var journals = Path.Combine(path, "publication-owners");
 var emptyStamp = PersonalYouTubeSourceAuthorityStamp.Read(path, null);
 Directory.CreateDirectory(journals);
 var initializedStamp = PersonalYouTubeSourceAuthorityStamp.Read(path, null);
 Check("Publication journal directory changes source authority", emptyStamp != initializedStamp);
 var probe = Path.Combine(journals, Guid.NewGuid().ToString("N") + ".json");
 var renamed = Path.Combine(journals, Guid.NewGuid().ToString("N") + ".json");
 File.WriteAllText(probe, "{}");
 var originalStamp = PersonalYouTubeSourceAuthorityStamp.Read(path, null);
 File.Move(probe, renamed);
 Check("Reassigning a journal filename invalidates authority even with identical contents",
     originalStamp != PersonalYouTubeSourceAuthorityStamp.Read(path, null));
 File.Delete(renamed);
 Directory.Delete(journals);
 Check("Removing synthetic journals restores empty authority", emptyStamp == PersonalYouTubeSourceAuthorityStamp.Read(path, null));

 var owner=new User{Id=Guid.NewGuid(),Policy=new()};var foreign=new User{Id=Guid.NewGuid(),Policy=new()};
 var store=new PersonalYouTubeStore(path);var ledger=new PersonalYouTubeNativeBindings(path);
 var rootA=new CollectionFolder{InternalId=1,Id=Guid.NewGuid()};var rootB=new CollectionFolder{InternalId=2,Id=Guid.NewGuid()};
 var a=new Video{InternalId=3,Id=Guid.NewGuid(),ParentId=1};var b=new Video{InternalId=4,Id=Guid.NewGuid(),ParentId=2};
 var ga=new Genre{InternalId=5,Id=Guid.NewGuid(),Name="own-genre"};var gb=new Genre{InternalId=6,Id=Guid.NewGuid(),Name="foreign-genre"};
 // A binding classifies private media. It does not grant access without an
 // active journal entry for the same revision and the native root as parent.
 var journal = new PersonalYouTubePublicationJournal(path);
 foreach (var (user, root, video) in new[] { (owner, rootA, a), (foreign, rootB, b) })
 {
     store.Save(user.Id, 0, new[] { "UC" + new string('a', 22) }, null, false);
     var snapshot = store.Prepare(user.Id);
     var publication = journal.Begin(snapshot);
     root.Path = journal.MediaPath(publication);
     Directory.CreateDirectory(root.Path);
     video.Path = Path.Combine(root.Path, "video.mp4");
     var nativeRoot = new NativeItem(root.InternalId, root.Id);
     var nativeVideo = new NativeItem(video.InternalId, video.Id);
     if (!journal.ReserveRootIdentity(snapshot, root.Id))
         throw new InvalidOperationException("Fixture root reservation failed");
     ledger.Register(snapshot, new[] { nativeRoot, nativeVideo });
     Check($"Preparing source {video.InternalId} is private even to its owner",
         journal.DecideItem(nativeVideo, new[] { nativeRoot }, user.Id, video.Path)
             == PersonalYouTubeNativeBindings.Access.Denied);
     if (!journal.Activate(snapshot, nativeRoot))
         throw new InvalidOperationException("Fixture publication failed");
 }
 var library=DispatchProxy.Create<ILibraryManager,MetadataLibrary>();var adapter=(MetadataLibrary)library;
 adapter.Items=new BaseItem[]{rootA,rootB,a,b,ga,gb}.ToDictionary(x=>x.InternalId);
 var access=new PersonalYouTubeNativeAccess(path,library);
 // Empty inventory reproduces fresh tag witnesses and sources not materialized
 // in the earlier inventory. Parent and ownership resolution require native I/O.
 var context=access.CreateListContext(owner,new Dictionary<long,BaseItem>());
 var reproduced=false;
 try {
 var witnesses=new Dictionary<long,long>();var denied=context.DeniedMetadata(new BaseItem[]{ga,gb},CancellationToken.None,witnesses);
 Check("Visible owner metadata survives actual source/parent resolution",!denied.Contains(ga.InternalId)&&witnesses[ga.InternalId]==a.InternalId);
 Check("Foreign metadata is denied by production ownership",denied.SetEquals(new[]{gb.InternalId}));
 var reverse=access.CreateListContext(foreign,new Dictionary<long,BaseItem>());
 var reverseWitnesses = new Dictionary<long,long>();
 var reverseDenied = reverse.DeniedMetadata(new BaseItem[]{ga,gb}, CancellationToken.None, reverseWitnesses);
 Check("Reversing the authenticated owner reverses metadata and source visibility",
     reverseDenied.SetEquals(new[] { ga.InternalId }) && reverseWitnesses.Count == 1
     && reverseWitnesses[gb.InternalId] == b.InternalId);
 Check("No source/parent/link read nests inside a held pooled context",adapter.ReadsOutsideContext>0&&adapter.Nested==0&&!adapter.Held);
 Check("Repository filter still executes under its own live context",adapter.QueryReads>0);
 } catch(InvalidOperationException error) when(expectNested&&error.Message.StartsWith("Nested native reader")) {reproduced=true;}
 if(expectNested)Check("Baseline reproduces nested native read while pooled context is held",reproduced&&adapter.Nested==1);
}finally{Directory.Delete(path,true);}
Check("Synthetic state removed",!Directory.Exists(path));
File.WriteAllText(args[0],JsonSerializer.Serialize(new{Completed=true,BaselineReproduction=expectNested,Scope="Production metadata resolver with SDK pooled-context adapter; deterministic deadlock boundary regression, not native SQL",PluginSHA256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Plugin).Assembly.Location))),Observations=rows},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"Metadata checks: {rows.Count}");
public class MetadataContext:DispatchProxy {public Action? Released;protected override object? Invoke(MethodInfo? method,object?[]? args){if(method!.Name=="Dispose")Released!();return null;}}
public class MetadataLibrary:DispatchProxy {
 internal Dictionary<long,BaseItem> Items=new();internal bool Held;internal int ReadsOutsideContext,Nested,QueryReads;
 private void Outside(){if(Held){Nested++;throw new InvalidOperationException("Nested native reader behind a pending writer");}ReadsOutsideContext++;}
 protected override object? Invoke(MethodInfo? method,object?[]? args){switch(method!.Name){
 case "GetVirtualFolders":Outside();return new List<VirtualFolderInfo>();
 case "GetReadDataContext":if(Held)throw new Exception("Second pooled context");Held=true;var ctx=DispatchProxy.Create<IDataTransactionContext,MetadataContext>();((MetadataContext)ctx).Released=()=>Held=false;return ctx;
 case "GetInternalItemIds":if(!Held)throw new Exception("Query without context");QueryReads++;return new long[]{3,4};
 case "GetItemById":Outside();return Items.GetValueOrDefault((long)args![0]!);
 case "GetCollectionFolders":Outside();return Array.Empty<Folder>();
 case "GetItemLinks":Outside();return new List<(ItemLinkType,string,long)>{(ItemLinkType.Genres,"genre",(long)args![0]! == 3?5:6)};
 default:throw new NotSupportedException(method.Name);
 }}
}
