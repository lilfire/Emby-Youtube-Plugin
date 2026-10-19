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
 foreach(var t in All(m.Types)) foreach(var x in t.Methods.Where(x=>x.HasBody && (new[]{"ArtistsService","MusicGenresService","MusicGenreService","MoviesService","YearsService","YearsService`1","YearService","TagService","OfficialRatingService","PersonsService","BaseItemsByNameService`1"}.Contains(t.Name) || x.Name.Contains("Recommendation") || x.Name.Contains("Years") || x.Name.Contains("OfficialRatings") || x.Name.Contains("People") || x.Name.Contains("Artist") || x.Name.Contains("MusicGenre") || x.Name=="GetNameIdPairs" || (x.Name=="GetItems" && t.Name=="Folder") || x.Name=="GetPersons" || t.FullName.Contains("MoviesService/") || t.Name.Contains("Year") || x.Name.Contains("QueryPeopleInTransaction") || x.Body.Instructions.Any(i=>i.Operand is MethodReference mr && mr.Name=="get_SimilarTo") || x.Name.Contains("MetadataKey") || x.Name=="GetCollectionFolders" || x.Name=="GetCollectionFolderIds" || x.Name=="GetItemsInternal" || x.Name=="GetPerson" || x.Name.Contains("Similar") || t.FullName.Contains("PersonsService/")))) {
 var hash=Convert.ToHexString(SHA256.HashData(pe.GetMethodBody(md.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(x.MetadataToken.ToInt32())).RelativeVirtualAddress).GetILBytes()!));
 rows.Add(new{Method=x.FullName,Hash=hash,MaxStack=x.Body.MaxStackSize,InitLocals=x.Body.InitLocals,Locals=x.Body.Variables.Select(v=>v.VariableType.FullName).ToArray(),Handlers=x.Body.ExceptionHandlers.Select(e=>new{Kind=e.HandlerType.ToString(),CatchType=e.CatchType?.FullName,TryStart=e.TryStart?.Offset,TryEnd=e.TryEnd?.Offset,HandlerStart=e.HandlerStart?.Offset,HandlerEnd=e.HandlerEnd?.Offset,FilterStart=e.FilterStart?.Offset}).ToArray(),Instructions=x.Body.Instructions.Select(i=>i.ToString()).ToArray()});
 }
 foreach(var e in m.Types.Where(t=>t.Name=="ItemLinkType")) rows.Add(new{Enum=e.FullName,Fields=e.Fields.Select(f=>new{f.Name,f.Constant}).ToArray()});
 foreach(var t in m.Types.Where(t=>t.Name.Contains("Recommendation") || t.Name=="GetYears" || t.Name=="GetOfficialRatings" || t.Name.Contains("Person") || t.Name=="InternalItemsQuery" || t.Name=="BaseItem" || t.Name=="PersonInfo" || t.Name=="InternalPeopleQuery" || t.Name=="MusicArtist" || t.Name=="LibraryManager")) rows.Add(new{Type=t.FullName,Properties=t.Properties.Select(p=>p.FullName).ToArray(),Fields=t.Fields.Select(f=>f.FullName).ToArray()});
}
File.WriteAllText(args[1],JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));




