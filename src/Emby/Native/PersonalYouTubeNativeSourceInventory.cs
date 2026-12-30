using System.Diagnostics;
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
        // Time spent in the worker for this revision, not additional request latency.
        internal double BuildMs { get; set; }
        private sealed record Fingerprint(BaseItem Item, long Number, Guid Guid, long Parent, string? Path, string? Name)
        {
            internal bool Current => Item.InternalId == Number && Item.Id == Guid && Item.ParentId == Parent && Item.Path == Path && Item.Name == Name;
        }
        private sealed record Source(NativeItem Item, NativeItem[] Parents, string[] Paths, bool Invalid,
            bool PrivatePath, bool CachePath, Fingerprint[] Dependencies);
        private readonly Dictionary<long, Source> _sources = new();
        private readonly Dictionary<long, HashSet<long>> _numbers = new();
        private readonly Dictionary<Guid, HashSet<long>> _guids = new();
        private readonly HashSet<long> _privatePaths = new(), _invalid = new();
        private readonly List<BaseItem> _cacheReferences = new();
        private readonly Fingerprint[] _fingerprints;
        private readonly string _folders;
        internal readonly BaseItem[] Items;
        internal readonly IReadOnlyDictionary<long, BaseItem> ById;
        internal long Version { get; private set; }
        internal readonly BaseItem[] Metadata;
        // Immutable after capture. Concurrent cold requests can name the
        // same excluded type without cloning its entire index per query.
        internal readonly IReadOnlySet<long> PersonIds;
        internal readonly BaseItem[] OtherMetadata;
        internal readonly long[] EmptyChannelFolders;
        internal readonly long[] SharedShortsExclusions;
        internal sealed record PersonGraph(IReadOnlyDictionary<long, long[]> Sources, long[] SourceIds);
        private PersonGraph? _personGraph;
        internal bool PersonGraphPending => Volatile.Read(ref _personGraph) == null && PersonIds.Count != 0;
        // Cache only native link topology under the same audited write version
        // as the source graph. User visibility and ownership are never cached.
        internal PersonGraph? PersonSources(PersonalYouTubeNativeAccess access, CancellationToken cancellationToken,
            bool excludesChanges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!excludesChanges && !EpochCurrent(access, false))
                throw new InvalidDataException("Person sources changed.");
            var graph = Volatile.Read(ref _personGraph);
            if (graph != null) Interlocked.Increment(ref access.PersonGraphHits);
            return graph;
        }
        internal void CapturePersonSources(PersonalYouTubeNativeAccess access, SourceInventory? previous, HashSet<long>? changed)
        {
            if (!PersonGraphPending || !EpochCurrent(access, false)) return;
            var retained = previous == null ? null : Volatile.Read(ref previous._personGraph)?.Sources;
            var links = new Dictionary<long, long[]>();
            if (retained != null && changed != null)
                foreach (var (person, sources) in retained)
                {
                    var remaining = sources.Any(changed.Contains) ? sources.Where(id => !changed.Contains(id)).ToArray() : sources;
                    if (remaining.Length > 0) links.Add(person, remaining);
                }
            var added = new Dictionary<long, HashSet<long>>();
            var refresh = retained != null && changed != null ? changed.Where(_sources.ContainsKey) : _sources.Keys.AsEnumerable();
            foreach (var chunk in refresh.Chunk(500))
            {
                if (!PersonalYouTubeNativeSourceBarrier.IsCurrent(Version)) return;
                var sources = chunk.ToHashSet();
                var people = access._library.GetItemPeople(new InternalPeopleQuery {
                    ItemIds = chunk, EnableIds = true, EnableImages = false,
                    EnableProviderIds = false, EnableGroupByName = false
                });
                foreach (var person in people)
                {
                    if (!sources.Contains(person.ItemId) || person.Id <= 0) continue;
                    if (!added.TryGetValue(person.Id, out var ids)) added[person.Id] = ids = new();
                    ids.Add(person.ItemId);
                }
            }
            foreach (var (person, sources) in added)
                links[person] = links.TryGetValue(person, out var old) ? old.Concat(sources).ToArray() : sources.ToArray();
            var graph = new PersonGraph(links, links.Values.SelectMany(ids => ids).Distinct().ToArray());
            if (!EpochCurrent(access, false)) return;
            Volatile.Write(ref _personGraph, graph);
            Interlocked.Increment(ref access.PersonGraphBuilds);
        }
        internal SourceInventory(PersonalYouTubeNativeAccess access, BaseItem[] items, long version)
            : this(access, items, version, access._library.GetVirtualFolders(), null, null) { }
        private SourceInventory(PersonalYouTubeNativeAccess access, BaseItem[] items, long version,
            IEnumerable<MediaBrowser.Model.Entities.VirtualFolderInfo> folders, SourceInventory? previous, HashSet<long>? changed)
        {
            Items = items; Version = version; Metadata = items.Where(ListContext.IsMetadata).ToArray();
            PersonIds = Metadata.OfType<Person>().Select(item => item.InternalId).ToHashSet();
            OtherMetadata = Metadata.Where(item => item is not Person).ToArray();
            ById = items.ToDictionary(item => item.InternalId);
            EmptyChannelFolders = YouTubeChannel.FindEmptyChannelFolders(items, ById);
            SharedShortsExclusions = YouTubeChannel.SharedShortsExclusions(items, ById);
            _folders = FolderKey(folders);
            var locations = FolderLocations(folders);
            var dependencies = new Dictionary<BaseItem, Fingerprint>(ReferenceEqualityComparer.Instance);
            Fingerprint Observe(BaseItem item)
            {
                if (!dependencies.TryGetValue(item, out var fingerprint))
                    dependencies[item] = fingerprint = new(item, item.InternalId, item.Id, item.ParentId, item.Path, item.Name);
                return fingerprint;
            }
            void Index<TKey>(Dictionary<TKey, HashSet<long>> index, TKey key, long id) where TKey : notnull
            {
                if (!index.TryGetValue(key, out var ids)) index[key] = ids = new();
                ids.Add(id);
            }
            foreach (var item in items)
            {
                var fingerprint = Observe(item);
                if (ListContext.IsMetadata(item)) continue;
                if (changed != null && !changed.Contains(item.InternalId)
                    && previous!._sources.TryGetValue(item.InternalId, out var retained)
                    && !retained.Invalid && retained.Dependencies.All(value => value.Current && !changed.Contains(value.Number))
                    && retained.Dependencies.Contains(fingerprint))
                {
                    Add(retained, item);
                    foreach (var dependency in retained.Dependencies) dependencies.TryAdd(dependency.Item, dependency);
                    continue;
                }
                try
                {
                    if (item.InternalId <= 0 || item.Id == Guid.Empty) throw new InvalidDataException();
                    var parents = access._library.GetCollectionFolders(item).Where(root => root.InternalId != item.InternalId).Cast<BaseItem>().ToList();
                    var visited = new HashSet<long> { item.InternalId };
                    var current = item;
                    while (current.ParentId != 0)
                    {
                        if (!visited.Add(current.ParentId) || visited.Count > 513) throw new InvalidDataException();
                        current = (ById.TryGetValue(current.ParentId, out var found) ? found : access._library.GetItemById(current.ParentId))
                            ?? throw new InvalidDataException();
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
                    var cachePath = paths.Any(access._journal.IsInternalCachePath);
                    Add(new(new(item.InternalId, item.Id), pairs, paths, false,
                        cachePath || paths.Any(access._journal.IsPrivatePath), cachePath,
                        parents.Select(Observe).Append(fingerprint).Distinct().ToArray()), item);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
                {
                    _invalid.Add(item.InternalId);
                    _sources[item.InternalId] = new(new(item.InternalId, item.Id), Array.Empty<NativeItem>(), Array.Empty<string>(),
                        true, false, false, new[] { fingerprint });
                }
            }
            _fingerprints = dependencies.Values.ToArray();

            void Add(Source source, BaseItem item)
            {
                var id = source.Item.InternalId;
                _sources[id] = source;
                if (source.PrivatePath) _privatePaths.Add(id);
                if (source.CachePath) _cacheReferences.Add(item);
                foreach (var pair in source.Parents.Append(source.Item))
                {
                    Index(_numbers, pair.InternalId, id);
                    Index(_guids, pair.ItemId, id);
                }
            }
        }
        internal bool PreserveCacheReferences(PersonalYouTubeNativeAccess access)
        {
            if (_cacheReferences.Count == 0) return true;
            // Only persist aliases from a stable native capture. Keep the
            // reader lease scoped to these cache references, after scanning.
            IDisposable reader;
            try
            {
                reader = Volatile.Read(ref access._waitingForCapture) > 0
                    ? PersonalYouTubeNativeSourceBarrier.EnterCaptureRead(Version)
                    : PersonalYouTubeNativeSourceBarrier.EnterRead(Version);
            }
            catch (IOException) { return false; }
            using (reader)
            {
                if (!Current(access, false)) return false;
                PreserveCacheReferencesUnderLease(access);
                return true;
            }
        }
        internal void PreserveCacheReferencesUnderLease(PersonalYouTubeNativeAccess access)
        {
            foreach (var item in _cacheReferences) access.RememberCacheReference(item);
        }
        internal SourceInventory? Refresh(PersonalYouTubeNativeAccess access, long version, long[] ids)
        {
            var folders = access._library.GetVirtualFolders();
            if (_folders != FolderKey(folders) || !CanExclude(ids)) return null;
            if (ids.Length == 0 && ObjectsCurrent)
            {
                // Image-only writes keep the same immutable source and link
                // evidence. The new revision still fences result serialization.
                var unchanged = (SourceInventory)MemberwiseClone();
                unchanged.Version = version;
                return unchanged;
            }
            var changed = ids.ToHashSet();
            var updated = ids.Chunk(500).SelectMany(chunk => PersonalYouTubeItemListGate.NativeScan(access._library,
                new InternalItemsQuery { Recursive = true, ItemIds = chunk })).ToArray();
            if (updated.Any(item => !changed.Contains(item.InternalId) || item is Folder || ListContext.IsMetadata(item))) return null;
            return new SourceInventory(access, Items.Where(item => !changed.Contains(item.InternalId)).Concat(updated).ToArray(),
                version, folders, this, changed);
        }
        private static string FolderKey(IEnumerable<MediaBrowser.Model.Entities.VirtualFolderInfo> folders)
            => System.Text.Json.JsonSerializer.Serialize(folders.Select(folder => new { folder.ItemId, folder.Locations }).OrderBy(folder => folder.ItemId));
        internal bool CanExclude(IEnumerable<long> ids)
            => ids.All(id => !(ById.TryGetValue(id, out var old) && (old is Folder || ListContext.IsMetadata(old)))
                && !(_numbers.TryGetValue(id, out var children) && children.Any(child => child != id)));
        internal bool CurrentExcept(PersonalYouTubeNativeAccess access, long version, HashSet<long> excluded, bool readFolders, bool checkObjects)
            => PersonalYouTubeNativeSourceBarrier.IsCurrent(version)
                && (!readFolders || _folders == FolderKey(access._library.GetVirtualFolders()))
                && (!checkObjects || _fingerprints.All(value => value.Current
                    || (excluded.Contains(value.Number) && excluded.Contains(value.Item.InternalId))))
                && PersonalYouTubeNativeSourceBarrier.IsCurrent(version);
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
    private SourceInventory? _inventory;
    private SourceInventory? _homeInventory;
    private sealed record PersonRefresh(SourceInventory Inventory, SourceInventory? Previous, HashSet<long>? Changed);
    private PersonRefresh? _personRefresh;
    private int _personWorker;
    private int _inventoryWorker;
    private int _refreshRequested;
    private int _waitingForCapture;
    internal long InventoryBuilds, InventoryHits, InventoryWaits;
    internal long PersonGraphBuilds, PersonGraphHits;
    internal string InventoryFailure = "", PersonGraphFailure = "";
    internal SourceInventory? ReadSourceInventory(CancellationToken cancellationToken = default)
    {
        var (inventory, reader, _, _) = AcquireSourceInventory(cancellationToken, requirePersonGraph: true);
        reader?.Dispose();
        return inventory;
    }

    internal void ScheduleSourceInventory()
    {
        Volatile.Write(ref _refreshRequested, 1);
        if (Interlocked.CompareExchange(ref _inventoryWorker, 1, 0) != 0) return;
        // Repository callbacks may run inside a request or another lease.
        // The worker always reads the unfiltered library in its own context.
        using var flow = ExecutionContext.IsFlowSuppressed() ? (AsyncFlowControl?)null : ExecutionContext.SuppressFlow();
        _ = Task.Factory.StartNew(RefreshSourceInventory, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void RefreshSourceInventory()
    {
        var candidate = Volatile.Read(ref _inventory);
        SourceInventory? previous = null;
        HashSet<long>? changedPeopleSources = null;
        var deadline = Environment.TickCount64 + (long)PersonalYouTubeTransferLease.MaximumWait.TotalMilliseconds;
        try
        {
            do
            {
                Volatile.Write(ref _refreshRequested, 0);
                var state = PersonalYouTubeNativeSourceBarrier.Snapshot();
                if (!state.Installed) return;
                // An admitted reader can be waiting for this very capture.
                // A queued writer is then waiting for the reader to finish.
                if (state.Writers == 0 && (state.Waiting == 0 || Volatile.Read(ref _waitingForCapture) > 0))
                {
                    try
                    {
                        if (candidate?.Current(this, true) != true)
                        {
                            var buildStarted = Stopwatch.GetTimestamp();
                            var changed = candidate != null && candidate.Version != state.Version
                                ? PersonalYouTubeNativeSourceBarrier.ChangesSince(candidate.Version) : null;
                            previous = candidate;
                            var next = changed == null ? null : previous!.Refresh(this, state.Version, changed);
                            if (next == null)
                            {
                                var items = PersonalYouTubeItemListGate.NativeScan(_library, new InternalItemsQuery { Recursive = true });
                                // Avoid resolving every parent and path for a scan
                                // that has already been invalidated by a folder write.
                                if (PersonalYouTubeNativeSourceBarrier.RequiresFullScanAfter(state.Version))
                                {
                                    candidate = null;
                                    continue;
                                }
                                next = new SourceInventory(this, items, state.Version);
                                previous = null;
                            }
                            changedPeopleSources = previous == null ? null : changed!.ToHashSet();
                            next.BuildMs = ElapsedMs(buildStarted);
                            candidate = next;
                        }
                        if (candidate.Current(this, true))
                        {
                            if (!ReferenceEquals(Volatile.Read(ref _inventory), candidate))
                            {
                                if (candidate.PreserveCacheReferences(this))
                                {
                                    Volatile.Write(ref _inventory, candidate);
                                    PersonalYouTubeNativeSourceBarrier.InventoryPublished(candidate.Version);
                                    Interlocked.Increment(ref InventoryBuilds);
                                    Volatile.Write(ref InventoryFailure, "");
                                    if (candidate.PersonGraphPending)
                                    {
                                        Interlocked.Exchange(ref _personRefresh, new(candidate, previous, changedPeopleSources));
                                        StartPersonWorker();
                                    }
                                    return;
                                }
                            }
                            else return;
                        }
                    }
                    catch (Exception error)
                    {
                        // A native read can race a mutation or server startup.
                        // Only a complete, revalidated capture may be published.
                        candidate = null;
                        Volatile.Write(ref InventoryFailure, error.GetType().Name);
                    }
                }
                Thread.Sleep(20);
            } while (Environment.TickCount64 < deadline);
        }
        finally
        {
            Volatile.Write(ref _inventoryWorker, 0);
            if (Volatile.Read(ref _refreshRequested) != 0) ScheduleSourceInventory();
        }
    }

    private void StartPersonWorker()
    {
        if (Interlocked.CompareExchange(ref _personWorker, 1, 0) != 0) return;
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            try
            {
                while (Interlocked.Exchange(ref _personRefresh, null) is { } refresh)
                {
                    try
                    {
                        refresh.Inventory.CapturePersonSources(this, refresh.Previous, refresh.Changed);
                        if (!refresh.Inventory.PersonGraphPending) Volatile.Write(ref PersonGraphFailure, "");
                    }
                    catch (Exception error)
                    {
                        Volatile.Write(ref PersonGraphFailure, error.GetType().Name);
                        _ = RetryPersonGraph(refresh);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _personWorker, 0);
                if (Volatile.Read(ref _personRefresh) != null) StartPersonWorker();
            }
        }, null);
    }

    private async Task RetryPersonGraph(PersonRefresh refresh)
    {
        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        if (!ReferenceEquals(Volatile.Read(ref _inventory), refresh.Inventory)
            || !refresh.Inventory.PersonGraphPending
            || !PersonalYouTubeNativeSourceBarrier.IsCurrent(refresh.Inventory.Version))
            return;
        if (Interlocked.CompareExchange(ref _personRefresh, refresh, null) == null)
            StartPersonWorker();
    }

    // A stream of folder writes can invalidate every full scan. After a
    // short optimistic wait, hold the request's existing read lease while
    // the single background worker finishes a stable revision. Bound this
    // extra time separately so a slow native read cannot monopolize writes.
    private SourceInventory? WaitForCapture(long version, long deadline, CancellationToken cancellationToken)
    {
        var until = Math.Min(deadline, Environment.TickCount64 + 5000);
        Interlocked.Increment(ref InventoryWaits);
        Interlocked.Increment(ref _waitingForCapture);
        try
        {
            ScheduleSourceInventory();
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var inventory = Volatile.Read(ref _inventory);
                if (inventory?.Version == version) return inventory;
                if (Volatile.Read(ref _inventoryWorker) == 0) break;
                cancellationToken.WaitHandle.WaitOne(20);
            } while (Environment.TickCount64 < until);
            return null;
        }
        finally { Interlocked.Decrement(ref _waitingForCapture); }
    }

    // Request-local measurements. The worker may build while callers wait.
    internal sealed class InventoryTiming
    {
        internal double OwnerLeaseMs, SourceLeaseMs, CaptureWaitMs, BuildMs;
    }

    private static double ElapsedMs(long started) =>
        (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;

    internal (SourceInventory? Inventory, IDisposable? Reader, long Version, HashSet<long>? Excluded) AcquireSourceInventory(
        CancellationToken cancellationToken, Func<IDisposable>? enterOwner = null, bool allowExclusions = false,
        bool homeFoldersOnly = false, bool requirePersonGraph = false, InventoryTiming? timing = null)
    {
        IDisposable? AcquireOwner()
        {
            var start = Stopwatch.GetTimestamp();
            var owner = enterOwner?.Invoke();
            if (timing != null) timing.OwnerLeaseMs += ElapsedMs(start);
            return owner;
        }
        var started = Environment.TickCount64;
        var deadline = started + (long)PersonalYouTubeTransferLease.MaximumWait.TotalMilliseconds;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = PersonalYouTubeNativeSourceBarrier.Snapshot();
            if (!state.Installed)
            {
                if (_library.GetType().FullName == "Emby.Server.Implementations.Library.LibraryManager")
                    throw new InvalidDataException("Native source barrier unavailable.");
                return (null, AcquireOwner(), 0, null);
            }
            var inventory = Volatile.Read(ref _inventory);
            var joinNext = !homeFoldersOnly && !requirePersonGraph && Environment.TickCount64 - started >= 500;
            if (joinNext || state.Writers == 0 && state.Waiting == 0)
            {
                HashSet<long>? excluded = null;
                if (inventory != null && inventory.Version != state.Version && allowExclusions)
                {
                    var changes = PersonalYouTubeNativeSourceBarrier.ChangesSince(inventory.Version);
                    if (changes is { Length: <= 500 } && inventory.CanExclude(changes))
                        excluded = changes.ToHashSet();
                }
                var needsCapture = !homeFoldersOnly && inventory?.Version != state.Version && excluded == null;
                var canRead = needsCapture
                    ? Environment.TickCount64 - started >= 500
                    : !requirePersonGraph || inventory?.PersonGraphPending == false;
                if (canRead)
                {
                    var owner = AcquireOwner();
                    var leaseStart = Stopwatch.GetTimestamp();
                    IDisposable? reader = null;
                    try
                    {
                        try
                        {
                            if (joinNext)
                            {
                                reader = PersonalYouTubeNativeSourceBarrier.TryEnterNextRead(deadline, cancellationToken, out var revision);
                                if (reader != null && revision != state.Version)
                                {
                                    // The previous exclusions were valid only for the old revision.
                                    state = state with { Version = revision };
                                    excluded = null;
                                    inventory = Volatile.Read(ref _inventory);
                                    needsCapture = inventory?.Version != revision;
                                }
                            }
                            else reader = PersonalYouTubeNativeSourceBarrier.EnterRead(state.Version);
                        }
                        catch (IOException) { }
                        if (timing != null) timing.SourceLeaseMs += ElapsedMs(leaseStart);
                        if (reader != null && homeFoldersOnly)
                            (inventory, excluded) = ReadHomeFolders(state.Version, cancellationToken);
                        else if (reader != null && needsCapture)
                        {
                            var waitStarted = Stopwatch.GetTimestamp();
                            inventory = WaitForCapture(state.Version, deadline, cancellationToken);
                            if (timing != null) timing.CaptureWaitMs += ElapsedMs(waitStarted);
                        }
                        if (reader != null && inventory != null && (!requirePersonGraph || !inventory.PersonGraphPending)
                            && (excluded == null ? inventory.Current(this, true)
                                : inventory.CurrentExcept(this, state.Version, excluded, readFolders: true, checkObjects: true)))
                        {
                            var lease = owner == null ? reader : PersonalYouTubeNativeSourceBarrier.Combine(owner, reader);
                            owner = reader = null;
                            if (timing != null) timing.BuildMs = inventory.BuildMs;
                            Interlocked.Increment(ref InventoryHits);
                            return (inventory, lease, state.Version, excluded);
                        }
                    }
                    finally { reader?.Dispose(); owner?.Dispose(); }
                }
            }
            ScheduleSourceInventory();
            if (cancellationToken.WaitHandle.WaitOne(20)) cancellationToken.ThrowIfCancellationRequested();
        } while (Environment.TickCount64 < deadline);
        throw new InvalidDataException("Native source inventory did not settle.");
    }

    private (SourceInventory Inventory, HashSet<long>? Excluded) ReadHomeFolders(long version, CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref _homeInventory);
        if (current != null)
        {
            if (current.Version == version && current.Current(this, true)) return (current, null);
            var changed = PersonalYouTubeNativeSourceBarrier.ChangesSince(current.Version);
            if (changed is { Length: <= 500 } && current.CanExclude(changed))
            {
                var excluded = changed.ToHashSet();
                if (current.CurrentExcept(this, version, excluded, readFolders: true, checkObjects: true))
                    return (current, excluded);
            }
        }
        // HomeSections expands the user root's immediate views. Media within
        // those sections goes through the separately guarded SectionItems route.
        var root = _library.GetUserRootFolder();
        var folders = PersonalYouTubeItemListGate.NativeRead(() => root.GetItemList(new InternalItemsQuery {
            EnableTotalRecordCount = false, IncludeHiddenUserViews = true,
            IncludeLiveTVView = true, GroupByPresentationUniqueKey = false
        }, null, cancellationToken)).OfType<Folder>().Cast<BaseItem>().ToArray();
        var snapshot = new SourceInventory(this, folders, version);
        if (snapshot.Current(this, true))
        {
            snapshot.PreserveCacheReferencesUnderLease(this);
            Volatile.Write(ref _homeInventory, snapshot);
        }
        return (snapshot, null);
    }
}
