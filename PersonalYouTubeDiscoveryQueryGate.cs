using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Controller.Entities;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeItemListGate
{
    private static readonly HashSet<string> AdditionalQueryDtos=new(StringComparer.Ordinal) {
        "GetContainers","GetItemTypes","GetPrefixes","GetAudioCodecs","GetAudioLayouts",
        "GetStreamLanguages","GetExtendedVideoTypes","GetVideoCodecs","GetSubtitleCodecs"
    };
    private static Func<bool> InstallQueryDiscovery(object harmony,Type harmonyType,Type methodType,MethodInfo patch,Dictionary<Type,PropertyInfo?> subjects)
    {
        var api=subjects.Keys.First().Assembly;
        string Hash(MethodInfo method)=>Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
        var handlerHashes=new Dictionary<string,string> {
            ["GetContainers"]="EDDE9D3480F818F2536C7B08915CE964EDF8D59F89953111841F213059D044B6",
            ["GetItemTypes"]="77601FFC2A337655D02C9BEB7CE0D5178145DCF7393A358E19748EE2B4118472",
            ["GetPrefixes"]="57CE47DF2D508AE0500482B0288AD6E3E5E5C499A408875746379487E75A2F98",
            ["GetAudioCodecs"]="CB2F52775A175DABBAFF5BF1DF41A78411FC49C5CDB283FDBD2C7AFAB75F8A30",
            ["GetAudioLayouts"]="73BD550F72D62FA36B34967A00385670A42A92CB7F0FB669DE0D19E60DE45444",
            ["GetStreamLanguages"]="CCAF8899C5669E9AEBC2D0169AEB01C9F9C969CC6ED38C55DC12959AAF81B03D",
            ["GetExtendedVideoTypes"]="6C538673E1CE100585B71EB0CF12FA8B095FBB98B8BB58410FFE1D671E20B2C9",
            ["GetVideoCodecs"]="99AAF89C417050C521DCE80D3B3982DFD13CA80E95B7768A53DDFB6D2FFBF61F",
            ["GetSubtitleCodecs"]="A1057471127967FF71D0EECFCBC142366562AE1EE07160A8F9A20281078EE24F"
        };
        var service=api.GetType("Emby.Api.UserLibrary.TagService",true)!;
        foreach(var pair in handlerHashes) {
            var dto=api.GetType("Emby.Api.UserLibrary."+pair.Key,true)!;
            var handler=service.GetMethod("Get",new[]{dto})!;
            var user=dto.GetProperty("UserId")!;
            if(Hash(handler)!=pair.Value||user.PropertyType!=typeof(Guid)||!user.CanWrite)throw new InvalidDataException("Unsupported discovery query handler.");
            subjects.Add(dto,user);
        }
        var sourceHashes=new Dictionary<string,(string Library,string Repository)> {
            ["GetAudioCodecs"]=("7E77D2A7203F9D6EE6C0DDD314F1ACF7810A97E0C39AFD1BA7D271BB3D38C3E0","DD4D74C04DB95519A67FA796C3C348926417A11E81F59CBBA7C08583A42A5D98"),
            ["GetAudioLayouts"]=("81DFE75370BA9A94DDABD987A0D27F31EFC1CDEFCF7EF055DD227EEEB43E3254","560C742EEB3AEDC2B6011E59A90470B5B6CE91AA43EE5562AF1DE68A02168D5D"),
            ["GetStreamLanguages"]=("D625C3527F8F9A5BB11A873DC6136CE12ACEC5DD8BF760AD9266359D1079F396","A4C9BD7ECD4677EAA102E579DB82273DF6BF345A79BD83BFEEFBD740A893BEA7"),
            ["GetExtendedVideoTypes"]=("1FBA88A73D3FDDC1957FA50FEA997F80124FFEADE839E3A95ED84EFBEDFE360C","9ED8BF9D3D130CFED843B713AF83FC5A304A1AD9FF42D313BAE865959EEA4952"),
            ["GetVideoCodecs"]=("9D4EA375F8CF66746AB6CB371DE9087072E7D72637D40F326243D0369491E042","5937280DAE30305B9ACC7F2338C33B95218489A4164D012302B786C8C4B6E84B"),
            ["GetSubtitleCodecs"]=("1CDEF95921EF27833B07C5DB5125F18D6CBE8CD8A7CAB04E4825F82A80EAA7D4","224FDDB431A9FAEC2215E237997835F68009C59A06C31B603045E588BE9DB459")
        };
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        var repository=_library!.GetType().GetProperty("ItemRepository",flags)!.GetValue(_library)!;
        var sources=new List<MethodInfo>();
        foreach(var pair in sourceHashes) {
            var method=_library.GetType().GetMethods(flags).Single(m=>m.Name==pair.Key&&m.GetParameters().FirstOrDefault()?.ParameterType==typeof(InternalItemsQuery));
            var repo=repository.GetType().GetMethods(flags).Single(m=>m.Name==pair.Key&&m.GetParameters().FirstOrDefault()?.ParameterType==typeof(InternalItemsQuery));
            if(Hash(method)!=pair.Value.Library||Hash(repo)!=pair.Value.Repository)throw new InvalidDataException("Unsupported discovery query source.");
            sources.Add(method);
        }
        var sql=repository.GetType().GetMethod("GetMediaStreamValuesFromItemQuery",flags)!;
        // The audited Windows/Linux bodies have identical resolved IL,
        // locals, stack and exception regions; only metadata tokens differ.
        if(Hash(sql) is not ("D834A395F9D3C8F20C024C8FB718F1E68FC1041B67F3702D8621C67B2F8A942B" or "EFDA0A755E85BC137664B14B6BA75BF724142DAD3526BF3EA5AD96AB1D2BE082"))throw new InvalidDataException("Unsupported media stream SQL source.");
        var callback=typeof(PersonalYouTubeItemListGate).GetMethod(nameof(BeforeQuery),BindingFlags.Static|BindingFlags.NonPublic)!;
        foreach(var source in sources)patch.Invoke(harmony,new[]{source,Activator.CreateInstance(methodType,callback),null,null,null});
        return ()=>sources.All(source=>{
            var info=harmonyType.GetMethod("GetPatchInfo",BindingFlags.Static|BindingFlags.Public)!.Invoke(null,new object[]{source});
            foreach(var field in new[]{"Prefixes","Postfixes","Finalizers","Transpilers"}) {
                if(info?.GetType().GetField(field)!.GetValue(info) is not System.Collections.IEnumerable entries)return false;
                var values=entries.Cast<object>().ToArray();
                if(field!="Prefixes"){if(values.Length!=0)return false;continue;}
                if(values.Length!=1||(string?)values[0].GetType().GetField("owner")!.GetValue(values[0])!=Owner||(MethodInfo?)values[0].GetType().GetProperty("PatchMethod")!.GetValue(values[0])!=callback)return false;
            }
            return true;
        });
    }
}
