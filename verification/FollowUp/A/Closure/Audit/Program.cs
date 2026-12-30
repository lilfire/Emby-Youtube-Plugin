using Mono.Cecil;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
if(args[0]=="--routes") {RouteGraph.Run(args[1],args[2]);return;}
if(args[0]=="--harmony") {
 var results=new List<object>();
 foreach(var framework in new[]{"net6.0","net8.0"}) {
  using var module=Mono.Cecil.ModuleDefinition.ReadModule(Path.Combine(args[1],framework,"0Harmony.dll"));
  IEnumerable<Mono.Cecil.TypeDefinition> Flatten(IEnumerable<Mono.Cecil.TypeDefinition> ts)=>ts.SelectMany(t=>new[]{t}.Concat(Flatten(t.NestedTypes)));
  foreach(var type in Flatten(module.Types).Where(t=>t.FullName.Contains("CoreCLR/V60") || t.FullName.Contains("Core80Runtime")))
   foreach(var method in type.Methods.Where(m=>m.HasBody && (m.Name.Contains("InvokeCompileMethod") || m.Name.Contains("CompileMethodHook") || m.Name.Contains("CreateCompileMethod"))))
    results.Add(new{Framework=framework,Method=method.FullName,Instructions=method.Body.Instructions.Select(i=>i.ToString()).ToArray()});
 }
 File.WriteAllText(args[2],JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));return;
}
var dir=Path.GetFullPath(args[0]);
var rows=new List<object>();
foreach(var file in new[]{"Emby.Api.dll","Emby.Server.Implementations.dll","MediaBrowser.Controller.dll","Emby.Server.MediaEncoding.dll","MediaBrowser.Model.dll"}) {
 using var m=Mono.Cecil.ModuleDefinition.ReadModule(Path.Combine(dir,file));
 using var pe=new PEReader(File.OpenRead(Path.Combine(dir,file))); var md=pe.GetMetadataReader();
 IEnumerable<Mono.Cecil.TypeDefinition> All(IEnumerable<Mono.Cecil.TypeDefinition> ts) => ts.SelectMany(t => new[]{t}.Concat(All(t.NestedTypes)));
 foreach(var t in All(m.Types)) foreach(var x in t.Methods.Where(x=>x.HasBody && (new[]{"GetAudioCodecs","GetVideoCodecs","GetSubtitleCodecs","GetAudioLayouts","GetStreamLanguages","GetExtendedVideoTypes","GetDistinctMediaStreamValues","GetMediaStreamValuesFromItemQuery","SaveMediaStreams"}.Contains(x.Name) || t.FullName.Contains("ContentService") || t.FullName.Contains("LibraryService") || t.FullName.Contains("MoviesService") || t.FullName.Contains("PlaystateService") || t.FullName.Contains("UpdateUserData") || t.FullName.Contains("EncodingOptions") || t.FullName.Contains("UserViews") || t.FullName.Contains("UserViewManager") || t.FullName.Contains("Playlist") || t.FullName.Contains("UserLibraryService") || t.FullName.Contains("Refresh") || t.FullName.Contains("UserItemRating") || t.FullName.Contains("BaseApiService") || (t.Name=="Folder" && (x.Name=="AddChild" || x.Name=="GetItems" || x.Name=="GetChildren")) || x.Name.Contains("Share") || x.Name=="SaveListItems" || x.Name.Contains("ListItems") || t.FullName.Contains("LibraryManager/<AddListItems>") || x.Name=="SetParent" || x.Name=="GetNewItemId"))) {
 var hash=Convert.ToHexString(SHA256.HashData(pe.GetMethodBody(md.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(x.MetadataToken.ToInt32())).RelativeVirtualAddress).GetILBytes()!));
 rows.Add(new{Method=x.FullName,Hash=hash,MaxStack=x.Body.MaxStackSize,InitLocals=x.Body.InitLocals,Locals=x.Body.Variables.Select(v=>v.VariableType.FullName).ToArray(),Handlers=x.Body.ExceptionHandlers.Select(e=>new{Kind=e.HandlerType.ToString(),CatchType=e.CatchType?.FullName,TryStart=e.TryStart?.Offset,TryEnd=e.TryEnd?.Offset,HandlerStart=e.HandlerStart?.Offset,HandlerEnd=e.HandlerEnd?.Offset,FilterStart=e.FilterStart?.Offset}).ToArray(),Instructions=x.Body.Instructions.Select(i=>i.ToString()).ToArray()});
 }
 foreach(var t in m.Types.Where(t=>t.Name=="IItemRepository" || t.Name=="ILibraryManager" || t.Name=="UserItemShareQuery")) rows.Add(new{Contract=t.FullName,Methods=t.Methods.Select(x=>x.FullName).ToArray(),Properties=t.Properties.Select(x=>x.FullName).ToArray()});
 foreach(var e in m.Types.Where(t=>t.Name=="ItemLinkType" || t.Name=="RecommendationType")) rows.Add(new{Enum=e.FullName,Fields=e.Fields.Select(f=>new{f.Name,f.Constant}).ToArray()});
 foreach(var t in m.Types.Where(t=>new[]{"UpdateUserItemAccess","LeaveSharedItems","SaveHomeSection","DeleteHomeSections","MoveHomeSections","MediaStream","ExtendedVideoTypes"}.Contains(t.Name) || t.FullName.Contains("ContentService") || t.FullName.Contains("LibraryService") || t.FullName.Contains("MoviesService") || t.FullName.Contains("PlaystateService") || t.FullName.Contains("UpdateUserData") || t.FullName.Contains("EncodingOptions") || t.FullName.Contains("UserViews") || t.FullName.Contains("Playlist") || t.FullName.Contains("UserItemRating") || t.FullName.Contains("Refresh"))) rows.Add(new{Type=t.FullName,Properties=t.Properties.Select(p=>p.FullName).ToArray(),Fields=t.Fields.Select(f=>f.FullName).ToArray()});
}
File.WriteAllText(args[1],JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));




