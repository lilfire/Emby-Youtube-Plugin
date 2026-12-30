using Emby.YouTubePlugin;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Binding=Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Binding;
using NativeItem=Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;
var path=Directory.CreateTempSubdirectory("scope-grouped-check-").FullName;
var rows=new List<object>();void Check(string label,bool pass){rows.Add(new{Label=label,Pass=pass});if(!pass)throw new Exception(label);}
var times=new List<object>();
try {
 var scopes=new PersonalYouTubePrivateScopes(path);var a=Guid.NewGuid();var b=Guid.NewGuid();var collection=Guid.NewGuid();var ga=Guid.NewGuid();var gb=Guid.NewGuid();
 var bindings=Enumerable.Range(1,4096).Select(i=>new Binding(i<=2048?a:b,collection,i<=2048?ga:gb,i,Guid.NewGuid())).ToArray();
 var root=new NativeItem(5000,Guid.NewGuid());var entry=new PersonalYouTubePublicationJournal.Entry(a,collection,ga,1,"Active",root,root.ItemId);
 var entries=new[]{entry};
 var next=scopes.Reconcile(bindings.Reverse().Concat(bindings.Take(5)).ToArray(),entries);
 Check("All aliases and journal root retained",next.Numbers.ToHashSet().SetEquals(bindings.Select(x=>x.InternalId).Append(root.InternalId)));
 Check("Every GUID retained",next.Guids.ToHashSet().SetEquals(bindings.Select(x=>x.ItemId).Append(root.ItemId)));
 var file=Path.Combine(path,"private-source-scopes.json");var marker=Path.Combine(path,"private-source-scopes.required");var bytes=File.ReadAllBytes(file);var integrity=File.ReadAllBytes(marker);
 var stamp=File.GetLastWriteTimeUtc(file);
 for(int i=0;i<3;i++){var watch=Stopwatch.StartNew();next=scopes.Reconcile(bindings,entries);watch.Stop();times.Add(new{Aliases=bindings.Length,Milliseconds=watch.Elapsed.TotalMilliseconds});}
 Check("Repeated unchanged reconcile preserves exact bytes and marker",bytes.SequenceEqual(File.ReadAllBytes(file))&&integrity.SequenceEqual(File.ReadAllBytes(marker)));
 Check("Unchanged reconcile performs no file replacement",stamp==File.GetLastWriteTimeUtc(file));
 var conflicting=bindings.Append(bindings[0] with{OwnerUserId=b}).ToArray();bool denied=false;
 try{scopes.Reconcile(conflicting,entries);}catch(InvalidDataException){denied=true;}
 Check("Within-generation owner conflict rejected atomically",denied&&bytes.SequenceEqual(File.ReadAllBytes(file))&&integrity.SequenceEqual(File.ReadAllBytes(marker)));
 denied=false;try{scopes.Reconcile(new[]{bindings[0] with{CollectionId=Guid.NewGuid()}},entries);}catch(InvalidDataException){denied=true;}
 Check("Persisted collection conflict rejected atomically",denied&&bytes.SequenceEqual(File.ReadAllBytes(file)));
 next=new PersonalYouTubePrivateScopes(path).Reconcile(Array.Empty<Binding>(),Array.Empty<PersonalYouTubePublicationJournal.Entry>());
 Check("Restart and absent live bindings cannot erase historic aliases",next.Numbers.ToHashSet().SetEquals(bindings.Select(x=>x.InternalId).Append(root.InternalId)));
 File.WriteAllBytes(marker,new byte[]{1});denied=false;try{scopes.Reconcile(bindings,entries);}catch(InvalidDataException){denied=true;}
 Check("Integrity mismatch still fails closed",denied);
}finally{Directory.Delete(path,true);}
Check("Synthetic state removed",!Directory.Exists(path));
File.WriteAllText(args[0],JsonSerializer.Serialize(new{Completed=true,Scope="Production PrivateScopes; synthetic ledger/journal records; no native server or Google",PluginSHA256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Plugin).Assembly.Location))),Observations=rows,Timing=times},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"Scope checks: {rows.Count}");
