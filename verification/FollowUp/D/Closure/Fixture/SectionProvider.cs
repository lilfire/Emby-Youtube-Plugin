using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

// A separate provider on the disposable test server. Like an extension with
// its own cache, it returns the same page to both users without querying Emby.
[Route("/FollowUpD/SectionProvider", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class SectionProvider : IReturn<object>
{
    public string PublicId { get; set; } = "";
    public string PrivateId { get; set; } = "";
    public string PrivateGuid { get; set; } = "";
    public string PrivatePath { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static readonly Dictionary<string, QueryResult<BaseItemDto>> Pages = new();

    public object Post(SectionProvider request)
    {
        lock (Pages)
        {
            if (Pages.Count != 0) throw new InvalidOperationException();
            var api = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.Api");
            var service = api.GetType("Emby.Api.UserLibrary.ContentService", true)!;
            var dto = api.GetType("Emby.Api.UserLibrary.GetSectionItems", true)!;
            var handler = service.GetMethod("Get", new[] { dto })!;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
            var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
            var method = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
            var prefix = Activator.CreateInstance(method, typeof(FixtureService).GetMethod(nameof(ServeSection), Any)!)!;
            harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                .Invoke(Activator.CreateInstance(harmony, "fixture.external.sections"), new object?[] { handler, prefix, null, null, null });

            var ordinary = new BaseItemDto { Id = request.PublicId, Name = "Public row", Type = "Video" };
            var owned = new BaseItemDto { Id = request.PrivateId, Name = "Private row", Type = "Video" };
            var remote = new BaseItemDto { Id = "-750001", Name = "External movie", Type = "Movie" };
            var nested = new BaseItemDto { Id = "-750002", Name = "Private linked row", Type = "Series", ParentId = request.PrivateId };
            var privateItem = _library.GetItemById(long.Parse(request.PrivateId));
            var byGuid = new BaseItemDto { Id = privateItem?.Id.ToString("N") ?? request.PrivateGuid, Name = "Private alias", Type = "Video" };
            var privatePath = new BaseItemDto { Id = "-750003", Name = "Private path", Type = "Movie",
                MediaSources = new[] { new MediaSourceInfo { Path = privateItem?.Path ?? request.PrivatePath } } };
            Pages["provider_references"] = new() { Items = new[] { byGuid, privatePath, remote }, TotalRecordCount = 3 };
            Pages["provider_mixed"] = new() { Items = new[] { ordinary, owned, remote, nested }, TotalRecordCount = 4 };
            Pages["provider_only"] = new() { Items = new[] { owned }, TotalRecordCount = 1 };
            Pages["provider_empty"] = new() { Items = Array.Empty<BaseItemDto>() };
            Pages["provider_paged"] = new() { Items = new[] { remote }, TotalRecordCount = 234 };
            return new { Ready = true, PrivateGuid = byGuid.Id, PrivatePath = privatePath.MediaSources[0].Path };
        }
    }

    private static bool ServeSection(object __0, ref object __result)
    {
        var id = __0.GetType().GetProperty("SectionId")?.GetValue(__0) as string
            ?? __0.GetType().GetProperty("Id")?.GetValue(__0) as string;
        lock (Pages)
        {
            if (id == null || !Pages.TryGetValue(id, out var page)) return true;
            __result = page;
            return false;
        }
    }
}
