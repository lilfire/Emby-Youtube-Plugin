using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;
using NativeItem = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;

namespace Emby.YouTubePlugin;

internal sealed partial class PersonalYouTubeNativeAccess
{
    // Native objects are retained solely as change sentinels. Decisions use
    // copied, canonical identities/sources, never mutable cached authorization.
    internal sealed class SourceInventory
    {
        private sealed record Fingerprint(BaseItem Item, long Number, Guid Guid, long Parent, string? Path, string? Name)
        {
            internal bool Current => Item.InternalId == Number && Item.Id == Guid && Item.ParentId == Parent && Item.Path == Path && Item.Name == Name;
        }
        private sealed record Source(NativeItem Item, NativeItem[] Parents, string[] Paths, bool Invalid);
        private readonly Dictionary<long, Source> _sources = new();
        private readonly Dictionary<long, HashSet<long>> _numbers = new();
        private readonly Dictionary<Guid, HashSet<long>> _guids = new();
        private readonly HashSet<long> _privatePaths = new(), _invalid = new();
        private readonly Fingerprint[] _fingerprints;
        private readonly string _folders;
        internal readonly BaseItem[] Items;
        internal readonly IReadOnlyDictionary<long, BaseItem> ById;
        internal readonly long Version;
        internal readonly BaseItem[] Metadata;
        private readonly object _peopleGate = new();
        private IReadOnlyDictionary<long, long[]>? _personSources;
        // Cache only native link topology under the same audited write version
        // as the source graph. User visibility and ownership are never cached.
        internal IReadOnlyDictionary<long, long[]> PersonSources(PersonalYouTubeNativeAccess access, CancellationToken cancellationToken)
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(_peopleGate))
            {
                if (!EpochCurrent(access, true)) throw new InvalidDataException("Person sources changed.");
                if (_personSources != null) { Interlocked.Increment(ref access.PersonGraphHits); return _personSources; }
                var links = new Dictionary<long, HashSet<long>>();
                foreach (var chunk in Items.Where(item => !ListContext.IsMetadata(item)).Select(item => item.InternalId).Chunk(500))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sources = chunk.ToHashSet();
                    var people = access._library.GetItemPeople(new InternalPeopleQuery {
                        ItemIds = chunk, EnableIds = true, EnableImages = false,
                        EnableProviderIds = false, EnableGroupByName = false
                    });
                    foreach (var person in people)
                    {
                        if (!sources.Contains(person.ItemId) || person.Id <= 0) throw new InvalidDataException("Unresolved person source.");
                        if (!links.TryGetValue(person.Id, out var ids)) links[person.Id] = ids = new();
                        ids.Add(person.ItemId);
                    }
                }
                if (!EpochCurrent(access, true)) throw new InvalidDataException("Person sources changed during capture.");
                Interlocked.Increment(ref access.PersonGraphBuilds);
                return _personSources = links.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
            }
        }
        internal SourceInventory(PersonalYouTubeNativeAccess access, BaseItem[] items, long version)
        {
            Items = items; Version = version; Metadata = items.Where(ListContext.IsMetadata).ToArray();
            ById = items.ToDictionary(item => item.InternalId);
            var folders = access._library.GetVirtualFolders();
            _folders = FolderKey(folders);
            var locations = FolderLocations(folders);
            var dependencies = new Dictionary<BaseItem, Fingerprint>(ReferenceEqualityComparer.Instance);
            void Observe(BaseItem item) => dependencies.TryAdd(item, new(item, item.InternalId, item.Id, item.ParentId, item.Path, item.Name));
            BaseItem? Parent(long id)
            {
                var item = ById.TryGetValue(id, out var found) ? found : access._library.GetItemById(id);
                if (item != null) Observe(item);
                return item;
            }
            void Index<TKey>(Dictionary<TKey, HashSet<long>> index, TKey key, long id) where TKey : notnull
            {
                if (!index.TryGetValue(key, out var ids)) index[key] = ids = new();
                ids.Add(id);
            }
            foreach (var item in items)
            {
                Observe(item);
                if (ListContext.IsMetadata(item)) continue;
                try
                {
                    if (item.InternalId <= 0 || item.Id == Guid.Empty) throw new InvalidDataException();
                    var parents = access._library.GetCollectionFolders(item).Where(root => root.InternalId != item.InternalId).Cast<BaseItem>().ToList();
                    foreach (var parent in parents) Observe(parent);
                    var visited = new HashSet<long> { item.InternalId };
                    var current = item;
                    while (current.ParentId != 0)
                    {
                        if (!visited.Add(current.ParentId) || visited.Count > 513) throw new InvalidDataException();
                        current = Parent(current.ParentId) ?? throw new InvalidDataException();
                        parents.Add(current);
                    }
                    var groups = parents.GroupBy(parent => parent.InternalId).ToArray();
                    if (groups.Length > 512 || groups.Any(group => group.Select(parent => parent.Id).Distinct().Count() != 1)) throw new InvalidDataException();
                    var pairs = groups.Select(group => new NativeItem(group.Key, group.First().Id)).ToArray();
                    if (pairs.Any(pair => pair.InternalId <= 0 || pair.ItemId == Guid.Empty)) throw new InvalidDataException();
                    var paths = pairs.Select(pair => pair.InternalId).Append(item.InternalId).Distinct()
                        .SelectMany(id => locations.TryGetValue(id, out var paths) ? paths : Array.Empty<string>())
                        .Concat(groups.Select(group => group.First().Path ?? ""))
                        .Append(item.Path ?? "").Where(path => !string.IsNullOrEmpty(path)).Select(Path.GetFullPath).ToArray();
                    if (paths.Length > 512) throw new InvalidDataException();
                    _sources[item.InternalId] = new(new(item.InternalId, item.Id), pairs, paths, false);
                    if (paths.Any(path => access._journal.IsPrivatePath(path) || access._journal.IsInternalCachePath(path)))
                    {
                        // Cache aliases have no publication binding. Include
                        // their actual paths in the optimized candidate set
                        // and remember this identity before it can disappear.
                        _privatePaths.Add(item.InternalId);
                        access.RememberCacheReference(item);
                    }
                    foreach (var pair in pairs.Append(new(item.InternalId, item.Id)))
                    { Index(_numbers, pair.InternalId, item.InternalId); Index(_guids, pair.ItemId, item.InternalId); }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
                {
                    _invalid.Add(item.InternalId);
                    _sources[item.InternalId] = new(new(item.InternalId, item.Id), Array.Empty<NativeItem>(), Array.Empty<string>(), true);
                }
            }
            _fingerprints = dependencies.Values.ToArray();
        }
        private static string FolderKey(IEnumerable<MediaBrowser.Model.Entities.VirtualFolderInfo> folders)
            => System.Text.Json.JsonSerializer.Serialize(folders.Select(folder => new { folder.ItemId, folder.Locations }).OrderBy(folder => folder.ItemId));
        internal bool Current(PersonalYouTubeNativeAccess access, bool readFolders)
            => EpochCurrent(access, readFolders) && _fingerprints.All(value => value.Current)
                && PersonalYouTubeNativeSourceBarrier.IsCurrent(Version);
        internal string ChangedFields() => string.Join(",", _fingerprints.SelectMany(value => new[] {
            value.Item.InternalId != value.Number ? "Number" : "", value.Item.Id != value.Guid ? "Guid" : "",
            value.Item.ParentId != value.Parent ? "Parent" : "", value.Item.Path != value.Path ? "Path" : "",
            value.Item.Name != value.Name ? "Name" : "" }).Where(value => value.Length > 0).Distinct());
        // Intermediate query preparation uses copied identities/ancestry. The
        // complete object sentinel check remains mandatory at inventory reuse
        // and at the final writer under its native source reader lease.
        internal bool EpochCurrent(PersonalYouTubeNativeAccess access, bool readFolders)
            => PersonalYouTubeNativeSourceBarrier.IsCurrent(Version)
                && (!readFolders || _folders == FolderKey(access._library.GetVirtualFolders()))
                && PersonalYouTubeNativeSourceBarrier.IsCurrent(Version);
        internal bool ObjectsCurrent => _fingerprints.All(value => value.Current);
        internal HashSet<long> Candidates(PersonalYouTubePublicationJournal.Snapshot snapshot)
        {
            var ids = new HashSet<long>(_privatePaths); ids.UnionWith(_invalid);
            foreach (var number in snapshot.PrivateNumbers) if (_numbers.TryGetValue(number, out var values)) ids.UnionWith(values);
            foreach (var guid in snapshot.PrivateGuids) if (_guids.TryGetValue(guid, out var values)) ids.UnionWith(values);
            return ids;
        }
        internal Access Decide(long id, Guid owner, PersonalYouTubePublicationJournal.Snapshot snapshot)
        {
            var source = _sources[id];
            return source.Invalid ? Access.Denied : snapshot.DecideSources(source.Item, source.Parents, owner, source.Paths);
        }
    }
    private readonly object _inventoryGate = new();
    private SourceInventory? _inventory;
    internal long InventoryBuilds, InventoryHits;
    internal long PersonGraphBuilds, PersonGraphHits;
    internal SourceInventory? ReadSourceInventory(CancellationToken cancellationToken = default)
    {
        var (inventory, reader) = AcquireSourceInventory(cancellationToken);
        reader?.Dispose();
        return inventory;
    }

    // A full scan can take longer than the interval between library writes.
    // Admit the reader before scanning and transfer that same lease to the
    // response. There is no unprotected gap between capture and use.
    internal (SourceInventory? Inventory, IDisposable? Reader) AcquireSourceInventory(CancellationToken cancellationToken)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_inventoryGate, cancellationToken))
        {
            var deadline = Environment.TickCount64 + (long)PersonalYouTubeTransferLease.MaximumWait.TotalMilliseconds;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = PersonalYouTubeNativeSourceBarrier.Snapshot();
                if (!state.Installed)
                {
                    if (_library.GetType().FullName == "Emby.Server.Implementations.Library.LibraryManager")
                        throw new InvalidDataException("Native source barrier unavailable.");
                    return (null, null);
                }
                if (state.Writers == 0 && state.Waiting == 0)
                {
                    IDisposable? reader;
                    try { reader = PersonalYouTubeNativeSourceBarrier.EnterRead(state.Version); }
                    catch (IOException) { reader = null; }
                    if (reader != null)
                    {
                        try
                        {
                            var inventory = CaptureInventory(state.Version, cancellationToken);
                            if (inventory != null)
                            {
                                var lease = reader;
                                reader = null;
                                return (inventory, lease);
                            }
                        }
                        finally { reader?.Dispose(); }
                    }
                }
                if (cancellationToken.WaitHandle.WaitOne(20)) cancellationToken.ThrowIfCancellationRequested();
            } while (Environment.TickCount64 < deadline);
            throw new InvalidDataException("Native source inventory did not settle.");
        }
    }

    private SourceInventory? CaptureInventory(long version, CancellationToken cancellationToken)
    {
        if (_inventory?.Current(this, true) == true)
        {
            Interlocked.Increment(ref InventoryHits);
            return _inventory;
        }
        var items = PersonalYouTubeItemListGate.NativeScan(_library, new() { Recursive = true });
        var next = new SourceInventory(this, items, version);
        cancellationToken.ThrowIfCancellationRequested();
        if (!next.Current(this, true)) return null;
        Interlocked.Increment(ref InventoryBuilds);
        return _inventory = next;
    }
}
