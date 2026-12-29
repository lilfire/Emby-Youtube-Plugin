using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NativeItem = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Records private creation before native indexing. This is not an Emby
// publisher or access hook. Consumers must use this combined decision rather
// than treating registered-but-preparing bindings as publishable.
internal sealed class PersonalYouTubePublicationJournal
{
    internal sealed record Entry(Guid OwnerUserId, Guid CollectionId, Guid GenerationId,
        long CreationRevision, string State, NativeItem? Root, Guid? ReservedRootId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MediaIdentity = null);
    private sealed record Document(int Version, Entry[] Entries);
    private sealed record OwnerDocument(Guid Owner, Document Journal, string Digest);
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;
    private readonly string _marker;
    private readonly string _owners;
    private readonly string _mediaRoot;
    private readonly object _gate;
    private readonly PersonalYouTubeStore _profiles;
    private readonly PersonalYouTubeNativeBindings _bindings;
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal PersonalYouTubePublicationJournal(string directory)
    {
        var root = Path.GetFullPath(directory);
        _path = Path.Combine(root, "publication-journal.json");
        _marker = Path.Combine(root, "publication-journal.required");
        _owners = Path.Combine(root, "publication-owners");
        _mediaRoot = Path.Combine(root, "media");
        _gate = Gates.GetOrAdd(root, _ => new object());
        _profiles = new(root); _bindings = new(root);
    }
    internal string[] InternalCacheRoots()
    {
        var personal = Path.GetDirectoryName(_path)!;
        var data = Path.GetDirectoryName(personal)!;
        var nativeLayout = Path.GetFileName(personal).Equals("youtube-personal", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(data).Equals("data", StringComparison.OrdinalIgnoreCase);
        var programData = nativeLayout ? Path.GetDirectoryName(data)! : personal;
        return new[] { Path.Combine(programData, "sync"), Path.Combine(programData, "private-live") };
    }
    internal bool IsInternalCachePath(string canonical)
        => InternalCacheRoots().Any(root => Under(canonical, root) || Under(root, canonical));
    internal string MediaPath(Entry entry) => Path.Combine(_mediaRoot,
        entry.OwnerUserId.ToString("N"), entry.CollectionId.ToString("N"), entry.GenerationId.ToString("N"));
    internal bool IsPrivatePath(string canonical) => Under(canonical, _mediaRoot);
    internal Entry[] Pending()
    {
        return Entries().Where(entry => entry.State == "Preparing").ToArray();
    }
    internal Entry[] Entries() { using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Load().Entries.ToArray(); }
    internal Entry[] Entries(Guid owner)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
            return Load(owner).Entries.Where(entry => entry.OwnerUserId == owner).ToArray();
    }
    private static bool Under(string path, string root) => path.Equals(root, PathComparison)
        || path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
    private bool Partitioned()
    {
        if (!File.Exists(_marker)) return false;
        var marker = File.ReadAllBytes(_marker);
        if (marker.Length != 1 || marker[0] is not (1 or 2))
            throw new InvalidDataException("Unknown private publication layout.");
        return marker[0] == 2;
    }
    private string OwnerFile(Guid owner) => Path.Combine(_owners, owner.ToString("N") + ".json");
    private static string Digest(Document doc)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(doc)));
    private Document LoadOwner(Guid owner)
    {
        var path = OwnerFile(owner);
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (!File.Exists(path))
        {
            if (File.Exists(path + ".required") || Directory.Exists(Path.Combine(_mediaRoot, owner.ToString("N"))))
                throw new InvalidDataException("Required owner journal unavailable.");
            return new(1, Array.Empty<Entry>());
        }
        if (!File.Exists(path + ".required") || !File.ReadAllBytes(path + ".required").SequenceEqual(new byte[] { 1 }))
            throw new InvalidDataException("Owner journal marker unavailable.");
        OwnerDocument saved;
        try { saved = JsonSerializer.Deserialize<OwnerDocument>(File.ReadAllBytes(path)) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid owner journal."); }
        var doc = Validate(saved.Journal);
        if (saved.Owner != owner || doc.Entries.Any(e => e.OwnerUserId != owner) || saved.Digest != Digest(doc))
            throw new InvalidDataException("Owner journal identity or integrity mismatch.");
        return doc;
    }
    private Document Load(Guid? owner = null)
    {
        if (!Partitioned()) return LoadLegacy();
        PersonalYouTubeSyncLedger.NoLinks(_owners);
        if (!Directory.Exists(_owners)) throw new InvalidDataException("Owner journals unavailable.");
        if (owner.HasValue) return LoadOwner(owner.Value);
        var entries = new List<Entry>();
        foreach (var path in Directory.EnumerateFiles(_owners, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
            try { entries.AddRange(LoadOwner(id).Entries); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // Independent classification still denies this owner's aliases
                // and private paths. Never infer permission from a missing entry.
            }
        }
        return Validate(new(1, entries.ToArray()));
    }
    private Document LoadLegacy()
    {
        if (!File.Exists(_path))
        {
            if (File.Exists(_marker) || Directory.Exists(_mediaRoot) || Directory.Exists(_owners))
                throw new InvalidDataException("Required private publication journal unavailable.");
            return new(1, Array.Empty<Entry>());
        }
        if (!File.Exists(_marker)) throw new InvalidDataException("Private publication marker unavailable.");
        Document document;
        try { document = JsonSerializer.Deserialize<Document>(File.ReadAllText(_path)) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid private publication journal."); }
        return Validate(document);
    }
    private static Document Validate(Document document)
    {
        if (document == null || document.Version != 1 || document.Entries == null
            || document.Entries.Any(entry => entry == null || entry.OwnerUserId == Guid.Empty || entry.CollectionId == Guid.Empty
                || entry.GenerationId == Guid.Empty || entry.CreationRevision <= 0 || entry.State is not ("Preparing" or "Active")
                || entry.State == "Preparing" && entry.Root.HasValue
                || entry.ReservedRootId == Guid.Empty
                || entry.MediaIdentity != null && !PersonalYouTubeDirectoryIdentity.Valid(entry.MediaIdentity)
                || entry.State == "Active" && (!entry.Root.HasValue || entry.Root.Value.InternalId <= 0 || entry.Root.Value.ItemId == Guid.Empty
                    || entry.ReservedRootId.HasValue && entry.ReservedRootId != entry.Root.Value.ItemId))
            || document.Entries.Select(entry => entry.GenerationId).Distinct().Count() != document.Entries.Length
            || document.Entries.Where(entry => entry.ReservedRootId.HasValue).Select(entry => entry.ReservedRootId).Distinct().Count()
                != document.Entries.Count(entry => entry.ReservedRootId.HasValue))
            throw new InvalidDataException("Invalid private publication identity or state.");
        return document;
    }
    private string? DirectoryIdentity(Entry entry)
    {
        var media = MediaPath(entry);
        var identity = Directory.Exists(media) ? PersonalYouTubeDirectoryIdentity.Read(media) : null;
        if (entry.MediaIdentity != null && identity != entry.MediaIdentity)
            throw new InvalidDataException("Publication media directory changed.");
        return identity;
    }
    private static void Replace(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = PersonalYouTubeStorage.Create(temporary))
            { file.Write(bytes); file.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private void SaveOwner(Guid owner, Document document)
    {
        var path = OwnerFile(owner);
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (!File.Exists(path + ".required")) Replace(path + ".required", new byte[] { 1 });
        Replace(path, JsonSerializer.SerializeToUtf8Bytes(new OwnerDocument(owner, document, Digest(document))));
    }
    // Commit the layout switch only after every validated legacy entry has
    // been copied. A failed migration leaves the legacy journal authoritative.
    internal void MigrateOwners()
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            if (Partitioned()) return;
            var legacy = LoadLegacy();
            if (!File.Exists(_path)) Persist(Guid.Empty, legacy);
            var ledger = _bindings.ReadLedger();
            new PersonalYouTubePrivateScopes(Path.GetDirectoryName(_path)!).Reconcile(ledger.Items, legacy.Entries);
            PersonalYouTubeSyncLedger.NoLinks(_owners);
            PersonalYouTubeStorage.CreateDirectory(_owners);
            foreach (var group in legacy.Entries.GroupBy(entry => entry.OwnerUserId))
                SaveOwner(group.Key, new(1, group.ToArray()));
            Replace(_marker, new byte[] { 2 });
            File.Delete(_path);
        }
    }
    private void Persist(Guid owner, Document document)
    {
        if (Partitioned())
        {
            SaveOwner(owner, document);
            return;
        }
        PersonalYouTubeStorage.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (!File.Exists(_marker))
        {
            using var marker = PersonalYouTubeStorage.Create(_marker);
            marker.Write(new byte[] { 1 }); marker.Flush(true);
        }
        Replace(_path, JsonSerializer.SerializeToUtf8Bytes(document));
    }
    internal Entry Begin(PersonalYouTubeStore.Prepared snapshot)
    {
        PersonalYouTubeDispatchGuard.RequireLegacyProtection();
        Entry? result = null;
        if (!_profiles.PublishIfCurrent(snapshot, () =>
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
            {
                var doc = Load(snapshot.OwnerUserId);
                result = doc.Entries.SingleOrDefault(entry => entry.GenerationId == snapshot.GenerationId);
                if (result != null)
                {
                    if (result.OwnerUserId != snapshot.OwnerUserId || result.CollectionId != snapshot.CollectionId
                        || result.CreationRevision != snapshot.Revision)
                        throw new InvalidOperationException("Private publication identity changed.");
                    return;
                }
                result = new(snapshot.OwnerUserId, snapshot.CollectionId, snapshot.GenerationId, snapshot.Revision, "Preparing", null);
                new PersonalYouTubePrivateScopes(Path.GetDirectoryName(_path)!).Remember(snapshot);
                Persist(snapshot.OwnerUserId, new(1, doc.Entries.Append(result).ToArray()));
            }
        })) throw new InvalidOperationException("Private publication snapshot is stale.");
        return result!;
    }
    // Call synchronously before the native root becomes externally observable.
    // The caller must hold a trusted creation context; names/client parameters
    // alone cannot authorize this reservation. Failure must abort native create.
    internal bool ReserveRootIdentity(PersonalYouTubeStore.Prepared snapshot, Guid rootId)
    {
        if (rootId == Guid.Empty) throw new ArgumentException("Native root identity required.");
        return _profiles.PublishIfCurrent(snapshot, () =>
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
            {
                var doc = Load(snapshot.OwnerUserId);
                var pending = doc.Entries.SingleOrDefault(entry => entry.GenerationId == snapshot.GenerationId);
                if (pending == null || pending.State != "Preparing" || pending.OwnerUserId != snapshot.OwnerUserId
                    || pending.CollectionId != snapshot.CollectionId || pending.CreationRevision != snapshot.Revision
                    || pending.ReservedRootId.HasValue && pending.ReservedRootId != rootId
                    || Load().Entries.Any(entry => entry != pending && (entry.ReservedRootId == rootId || entry.Root?.ItemId == rootId))
                    || _bindings.Find(rootId.ToString("N")) != null)
                    throw new InvalidOperationException("Native root identity cannot be reserved.");
                var identity = DirectoryIdentity(pending);
                if (pending.ReservedRootId == rootId) return;
                new PersonalYouTubePrivateScopes(Path.GetDirectoryName(_path)!).Remember(snapshot, rootId);
                Persist(snapshot.OwnerUserId, new(1, doc.Entries.Select(entry => entry == pending
                    ? entry with { ReservedRootId = rootId, MediaIdentity = identity } : entry).ToArray()));
            }
        });
    }
    internal bool Activate(PersonalYouTubeStore.Prepared snapshot, NativeItem nativeRoot)
    {
        return _profiles.PublishIfCurrent(snapshot, () =>
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
            {
                var doc = Load(snapshot.OwnerUserId);
                var pending = doc.Entries.SingleOrDefault(entry => entry.GenerationId == snapshot.GenerationId);
                if (pending == null || pending.OwnerUserId != snapshot.OwnerUserId || pending.CollectionId != snapshot.CollectionId
                    || pending.CreationRevision != snapshot.Revision)
                    throw new InvalidOperationException("Private publication was not prepared.");
                var bound = _bindings.Find(nativeRoot.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (bound == null || bound.InternalId != nativeRoot.InternalId || bound.ItemId != nativeRoot.ItemId
                    || bound.OwnerUserId != snapshot.OwnerUserId || bound.CollectionId != snapshot.CollectionId || bound.GenerationId != snapshot.GenerationId
                    || pending.State == "Active" && pending.Root != nativeRoot
                    || pending.ReservedRootId.HasValue && pending.ReservedRootId != nativeRoot.ItemId)
                    throw new InvalidOperationException("Private root is not durably bound.");
                var identity = DirectoryIdentity(pending);
                if (pending.State == "Active") return;
                Persist(snapshot.OwnerUserId, new(1, doc.Entries.Select(entry => entry == pending
                    ? entry with { State = "Active", Root = nativeRoot, MediaIdentity = identity } : entry).ToArray()));
            }
        });
    }
    internal Access DecideItem(NativeItem item, IEnumerable<NativeItem> ancestors, Guid authenticatedOwner, string? actualPath)
        => DecideSources(item, ancestors, authenticatedOwner, string.IsNullOrEmpty(actualPath) ? Array.Empty<string>() : new[] { actualPath });
    // The native resolver has established absence. Retired/reserved identities
    // must still be private; no missing native object can grant owner access.
    // A stopped-server backup creates new filesystem objects. Only the
    // explicit restore path may replace an identity after content verification.
    internal void ConfirmRestoredDirectory(Entry verified, string identity)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var doc = LoadOwner(verified.OwnerUserId);
            if (!doc.Entries.Contains(verified) || verified.State != "Active" ||
                PersonalYouTubeDirectoryIdentity.Read(MediaPath(verified)) != identity)
                throw new InvalidDataException("Restored publication changed.");
            SaveOwner(verified.OwnerUserId, new(1, doc.Entries.Select(entry =>
                entry == verified ? entry with { MediaIdentity = identity } : entry).ToArray()));
        }
    }
    internal Access DecideAbsentReference(string reference)
    {
        long? number = null; Guid? guid = null;
        if (long.TryParse(reference, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0)
            number = id;
        else if (Guid.TryParse(reference, out var itemId) && itemId != Guid.Empty) guid = itemId;
        return ReadSnapshot().ContainsAlias(number, guid) ? Access.Denied : Access.Unknown;
    }
    internal long[] DeniedRegisteredIds(Guid authenticatedOwner)
        => ReadSnapshot().DeniedRegisteredIds(authenticatedOwner);
    // Include configured physical locations for virtual roots whose own Path
    // is elsewhere. These locations must be obtained from the native server.
    internal Access DecideSources(NativeItem item, IEnumerable<NativeItem> ancestors, Guid authenticatedOwner, IEnumerable<string> actualSources)
        => ReadSnapshot().DecideSources(item, ancestors.ToArray(), authenticatedOwner, actualSources);
    // One validated read of ledger and journal for a single list request.
    // A missing/corrupt required file fails the whole read, as per item before.
    internal Snapshot ReadSnapshot()
    {
        var authority = new PersonalYouTubePrivateScopes(Path.GetDirectoryName(_path)!);
        try
        {
            var ledger = _bindings.ReadLedger();
            Document doc;
            using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) doc = Load();
            return new(this, ledger, doc.Entries, authority.Reconcile(ledger.Items, doc.Entries));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { return new(this, null, Array.Empty<Entry>(), authority.ReadComplete()); }
    }
    internal sealed class Snapshot
    {
        internal PersonalYouTubePrivateScopes.Snapshot Classifications => _authority;
        private readonly PersonalYouTubePublicationJournal _journal;
        private readonly PersonalYouTubeNativeBindings.Ledger? _ledger;
        private readonly PersonalYouTubePrivateScopes.Snapshot _authority;
        private readonly Dictionary<Guid, Entry> _entries;
        private readonly Dictionary<Guid, PersonalYouTubeStore.View?> _profiles = new();
        private readonly Entry[] _reserved;
        private readonly (Entry Entry, string Media)[] _media;
        private readonly string[] _internalCaches;
        internal long[] PrivateNumbers => _authority.Numbers;
        internal Guid[] PrivateGuids => _authority.Guids;
        internal bool ContainsAlias(long? number, Guid? guid) => _authority.Contains(number, guid);
        internal Snapshot(PersonalYouTubePublicationJournal journal, PersonalYouTubeNativeBindings.Ledger? ledger, Entry[] entries, PersonalYouTubePrivateScopes.Snapshot authority)
        {
            _journal = journal; _ledger = ledger; _authority = authority;
            _entries = entries.ToDictionary(entry => entry.GenerationId);
            _reserved = entries.Where(entry => entry.ReservedRootId.HasValue).ToArray();
            _media = entries.Select(entry => (entry, journal.MediaPath(entry))).ToArray();
            _internalCaches = journal.InternalCacheRoots();
        }
        // A binding classifies an identity. Only a matching active publication
        // at the current profile revision can grant access, even without a path.
        private Entry? ActivePublication(PersonalYouTubeNativeBindings.Binding binding, Guid owner)
        {
            if (owner == Guid.Empty || owner != binding.OwnerUserId
                || !_entries.TryGetValue(binding.GenerationId, out var entry)
                || entry.State != "Active" || entry.OwnerUserId != owner || entry.CollectionId != binding.CollectionId
                || entry.Root is not NativeItem root) return null;
            var rootBinding = _ledger!.FindInternal(root.InternalId);
            if (rootBinding == null || rootBinding.Derived || rootBinding.ItemId != root.ItemId
                || rootBinding.OwnerUserId != owner || rootBinding.CollectionId != entry.CollectionId
                || rootBinding.GenerationId != entry.GenerationId) return null;
            if (!_profiles.TryGetValue(owner, out var profile))
            {
                try { profile = _journal._profiles.Read(owner); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                { profile = null; }
                _profiles[owner] = profile;
            }
            return profile != null && profile.State == "Draft" && profile.CollectionId == entry.CollectionId
                && profile.GenerationId == entry.GenerationId && profile.Revision == entry.CreationRevision ? entry : null;
        }
        internal long[] DeniedRegisteredIds(Guid owner)
        {
            var denied = _authority.Numbers;
            if (_ledger == null) return denied;
            return denied.Where(number =>
            {
                var binding = _ledger.FindInternal(number);
                return binding == null || ActivePublication(binding, owner) == null;
            }).ToArray();
        }
        internal Access DecideSources(NativeItem item, NativeItem[] parents, Guid authenticatedOwner, IEnumerable<string> actualSources)
        {
            if (item.InternalId <= 0 || item.ItemId == Guid.Empty || parents.Length > 512
                || parents.Any(parent => parent.InternalId <= 0 || parent.ItemId == Guid.Empty))
                throw new ArgumentException("Actual native identities required.");
            var sources = actualSources.ToArray();
            if (sources.Length > 512) throw new ArgumentException("Too many native source locations.");
            // Internal transport caches are never library media sources. A
            // manual library over a cache (or its parent) must not turn a
            // private derived file into an ordinary unbound native item.
            foreach (var source in sources.Where(path => !string.IsNullOrEmpty(path)))
            {
                var path = Path.GetFullPath(source);
                if (_internalCaches.Any(root => Under(path, root) || Under(root, path))) return Access.Denied;
            }
            var classifiedPrivate = _authority.Contains(item) || parents.Any(_authority.Contains);
            if (_ledger == null)
            {
                // The complete independent authority only classifies. When
                // either publication document is unavailable, quarantine every
                // known/private-path source; never reconstruct owner permission.
                return classifiedPrivate || sources.Where(path => !string.IsNullOrEmpty(path))
                    .Any(path => Under(Path.GetFullPath(path), _journal._mediaRoot)) ? Access.Denied : Access.Unknown;
            }
            var native = _ledger.DecideItem(item, parents, authenticatedOwner);
            if (native == Access.Unknown && classifiedPrivate) return Access.Denied;
            foreach (var reserved in _reserved.Where(entry => entry.ReservedRootId == item.ItemId || parents.Any(parent => parent.ItemId == entry.ReservedRootId)))
                if (reserved.State != "Active" || reserved.OwnerUserId != authenticatedOwner
                    || !(reserved.Root == item || reserved.Root.HasValue && parents.Contains(reserved.Root.Value))) return Access.Denied;
            Entry? pathEntry = null;
            foreach (var actualPath in sources.Where(path => !string.IsNullOrEmpty(path)))
            {
                var path = Path.GetFullPath(actualPath);
                if (Under(path, _journal._mediaRoot))
                {
                    var matched = _media.Where(value => Under(path, value.Media)).Select(value => value.Entry).SingleOrDefault();
                    if (matched == null || matched.State != "Active" || pathEntry != null && pathEntry != matched) return Access.Denied;
                    pathEntry = matched;
                }
            }
            var binding = _ledger.FindInternal(item.InternalId);
            if(binding != null && _authority.Origins(parents.Append(item)).Any(origin => origin.Owner != binding.OwnerUserId
                || origin.Collection != binding.CollectionId || origin.Generation != binding.GenerationId)) return Access.Denied;
            var entry = binding == null ? null : ActivePublication(binding, authenticatedOwner);
            if (pathEntry != null && entry != pathEntry) return Access.Denied;
            if (binding != null && (entry == null || !binding.Derived && entry.Root != item && !parents.Contains(entry.Root!.Value)))
                return Access.Denied;
            return native;
        }
    }
}
