using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/NativeSourceMutation", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class DNativeSourceMutation : IReturn<object>
{
    public long ItemId { get; set; }
    public long ForeignItemId { get; set; }
    public string Action { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static readonly object DMutationGate = new();
    private static (long Id, long Parent, string Path)? DMutationOriginal;

    // Native metadata mutation/timing only. Production ownership, journals,
    // resolver, frozen inputs and HTTP writers remain installed throughout.
    public object Post(DNativeSourceMutation request)
    {
        lock (DMutationGate)
        {
            if (request.Action == "Restore")
            {
                var old = DMutationOriginal ?? throw new InvalidOperationException("No owned mutation to restore.");
                var restored = _library.GetItemById(old.Id) ?? throw new InvalidOperationException("Owned item disappeared.");
                restored.Parent = (Folder)_library.GetItemById(old.Parent);
                restored.ParentId = old.Parent;
                restored.Path = old.Path;
                _library.UpdateItem(restored, restored.Parent, ItemUpdateType.MetadataEdit, null);
                var readback = _library.GetItemById(old.Id);
                if (readback == null || readback.ParentId != old.Parent || readback.Path != old.Path)
                    throw new InvalidOperationException("Native restore readback failed.");
                DMutationOriginal = null;
                return new { Restored = true, ItemId = old.Id };
            }
            if (DMutationOriginal != null) throw new InvalidOperationException("Restore the existing mutation first.");
            var item = _library.GetItemById(request.ItemId) as Video ?? throw new ArgumentException("Published video required.");
            var foreign = _library.GetItemById(request.ForeignItemId) as Video ?? throw new ArgumentException("Foreign published video required.");
            var originals = Create(Production("PersonalYouTubeSourceAttestations"), Personal);
            var proof = Call(originals, "Find", item.InternalId);
            var other = Call(originals, "Find", foreign.InternalId);
            if (proof == null || other == null || (string)Get(proof, "Path")! != item.Path
                || (string)Get(other, "Path")! != foreign.Path
                || _users.GetUserById((Guid)Get(proof, "Owner")!)?.Name != "native-privacy-fixture-a"
                || _users.GetUserById((Guid)Get(other, "Owner")!)?.Name != "native-privacy-fixture-b")
                throw new ArgumentException("Attested synthetic A and B sources only.");
            BaseItem target = request.Action == "PhysicalParent" ? item.GetParent() : item;
            if (target == null || string.IsNullOrEmpty(target.Path)) throw new ArgumentException("Native target required.");
            if (request.Action is not ("Path" or "VideoParent" or "PhysicalParent")) throw new ArgumentException("Unknown native mutation.");
            DMutationOriginal = (target.InternalId, target.ParentId, target.Path);
            if (request.Action == "Path") target.Path = foreign.Path;
            else
            {
                target.Parent = (Folder)foreign.GetParent();
                target.ParentId = foreign.ParentId;
            }
            _library.UpdateItem(target, target.Parent, ItemUpdateType.MetadataEdit, null);
            var actual = _library.GetItemById(target.InternalId);
            if (actual == null || actual.Path != target.Path || actual.ParentId != target.ParentId)
                throw new InvalidOperationException("Native mutation readback failed.");
            return new { Mutated = true, Action = request.Action, ItemId = actual.InternalId,
                ParentId = actual.ParentId, Path = actual.Path };
        }
    }
}
