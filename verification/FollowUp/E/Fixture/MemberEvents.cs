using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpE/MemberEvents", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class EMemberEvents : IReturn<object>
{
    public long ItemId { get; set; }
    public bool Keep { get; set; }
    public bool DifferentPath { get; set; }
}

public sealed partial class FixtureService
{
    public async Task<object> Post(EMemberEvents request)
    {
        var marker = Path.Combine(_paths.DataPath, "followup-e.fixture");
        var item = _library.GetItemById(request.ItemId) as Video;
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId);
        if (!File.Exists(marker) || File.ReadAllText(marker) != "isolated-e" || item == null || proof == null
            || _users.GetUserById((Guid)Get(proof, "Owner")!)?.Name != "native-privacy-fixture-a"
            || item.Path != (string)Get(proof, "Path")!)
            throw new ArgumentException("An isolated published A video is required.");
        var folder = item.GetParent() as Folder ?? throw new InvalidOperationException();
        var path = Path.Combine(Path.GetDirectoryName(item.Path)!, request.DifferentPath ? "EGrowth0002.mp4" : "EGrowth0001.mp4");
        File.Copy(item.Path, path);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var refresh = new MetadataRefreshOptions(_files) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh };
        await folder.ValidateChildren(new Progress<double>(), timeout.Token, refresh, true).ConfigureAwait(false);
        var child = _library.GetItemList(new InternalItemsQuery { AncestorIds = new[] { folder.InternalId }, Recursive = true })
            .OfType<Video>().Single(video => video.Path == path);
        var id = child.InternalId;
        var guid = child.Id;
        if (request.Keep)
            return new { Number = id.ToString(), Guid = guid.ToString("N") };
        // No HTTP inventory or fixture ownership snapshot between creation
        // and removal. Both aliases must be classified from native events.
        _library.DeleteItem(child, new DeleteOptions { DeleteFileLocation = true });
        var journal = Create(Production("PersonalYouTubePublicationJournal"), Personal);
        return new {
            Removed = _library.GetItemById(id) == null,
            NumberDenied = Call(journal, "DecideAbsentReference", id.ToString())?.ToString() == "Denied",
            GuidDenied = Call(journal, "DecideAbsentReference", guid.ToString("N"))?.ToString() == "Denied",
            Number = id.ToString(), Guid = guid.ToString("N")
        };
    }
}
