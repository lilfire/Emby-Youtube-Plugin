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
 IEnumerable<Mono.Cecil.TypeDefinition> All(IEnumerable<Mono.Cecil.TypeDefinition> ts) => ts.SelectMany(t => new[]{t}.Concat(All(t.NestedTypes)));
 foreach(var t in All(m.Types)) foreach(var x in t.Methods.Where(x=>x.HasBody && (new[]{"MoviesService","YearsService","YearsService`1","YearService","TagService","OfficialRatingService","PersonsService","BaseItemsByNameService`1"}.Contains(t.Name) || x.Name.Contains("Recommendation") || x.Name.Contains("Years") || x.Name.Contains("OfficialRatings") || x.Name.Contains("People") || x.Name=="GetNameIdPairs" || (x.Name=="GetItems" && t.Name=="Folder") || x.Name=="GetPersons" || t.FullName.Contains("MoviesService/") || t.Name.Contains("Year") || x.Name.Contains("QueryPeopleInTransaction") || t.FullName.Contains("PersonsService/")))) {
 var hash=Convert.ToHexString(SHA256.HashData(pe.GetMethodBody(md.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(x.MetadataToken.ToInt32())).RelativeVirtualAddress).GetILBytes()!));
 rows.Add(new{Method=x.FullName,Hash=hash,Instructions=x.Body.Instructions.Select(i=>i.ToString()).ToArray()});
 }
 foreach(var t in m.Types.Where(t=>t.Name.Contains("Recommendation") || t.Name=="GetYears" || t.Name=="GetOfficialRatings" || t.Name.Contains("Person") || t.Name=="InternalItemsQuery")) rows.Add(new{Type=t.FullName,Properties=t.Properties.Select(p=>p.FullName).ToArray()});
}
File.WriteAllText(args[1],JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));




