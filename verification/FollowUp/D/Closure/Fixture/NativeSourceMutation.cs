using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Services;
using MediaBrowser.Model.Configuration;

namespace FollowUpBFixture;

[Route("/FollowUpD/NativeSourceMutation", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class DNativeSourceMutation : IReturn<object>
{
    public long ItemId { get; set; }
    public long ForeignItemId { get; set; }
    public long RootId { get; set; }
    public string Action { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static readonly object DMutationGate = new();
    private static (long Id, long Parent, string Path)? DMutationOriginal;
    private static (long Id, string[] Paths, string MovedPath)? DLibraryOriginal;

    // Native metadata mutation/timing only. Production ownership, journals,
    // resolver, frozen inputs and HTTP writers remain installed throughout.
    public object Post(DNativeSourceMutation request)
    {
        lock (DMutationGate)
        {
            if (request.Action == "Inspect")
            {
                var inspectedProof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId)
                    ?? throw new ArgumentException("Attested original required.");
                var owner = _users.GetUserById((Guid)Get(inspectedProof, "Owner")!);
                if (owner?.Name != "native-privacy-fixture-a") throw new ArgumentException("Synthetic A only.");
                var inspectedItem = _library.GetItemById(request.ItemId);
                var access = Create(Production("PersonalYouTubeNativeAccess"), Personal, _library);
                var profile = Call(Create(Production("PersonalYouTubeStore"), Personal), "Read", owner.Id)!;
                var configured = _library.GetVirtualFolders().SingleOrDefault(root => root.ItemId == request.RootId.ToString());
                return new { ItemPresent = inspectedItem != null, ItemGuidMatches = inspectedItem?.Id == (Guid)Get(inspectedProof, "SourceGuid")!,
                    AttestedFilePresent = File.Exists((string)Get(inspectedProof, "Path")!), PathMatches = inspectedItem?.Path == (string)Get(inspectedProof, "Path")!,
                    ParentPresent = inspectedItem != null && _library.GetItemById(inspectedItem.ParentId) != null,
                    NativePath = inspectedItem?.Path, AttestedPath = Get(inspectedProof, "Path"), ParentId = inspectedItem?.ParentId,
                    ConfiguredLocations = configured?.Locations ?? Array.Empty<string>(),
                    ProfileGenerationMatches = (Guid)Get(profile, "GenerationId")! == (Guid)Get(inspectedProof, "Generation")!,
                    CollectionRoots = inspectedItem == null ? Array.Empty<long>() : _library.GetCollectionFolders(inspectedItem).Select(root => root.InternalId).ToArray(),
                    ExpectedRoot = request.RootId, Decision = Call(access, "DecideReference", request.ItemId.ToString(), owner)?.ToString() };
            }
            if (request.Action == "Restore")
            {
                if (DLibraryOriginal is { } library)
                {
                    var root = _library.GetItemById(library.Id) as CollectionFolder
                        ?? throw new InvalidOperationException("Owned library disappeared.");
                    var now = _library.GetVirtualFolders().Single(value => value.ItemId == library.Id.ToString()).Locations.ToArray();
                    if (!Directory.Exists(library.MovedPath) || Directory.Exists(library.Paths.Single()))
                        throw new InvalidOperationException("Owned moved directory changed unexpectedly.");
                    Directory.Move(library.MovedPath, library.Paths.Single());
                    _library.AddMediaPaths(root, library.Paths.Select(path => new MediaPathInfo { Path = path }).ToArray(), false);
                    foreach (var path in now.Where(path => !library.Paths.Contains(path))) _library.RemoveMediaPath(library.Id, path);
                    var actualPaths = _library.GetVirtualFolders().Single(value => value.ItemId == library.Id.ToString()).Locations.ToArray();
                    if (!actualPaths.OrderBy(path => path).SequenceEqual(library.Paths.OrderBy(path => path)))
                        throw new InvalidOperationException("Native library restore readback failed.");
                    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var refresh = new MetadataRefreshOptions(_files) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh };
                    root.RefreshMetadata(refresh, cancel.Token).GetAwaiter().GetResult();
                    root.ValidateChildren(new Progress<double>(), cancel.Token, refresh, true).GetAwaiter().GetResult();
                    DLibraryOriginal = null;
                    return new { Restored = true, ItemId = library.Id };
                }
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
            if (DMutationOriginal != null || DLibraryOriginal != null) throw new InvalidOperationException("Restore the existing mutation first.");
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
            CollectionFolder PublishedRoot()
            {
                var collection = _library.GetItemById(request.RootId) as CollectionFolder
                    ?? throw new ArgumentException("Published collection root required.");
                var binding = Call(Create(Production("PersonalYouTubeNativeBindings"), Personal), "Find", collection.InternalId.ToString());
                if (binding == null || (Guid)Get(binding, "OwnerUserId")! != (Guid)Get(proof, "Owner")!
                    || (Guid)Get(binding, "CollectionId")! != (Guid)Get(proof, "Collection")!
                    || (Guid)Get(binding, "GenerationId")! != (Guid)Get(proof, "Generation")!
                    || (Guid)Get(binding, "ItemId")! != collection.Id) throw new ArgumentException("Published A library only.");
                return collection;
            }
            if (request.Action == "RescanMissingSource")
            {
                var collection = PublishedRoot();
                var locations = _library.GetVirtualFolders().Single(value => value.ItemId == collection.InternalId.ToString()).Locations;
                if (locations.Length != 1 || Path.GetDirectoryName(item.Path) != locations[0]
                    || File.Exists(item.Path) || !File.Exists(item.Path + ".d-link-original"))
                    throw new ArgumentException("Exact temporarily moved synthetic original required.");
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var refresh = new MetadataRefreshOptions(_files) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh };
                collection.RefreshMetadata(refresh, cancel.Token).GetAwaiter().GetResult();
                collection.ValidateChildren(new Progress<double>(), cancel.Token, refresh, true).GetAwaiter().GetResult();
                var physical = _library.GetItemList(new InternalItemsQuery { AncestorIds = new[] { collection.InternalId }, Recursive = true })
                    .OfType<Folder>().Where(folder => folder.Path == locations[0]).ToArray();
                foreach (var folder in physical) folder.ValidateChildren(new Progress<double>(), cancel.Token, refresh, true).GetAwaiter().GetResult();
                return new { NativeRescanCompleted = true, OriginalItemAbsent = _library.GetItemById(request.ItemId) == null,
                    OriginalFileStillBackedUp = File.Exists(item.Path + ".d-link-original") };
            }
            if (request.Action == "LibrarySource")
            {
                var root = PublishedRoot();
                // Emby's physical parent chain does not necessarily include
                // its virtual collection root. Verify the published root's
                // independent ownership/generation binding instead.
                var oldPaths = _library.GetVirtualFolders().Single(value => value.ItemId == root.InternalId.ToString()).Locations.ToArray();
                if (oldPaths.Length != 1 || Path.GetDirectoryName(item.Path) != oldPaths[0])
                    throw new ArgumentException("Exact synthetic A source location required.");
                var movedPath = oldPaths[0] + ".d-moved";
                if (Directory.Exists(movedPath)) throw new InvalidOperationException("Preserve preexisting moved directory.");
                Directory.Move(oldPaths[0], movedPath);
                DLibraryOriginal = (root.InternalId, oldPaths, movedPath);
                _library.AddMediaPaths(root, new[] { new MediaPathInfo { Path = movedPath } }, false);
                foreach (var path in oldPaths) _library.RemoveMediaPath(root.InternalId, path);
                var actualPaths = _library.GetVirtualFolders().Single(value => value.ItemId == root.InternalId.ToString()).Locations.ToArray();
                if (actualPaths.Length != 1 || actualPaths[0] != movedPath) throw new InvalidOperationException("Native library move readback failed.");
                return new { Mutated = true, Action = request.Action, ItemId = root.InternalId, AllConfiguredSourcesReplaced = true };
            }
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
