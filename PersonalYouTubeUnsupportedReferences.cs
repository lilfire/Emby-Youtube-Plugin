using System.Reflection;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Model.Services;
using Access=Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeServiceReferenceGate
{
    // These native operations have no private-source commit/producer contract.
    // Reject personal references before dispatch; ordinary native references
    // retain their native behavior. This is explicit unsupported operation,
    // not a claim that private metadata editing/sharing/deletion is implemented.
    private static readonly string[] UnsupportedReferenceDtos={
        "Emby.Api.UpdateItem","Emby.Api.ApplySearchCriteria",
        "Emby.Api.GetMovieRemoteSearchResults","Emby.Api.GetTrailerRemoteSearchResults","Emby.Api.GetMusicVideoRemoteSearchResults",
        "Emby.Api.GetSeriesRemoteSearchResults","Emby.Api.GetGameRemoteSearchResults","Emby.Api.GetCollectionRemoteSearchResults",
        "Emby.Api.GetMusicArtistRemoteSearchResults","Emby.Api.GetMusicAlbumRemoteSearchResults","Emby.Api.GetPersonRemoteSearchResults","Emby.Api.GetBookRemoteSearchResults",
        "Emby.Api.UserLibrary.AddTags","Emby.Api.UserLibrary.RemoveTags","Emby.Api.UserLibrary.UpdateUserItemHideFromResume",
        "Emby.Api.UserLibrary.GetIntros","Emby.Api.UserLibrary.GetLocalTrailers","Emby.Api.UserLibrary.GetSpecialFeatures","Emby.Api.UserLibrary.GetAdditionalParts",
        "Emby.Api.UserLibrary.MakeItemPublic","Emby.Api.UserLibrary.MakeItemPrivate","Emby.Api.UserLibrary.UpdateUserItemAccess","Emby.Api.UserLibrary.LeaveSharedItems",
        "Emby.Api.Library.GetCriticReviews","Emby.Api.Library.GetThemeSongs","Emby.Api.Library.GetThemeVideos","Emby.Api.Library.GetThemeMedia",
        "Emby.Api.Library.DeleteItem","Emby.Api.Library.DeleteItems","Emby.Api.Library.GetDeleteInfo","Emby.Api.Library.GetItemOriginalFile",
        "Emby.Api.Images.UpdateItemImageIndex","Emby.Api.Images.UpdateItemImageFromUrl"
    };
    private static readonly HashSet<string> HomeMutationDtos=new(StringComparer.Ordinal){
        "Emby.Api.UserLibrary.SaveHomeSection","Emby.Api.UserLibrary.DeleteHomeSections","Emby.Api.UserLibrary.MoveHomeSections","Emby.Api.ClearRecentlySearched"
    };
    private static readonly HashSet<string> ItemReferenceFields=new(StringComparer.Ordinal){"Id","ItemId","Ids","ItemIds","ParentId","TargetId","SourceId","MediaSourceId"};
    private static readonly Dictionary<Type,PropertyInfo[]> RemainingReferences=new();
    private static string RemainingReferenceContract="";
    private static void InstallRemainingReferences(Assembly api)
    {
        RemainingReferences.Clear();
        foreach(var name in UnsupportedReferenceDtos.Concat(HomeMutationDtos)) {
            RemainingReferenceContract=name;
            var dto=api.GetType(name,true)!;
            var home=HomeMutationDtos.Contains(name);
            var properties=dto.GetProperties().Where(p=>p.CanRead&&p.GetIndexParameters().Length==0&&
                (home?p.Name=="ParentId":ItemReferenceFields.Contains(p.Name))).ToArray();
            if(!home&&properties.Length==0)throw new InvalidDataException("Missing unsupported-operation reference contract.");
            if(properties.Any(p=>p.PropertyType!=typeof(string)&&p.PropertyType!=typeof(string[])&&p.PropertyType!=typeof(long)&&p.PropertyType!=typeof(long?)&&p.PropertyType!=typeof(Guid)))throw new InvalidDataException("Unsupported reference field shape.");
            if(home&&dto.GetProperty(name=="Emby.Api.ClearRecentlySearched"?"Id":"UserId")?.PropertyType!=typeof(string))throw new InvalidDataException("Unsupported settings subject.");
            if(home) {
                var service=api.GetType(name=="Emby.Api.ClearRecentlySearched"?"Emby.Api.UserService":"Emby.Api.UserLibrary.ContentService",true)!;
                var method=service.GetMethod(name=="Emby.Api.ClearRecentlySearched"?"Any":"Post",new[]{dto})!;
                var expected=name switch {
                    "Emby.Api.ClearRecentlySearched"=>"84267E07506E2EC77F50FB35D248039E14139367992FF8028BCAA5E832FA8599",
                    "Emby.Api.UserLibrary.SaveHomeSection"=>"7082A2DE309F3F1172A026B628A4EAC4B01E3768327FF030C6695F18D9D32C56",
                    "Emby.Api.UserLibrary.DeleteHomeSections"=>"F1A93BC35301D0EF3ADFBFE9E9740E05419064CC0B79F383D0360723696E3756",
                    _=>"BE95C7D0337B6C95219E86BEE60AB3C5C4938DC472E1274C65BCC53F5960DE14"
                };
                if(method.ReturnType!=typeof(void)||Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!))!=expected)throw new InvalidDataException("Unsupported settings mutation handler.");
            }
            RemainingReferences.Add(dto,properties);
        }
        RemainingReferenceContract="";
    }
    private static bool IsRemainingReference(Type type)=>RemainingReferences.ContainsKey(type);
    private static string[] References(object dto,PropertyInfo[] properties)
    {
        var values=new List<string>();
        foreach(var property in properties) {
            var value=property.GetValue(dto);
            if(value==null)continue;
            foreach(var part in value is string[] array?array:new[]{Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)??""})
                values.AddRange(part.Split(',').Select(s=>s.Trim()).Where(s=>s.Length>0&&s!="0"));
        }
        if(values.Count>2048)throw new InvalidDataException("Too many references.");
        return values.Distinct(StringComparer.Ordinal).ToArray();
    }
    private static bool BeforeRemainingReference(object dto,IRequest request,ref Task<object> result,out object? state)
    {
        state=null;IDisposable? lease=null;
        try {
            var home=HomeMutationDtos.Contains(dto.GetType().FullName!);
            var references=References(dto,RemainingReferences[dto.GetType()]);
            if(home&&dto.GetType().GetProperty("Query")?.GetValue(dto) is object query) {
                var nested=query.GetType().GetProperties().Where(p=>p.Name=="ParentId"||p.Name.EndsWith("Ids",StringComparison.Ordinal)).SelectMany(p=>
                    p.GetValue(query) is Array array?array.Cast<object>().Select(v=>Convert.ToString(v,System.Globalization.CultureInfo.InvariantCulture)??""):
                    p.GetValue(query) is string text?new[]{text}:Array.Empty<string>()).Where(s=>s.Length>0&&s!="0");
                references=references.Concat(nested).Distinct(StringComparer.Ordinal).ToArray();
                if(references.Length>2048)throw new InvalidDataException();
            }
            var info=_authorization!.GetAuthorizationInfo(request);var user=info.User;
            if(!home) {
                if(references.Any(reference=>_access!.DecideReference(reference,user)!=Access.Unknown))throw new ResourceNotFoundException("Item not found.");
                return true;
            }
            if(user==null||user.Policy.IsDisabled||!PersonalYouTubeItemListGate.UserTokenActive(info.Token,user.InternalId))throw new ResourceNotFoundException("Item not found.");
            var subject=dto.GetType().GetProperty(dto.GetType().FullName=="Emby.Api.ClearRecentlySearched"?"Id":"UserId")!;
            var claim=subject.GetValue(dto) as string;
            if(!string.IsNullOrEmpty(claim)&&(!Guid.TryParse(claim,out var parsed)||parsed!=user.Id))throw new ResourceNotFoundException("Item not found.");
            bool Allowed()=>!user.Policy.IsDisabled&&PersonalYouTubeItemListGate.UserTokenActive(info.Token,user.InternalId)
                &&references.All(reference=>_access!.DecideReference(reference,user)!=Access.Denied);
            if(!Allowed())throw new ResourceNotFoundException("Item not found.");
            lease=PersonalYouTubeTransferLease.TryEnterCancellable(_directory!,user.Id,LeaseTimeout,request.CancellationToken)??throw new ResourceNotFoundException("Item not found.");
            if(!Allowed())throw new ResourceNotFoundException("Item not found.");
            subject.SetValue(dto,user.Id.ToString("N"));
            // Audited native handlers are void: no private response entity.
            state=new RequestContext(user,"",lease,false,request,Allowed,null,null);lease=null;return true;
        } catch(Exception) {
            lease?.Dispose();Interlocked.Increment(ref _denied);
            result=Task.FromException<object>(new ResourceNotFoundException("Item not found."));return false;
        }
    }
}
