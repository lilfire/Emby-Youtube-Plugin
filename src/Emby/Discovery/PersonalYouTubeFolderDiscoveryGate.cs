using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeItemListGate
{
    private static QueryResult<BaseItemDto> FilterSectionPage(QueryResult<BaseItemDto> page,
        PersonalYouTubeNativeAccess.ListContext context, HashSet<long> denied)
    {
        var json = Plugin.ResolveService<IJsonSerializer>() ?? throw new ResourceNotFoundException("Items not found.");
        var visible = new List<BaseItemDto>();
        bool Blocked(string id) => context.SectionReferenceDenied(id, denied);
        foreach (var item in page.Items ?? throw new ResourceNotFoundException("Items not found."))
        {
            // Never mutate or write the provider's shared DTO. A denied
            // nested reference disqualifies its whole card, including titles.
            var snapshot = json.SerializeToString(item);
            if (PersonalYouTubeOutboundPayload.SectionItemDenied(snapshot, Blocked, context.SectionPathDenied)) continue;
            var copy = json.DeserializeFromString<BaseItemDto>(snapshot);
            if (string.IsNullOrWhiteSpace(copy?.Id) || Blocked(copy.Id)) continue;
            visible.Add(copy);
        }
        // The provider may have paged an unfiltered collection. Only the
        // entries actually checked here count towards a verified total.
        return new QueryResult<BaseItemDto> { Items = visible.ToArray(), TotalRecordCount = visible.Count };
    }

    private static bool ReferenceInInventory(string reference, IReadOnlyDictionary<long, BaseItem> inventory,
        HashSet<long> denied, IReadOnlySet<long>? omittedPersons)
    {
        bool Allowed(long id) => !denied.Contains(id) && omittedPersons?.Contains(id) != true;
        if (long.TryParse(reference, out var number)) return inventory.ContainsKey(number) && Allowed(number);
        return Guid.TryParse(reference, out var guid) && inventory.Values.Any(i => i.Id == guid && Allowed(i.InternalId));
    }
    private static object OptimizeFolderArray(IRequest request,object result)
        =>typeof(IHttpResultFactory).GetMethods().Single(m=>m.Name=="GetResult"&&m.IsGenericMethodDefinition&&m.GetParameters().Length==3)
            .MakeGenericMethod(result.GetType()).Invoke(_results,new object[]{request,result,new Dictionary<string,string>()})
            ??throw new ResourceNotFoundException("Items not found.");
    private static Func<bool> InstallFolderDiscovery(object harmony,Type harmonyType,Type methodType,MethodInfo patch,Dictionary<Type,PropertyInfo?> subjects)
    {
        var api=subjects.Keys.First().Assembly;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        string Hash(MethodInfo m)=>PersonalYouTubeNativeContractHash.Canonical(m);
        var expected=new Dictionary<string,(string Service,string Hash,string? Subject)> {
            ["Emby.Api.UserLibrary.GetHomeSections"]=("Emby.Api.UserLibrary.ContentService","DF8DC97BEEDD93F75ABA7CDC81DB2B6EDFB3666B5BC94094A5B11B5DE9EEC793","UserId"),
            ["Emby.Api.Library.GetMediaFolders"]=("Emby.Api.Library.LibraryService","CB7C6A48A880E4686EC74379269726FCFBFE23E43E9DF71D39E9F8D53D3093C7",null),
            ["Emby.Api.Library.GetSelectableMediaFolders"]=("Emby.Api.Library.LibraryService","B2631E9C126CAB9849E10258201A88C8A6CE61C91632714946437F8F4B5194E7",null),
            ["Emby.Api.Library.GetAncestors"]=("Emby.Api.Library.LibraryService","2DBA9F13F6AB6D44D1C613E04F5EDBB6C1CE255884FE6440F4889394C4707D90","UserId"),
            ["Emby.Api.UserLibrary.GetRootFolder"]=("Emby.Api.UserLibrary.UserLibraryService","C5D62EFDF9A00051CCF2FEB2CD8A7C9BA1EB56A3845AC293AF70DD15BC966875","UserId"),
            ["Emby.Api.UserLibrary.GetResumeItems"]=("Emby.Api.UserLibrary.ItemsService","0DB90C0DB090313020398516F9A4DC42768B7E7418F5C505049699F6F4CEDFB2","UserId"),
            ["Emby.Api.UserLibrary.GetSectionItems"]=("Emby.Api.UserLibrary.ContentService","D71F123AAC16BAFF13D879BFE9ED55677FE9905F51B41554881481471510EE83","UserId")
        };
        foreach(var pair in expected) {
            var dto=api.GetType(pair.Key,true)!;var handler=api.GetType(pair.Value.Service,true)!.GetMethod("Get",new[]{dto})!;
            if(Hash(handler)!=pair.Value.Hash)throw new InvalidDataException("Unsupported folder discovery handler.");
            var subject=pair.Value.Subject==null?null:dto.GetProperty(pair.Value.Subject)!;
            var subjectType=pair.Key is "Emby.Api.UserLibrary.GetRootFolder" or "Emby.Api.UserLibrary.GetResumeItems" or "Emby.Api.UserLibrary.GetSectionItems"?typeof(Guid):typeof(string);
            if(subject!=null&&(subject.PropertyType!=subjectType||!subject.CanWrite))throw new InvalidDataException();
            subjects.Add(dto,subject);
        }
        var content=api.GetType("Emby.Api.UserLibrary.ContentService",true)!;
        var sources=new[]{("GetHomeSections","7D00F9673E18A65BAE4BC9C7D4059BF86501CEB416EAE6D75E49765254023708"),("GetLegacyHomeSections","774E5B0CE743C9E448686EF10B06FEAAF661C1C6B33BC22C4B61424E668ED796")}
            .Select(p=>{var m=content.GetMethods(flags).Single(m=>m.Name==p.Item1&&m.IsPrivate);if(Hash(m)!=p.Item2||m.ReturnType!=typeof(List<Tuple<ContentSection,BaseItem>>))throw new InvalidDataException("Unsupported home section source.");return m;}).ToArray();
        var callback=typeof(PersonalYouTubeItemListGate).GetMethod(nameof(AfterHomeSources),BindingFlags.Static|BindingFlags.NonPublic)!;
        var children=typeof(Folder).GetMethod("GetChildren",new[]{typeof(InternalItemsQuery),typeof(CancellationToken)})!;
        if(Hash(children)!="54DD40DA0361072B312D78338224BD91074DBEAB296DDEF1F7AFF3D5111F7015")throw new InvalidDataException("Unsupported folder source.");
        var callbacks=sources.ToDictionary(source=>source,_=>callback);
        callbacks.Add(children,typeof(PersonalYouTubeItemListGate).GetMethod(nameof(AfterFolderChildren),BindingFlags.Static|BindingFlags.NonPublic)!);
        foreach(var pair in callbacks)patch.Invoke(harmony,new[]{pair.Key,null,Activator.CreateInstance(methodType,pair.Value),null,null});
        var verifyQueries=InstallQueryDiscovery(harmony,harmonyType,methodType,patch,subjects);
        return ()=>verifyQueries()&&callbacks.All(pair=>{
            var source=pair.Key;
            var info=harmonyType.GetMethod("GetPatchInfo",BindingFlags.Static|BindingFlags.Public)!.Invoke(null,new object[]{source});
            foreach(var field in new[]{"Prefixes","Postfixes","Transpilers","Finalizers"}) {
                if(info?.GetType().GetField(field)!.GetValue(info) is not System.Collections.IEnumerable entries)return false;
                var values=entries.Cast<object>().ToArray();
                if(field!="Postfixes"){if(values.Length!=0)return false;continue;}
                if(values.Length!=1||(string?)values[0].GetType().GetField("owner")!.GetValue(values[0])!=Owner||(MethodInfo?)values[0].GetType().GetProperty("PatchMethod")!.GetValue(values[0])!=pair.Value)return false;
            }
            return true;
        });
    }
    private static void AfterHomeSources(ref List<Tuple<ContentSection,BaseItem>> __result, MethodBase __originalMethod)
    {
        var scope=Current.Value;
        if(scope==null||InternalScan.Value!=0)return;
        if(!scope.Active||scope.Dto is not ("GetHomeSections" or "GetSectionItems")||scope.SourceStable?.Invoke(false)!=true||scope.ReferenceAllowed==null)throw new ResourceNotFoundException("Items not found.");
        var filtered=new List<Tuple<ContentSection,BaseItem>>();
        foreach(var tuple in __result) {
            if (tuple.Item2 != null && !(scope.HomeItemAllowed?.Invoke(tuple.Item2)
                ?? scope.ReferenceAllowed(tuple.Item2.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture)))) continue;
            var section=JsonSerializer.Deserialize<ContentSection>(JsonSerializer.Serialize(tuple.Item1))??throw new InvalidDataException();
            var parent=section.GetType().GetProperty("ParentId")?.GetValue(section) as string;
            if(!string.IsNullOrEmpty(parent)&&!scope.ReferenceAllowed(parent))continue;
            var parentDto=section.GetType().GetProperty("ParentItem")?.GetValue(section);
            if(parentDto!=null&&parentDto.GetType().GetProperty("Id")?.GetValue(parentDto) is string parentReference&&!scope.ReferenceAllowed(parentReference))continue;
            var excluded=section.GetType().GetProperty("ExcludedFolders");
            if(excluded?.GetValue(section) is string[] references)excluded.SetValue(section,references.Where(scope.ReferenceAllowed).ToArray());
            var query=section.GetType().GetProperty("Query")?.GetValue(section);
            var permitted=true;
            if(query!=null)foreach(var property in query.GetType().GetProperties().Where(p=>p.CanRead&&p.CanWrite)) {
                if(property.Name=="ParentId"&&property.GetValue(query) is string queryParent&&!string.IsNullOrEmpty(queryParent)&&!scope.ReferenceAllowed(queryParent))permitted=false;
                if(!property.Name.EndsWith("Ids",StringComparison.Ordinal)||property.GetValue(query) is not Array ids)continue;
                var values=ids.Cast<object>().Where(id=>scope.ReferenceAllowed(Convert.ToString(id,System.Globalization.CultureInfo.InvariantCulture)??"")).ToArray();
                // Empty native filters mean unrestricted. Reject the section
                // rather than broadening a configured private source query.
                if(values.Length!=ids.Length)permitted=false;
                var array=Array.CreateInstance(ids.GetType().GetElementType()!,values.Length);
                for(var i=0;i<values.Length;i++)array.SetValue(values[i],i);
                property.SetValue(query,array);
            }
            if(!permitted)continue;
            filtered.Add(Tuple.Create(section,tuple.Item2!));
        }
        var config = Plugin.Instance?.Options;
        if (config?.ShowLatestYouTubeOnHome == true && _channels != null
            && (YouTubeChannel.HasConfiguredSavedChannels(config.SavedItems)
                || scope.User != null && PersonalYouTubeJobs.Current?.Remote?.For(scope.User.Id) != null))
        {
            HomeSectionLayout.UseAutomaticRow(filtered, _channels);
            if (__originalMethod.Name == "GetLegacyHomeSections" && scope.DefaultLatestRoot is { } root
                && !filtered.Any(t => string.Equals(t.Item1.Id, HomeSectionLayout.CombinedId, StringComparison.OrdinalIgnoreCase))
                && scope.ReferenceAllowed(root.GetClientId()) && scope.HomeItemAllowed?.Invoke(root) != false)
                filtered.Add(new(HomeSectionLayout.BuildCombinedSection(root.GetClientId()), root));
        }
        scope.PersonalLatest?.Bind(filtered);
        scope.ContinueWatching?.BindSection(filtered);
        __result=filtered;
        // GetSectionItems may read the saved row before its item query.
        // Every reference above was checked against both exclusion sets.
        scope.Coverage.RecordWithType(scope.Forbidden, scope.OmittedPersons);
    }
    private static void AfterFolderChildren(ref BaseItem[] __result)
    {
        var scope=Current.Value;
        if(scope==null||InternalScan.Value!=0||scope.Dto is not ("GetMediaFolders" or "GetSelectableMediaFolders" or "GetRootFolder" or "GetAncestors"))return;
        if(!scope.Active||scope.SourceStable?.Invoke(false)!=true||scope.ReferenceAllowed==null)throw new ResourceNotFoundException("Items not found.");
        __result=__result.Where(item=>scope.ReferenceAllowed(item.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        scope.Coverage.Record(scope.Forbidden);
    }
}
