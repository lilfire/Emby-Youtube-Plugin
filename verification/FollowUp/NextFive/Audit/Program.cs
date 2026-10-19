using Mono.Cecil;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
var dir=Path.GetFullPath(args[0]);
var rows=new List<object>();
foreach(var file in new[]{"Emby.Api.dll","Emby.Server.Implementations.dll","MediaBrowser.Controller.dll"}) {
 using var m=Mono.Cecil.ModuleDefinition.ReadModule(Path.Combine(dir,file));
 using var pe=new PEReader(File.OpenRead(Path.Combine(dir,file))); var md=pe.GetMetadataReader();
 foreach(var t in m.Types) foreach(var x in t.Methods.Where(x=>x.HasBody && (x.Name.Contains("Similar") || (t.Name=="LibraryManager" && x.Name=="CreateItems") || (t.Name=="LibraryService" && x.Name=="Get" && x.Parameters.Any(p=>p.ParameterType.Name.Contains("Similar")))))) {
 var hash=Convert.ToHexString(SHA256.HashData(pe.GetMethodBody(md.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(x.MetadataToken.ToInt32())).RelativeVirtualAddress).GetILBytes()!));
 rows.Add(new{Method=x.FullName,Hash=hash,Instructions=x.Body.Instructions.Select(i=>i.ToString()).ToArray()});
 }
 foreach(var t in m.Types.Where(t=>t.Name=="GetSimilarItems" || t.Name=="BaseGetSimilarItemsFromItem" || t.Name=="BaseItem")) rows.Add(new{Type=t.FullName,Properties=t.Properties.Select(p=>p.FullName).ToArray()});
}
File.WriteAllText(args[1],JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));

