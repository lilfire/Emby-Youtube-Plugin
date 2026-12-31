using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Emby.YouTubePlugin;

// Server-owned profile storage. This does not publish or authorize native media.
internal sealed partial class PersonalYouTubeStore
{
    internal sealed record View(Guid OwnerUserId, Guid CollectionId, Guid GenerationId,
        long Revision, long KeyRevision, string State, string[] Channels, bool HasApiKey)
    {
        internal DateTimeOffset ServerQuotaFrom { get; init; }
        internal DailyUsage? Usage { get; init; }
        internal bool HideShorts { get; init; }
        internal Guid HistoryLink { get; init; }
        internal bool PersonalOAuth { get; init; }
    }
    internal sealed record DailyUsage(DateTime Day, long SearchCalls, long OtherUnits);
    internal sealed record Prepared(Guid OwnerUserId, Guid CollectionId, Guid GenerationId,
        long Revision, long KeyRevision, string[] Channels, string? ApiKey)
    {
        internal bool HideShorts { get; init; }
        internal Guid HistoryLink { get; init; }
        internal bool PersonalOAuth { get; init; }
    }
    internal sealed class Generation
    {
        public Guid CollectionId { get; set; }
        public Guid GenerationId { get; set; }
        public string State { get; set; } = "Draft";
        public long KeyRevision { get; set; }
        public string[] Channels { get; set; } = Array.Empty<string>();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, HashSet<string>>? PlayedVideos { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, Dictionary<string, DateTimeOffset>>? LastStarts { get; set; }
        // One credential slot. HistoryLink selects a separately authenticated OAuth refresh token.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid HistoryLink { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool PersonalOAuth { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, VideoProgress>? Progress { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public HistoryImport? CompletedImport { get; set; }
        public string? EncryptedApiKey { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DailyUsage? Usage { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PendingApiKey { get; set; }
    }
    internal sealed class Document
    {
        public int Version { get; set; } = 1;
        public Guid OwnerUserId { get; set; }
        // Kept across delete/recreate. Commit the cooldown with the key removal.
        public DateTimeOffset ServerQuotaFrom { get; set; }
        public bool HideShorts { get; set; }
        public long Revision { get; set; }
        public Generation Current { get; set; } = new();
        public Generation[] Retired { get; set; } = Array.Empty<Generation>();
    }
    private readonly string _root;
    private readonly PersonalYouTubeStorage _storage;
    // List and watched-state queries only need this flag. Keep it independent
    // of the optional personal catalog and refresh it under the profile lock.
    private static readonly ConcurrentDictionary<(PersonalYouTubeStorage, Guid), bool> ShortsPreferences = new();
    internal bool HidesShorts(Guid owner)
    {
        var key = (_storage, owner);
        if (ShortsPreferences.TryGetValue(key, out var hidden)) return hidden;
        using var scope = _storage.Enter();
        return ShortsPreferences.GetOrAdd(key, _ => Load(owner)?.HideShorts == true);
    }
    internal PersonalYouTubeStore(string directory)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _storage = PersonalYouTubeStorage.For(_root);
    }
    private string ProfilePath(Guid owner)
    {
        if (owner == Guid.Empty) throw new ArgumentException("An authenticated owner is required.");
        return Path.Combine(_root, owner.ToString("N") + ".json");
    }
    private static bool ValidChannels(string[]? channels) => channels != null && channels.Length <= 100
        && channels.All(value => value != null && Regex.IsMatch(value, @"\AUC[A-Za-z0-9_-]{22}\z"))
        && channels.Distinct(StringComparer.Ordinal).Count() == channels.Length;
    private Document? Load(Guid owner, bool scrub = false)
    {
        var path = ProfilePath(owner);
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (!File.Exists(path)) return null;
        Document doc;
        try { doc = JsonSerializer.Deserialize<Document>(File.ReadAllText(path)) ?? throw new InvalidDataException(); }
        catch (JsonException) { throw new InvalidDataException("Invalid personal YouTube profile."); }
        if (doc.Version != 1 || doc.OwnerUserId != owner || doc.Revision <= 0 || doc.Current == null
            || doc.Retired == null || doc.Current.CollectionId == Guid.Empty || doc.Current.GenerationId == Guid.Empty
            || doc.Current.State is not ("Draft" or "Deleted") || doc.Current.KeyRevision < 0
            || !ValidChannels(doc.Current.Channels)
            || doc.Current.PersonalOAuth && doc.Current.HistoryLink == Guid.Empty
            || doc.Current.HistoryLink != Guid.Empty && doc.Current.EncryptedApiKey == null
            || doc.Current.PendingApiKey != null && doc.Current.EncryptedApiKey == null
            || doc.Current.EncryptedApiKey != null && (doc.Current.KeyRevision == 0 || doc.Current.State == "Deleted")
            || doc.Current.State == "Deleted" && doc.Current.Channels.Length != 0
            || doc.Retired.Any(value => value == null || value.CollectionId != doc.Current.CollectionId
                || value.GenerationId == Guid.Empty || value.State != "Deleted" || value.EncryptedApiKey != null || value.PendingApiKey != null
                || value.KeyRevision < 0 || value.Channels == null || value.Channels.Length != 0)
            || doc.Retired.Select(value => value.GenerationId).Append(doc.Current.GenerationId).Distinct().Count() != doc.Retired.Length + 1)
            throw new InvalidDataException("Invalid personal YouTube profile ownership or lifecycle.");
        var history = PersonalYouTubeRecoveryHistory.For(_root);
        if (history != null && !history.IsCurrent(PublicView(doc)))
        {
            // Keep the restored generation's identity for cleanup, but never
            // allow its credentials or content to be used again.
            bool needsWrite = scrub && doc.Current.State != "Deleted";
            doc.Current.State = "Deleted";
            doc.HideShorts = false;
            doc.Current.PlayedVideos = null;
            doc.Current.LastStarts = null;
            doc.Current.PersonalOAuth = false; doc.Current.HistoryLink = Guid.Empty;
            doc.Current.CompletedImport = null;
            doc.Current.Progress = null;
            doc.Current.EncryptedApiKey = null;
            doc.Current.Usage = null;
            doc.Current.PendingApiKey = null;
            doc.Current.Channels = Array.Empty<string>();
            if (needsWrite) Replace(path, JsonSerializer.SerializeToUtf8Bytes(doc));
        }
        return doc;
    }
    private static View PublicView(Document doc) => new(doc.OwnerUserId, doc.Current.CollectionId,
        doc.Current.GenerationId, doc.Revision, doc.Current.KeyRevision, doc.Current.State,
        doc.Current.Channels.ToArray(), doc.Current.EncryptedApiKey != null && doc.Current.HistoryLink == Guid.Empty)
        { HistoryLink = doc.Current.HistoryLink, PersonalOAuth = doc.Current.PersonalOAuth, Usage = doc.Current.Usage, ServerQuotaFrom = doc.ServerQuotaFrom, HideShorts = doc.HideShorts };

    // Count only actual sends under the same owner lock as key replacement.
    // Usage is metadata, never a settings edit or a new publication revision.
    internal void RecordPersonalCall(Guid owner, long revision, string endpoint)
    {
        using var scope = _storage.Enter();
        var doc = Load(owner);
        if (doc == null || doc.Revision != revision || doc.Current.EncryptedApiKey == null)
            throw new InvalidOperationException("Personal YouTube profile changed.");
        var today = QuotaTracker.CurrentQuotaDay();
        var previous = doc.Current.Usage;
        var usage = previous?.Day == today ? previous : new DailyUsage(today, 0, 0);
        var charge = QuotaTracker.Classify(endpoint);
        doc.Current.Usage = usage with
        {
            SearchCalls = usage.SearchCalls + charge.Searches,
            OtherUnits = usage.OtherUnits + charge.Units
        };
        Replace(ProfilePath(owner), JsonSerializer.SerializeToUtf8Bytes(doc));
    }

    internal View Read(Guid owner)
    {
        if (!File.Exists(ProfilePath(owner)))
            return new(owner, Guid.Empty, Guid.Empty, 0, 0, "Absent", Array.Empty<string>(), false);
        using (_storage.Enter())
        {
            var doc = Load(owner);
            return doc == null ? new(owner, Guid.Empty, Guid.Empty, 0, 0, "Absent", Array.Empty<string>(), false) : PublicView(doc);
        }
    }
    internal Guid[] RetiredGenerations(Guid owner)
    {
        using (_storage.Enter())
            return Load(owner)?.Retired.Select(generation => generation.GenerationId).ToArray() ?? Array.Empty<Guid>();
    }
    internal View Save(Guid owner, long expectedRevision, string[] channels, string? apiKey, bool clearApiKey)
        => SaveCore(owner, expectedRevision, channels, apiKey, clearApiKey, false);
    internal View SaveForRefresh(Guid owner, long expectedRevision, string[] channels, string? apiKey, bool clearApiKey)
        => SaveCore(owner, expectedRevision, channels, apiKey, clearApiKey, true);
    internal View SaveCancellable(Guid owner, long expectedRevision, string[] channels, string? apiKey, bool clearApiKey,
        bool replacePublished, CancellationToken cancellationToken, bool? hideShorts = null)
        => SaveCore(owner, expectedRevision, channels, apiKey, clearApiKey, replacePublished, cancellationToken, hideShorts, skipUnchanged: true);
    private View SaveCore(Guid owner, long expectedRevision, string[] channels, string? apiKey, bool clearApiKey, bool replacePublished,
        CancellationToken cancellationToken = default, bool? hideShorts = null, bool skipUnchanged = false, Guid newLink = default, bool disconnect = false, bool personalOAuth = false)
    {
        if (channels == null || channels.Length > 100 || channels.Any(value => value == null
            || !Regex.IsMatch(value, @"\AUC[A-Za-z0-9_-]{22}\z")))
            throw new ArgumentException("Expected canonical YouTube channel IDs.");
        if (apiKey != null && (apiKey.Length == 0 || apiKey.Length > (newLink == Guid.Empty ? 256 : personalOAuth ? 8192 : 4096) || apiKey.Any(value => value < 33 || value > 126))
            || clearApiKey && apiKey != null)
            throw new ArgumentException("Invalid API key update.");
        using var transfer = PersonalYouTubeTransferLease.EnterCancellable(_root, owner, cancellationToken);
        using (_storage.Enter(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var doc = Load(owner);
            if ((doc?.Revision ?? 0) != expectedRevision) throw new InvalidOperationException("Profile revision changed.");
            if (doc != null && doc.Current.HistoryLink != Guid.Empty && !disconnect && !(personalOAuth && !doc.Current.PersonalOAuth && newLink != Guid.Empty) && (apiKey != null || clearApiKey))
                throw new InvalidOperationException("Disconnect the account first.");
            if (disconnect && (doc == null || doc.Current.HistoryLink == Guid.Empty)) throw new InvalidOperationException();
            var retainedKey = doc?.Current.EncryptedApiKey != null ? Decrypt(doc) : null;
            channels = channels.Distinct(StringComparer.Ordinal).ToArray();
            if (!disconnect && newLink == Guid.Empty && skipUnchanged && doc?.Current.State == "Draft" && channels.SequenceEqual(doc.Current.Channels)
                && (!hideShorts.HasValue || hideShorts.Value == doc.HideShorts)
                && (clearApiKey ? retainedKey == null : apiKey == null || apiKey == retainedKey))
                return PublicView(doc);
            doc ??= new Document { OwnerUserId = owner, Current = new() { CollectionId = Guid.NewGuid(), GenerationId = Guid.NewGuid() } };
            if (doc.Current.State == "Deleted")
            {
                doc.Retired = doc.Retired.Append(doc.Current).ToArray();
                doc.Current = new() { CollectionId = doc.Current.CollectionId, GenerationId = Guid.NewGuid() };
            }
            else if(replacePublished && new PersonalYouTubePublicationJournal(_root).Entries(owner).Any(entry => entry.GenerationId == doc.Current.GenerationId))
            {
                var key = apiKey == null && !clearApiKey ? retainedKey : null;
                var old = doc.Current;
                doc.Retired = doc.Retired.Append(new Generation { CollectionId = old.CollectionId, GenerationId = old.GenerationId, State = "Deleted", KeyRevision = old.KeyRevision }).ToArray();
                doc.Current = new Generation { CollectionId = old.CollectionId, GenerationId = Guid.NewGuid(), KeyRevision = old.KeyRevision, Usage = old.Usage };
                if (key != null) { doc.Current.HistoryLink = old.HistoryLink; doc.Current.PersonalOAuth = old.PersonalOAuth; }
                if(key != null) doc.Current.EncryptedApiKey = Encrypt(doc, key);
            }
            if (channels.Except(doc.Current.Channels, StringComparer.Ordinal).Any()
                || doc.HideShorts && hideShorts == false) doc.Current.CompletedImport = null;
            doc.Current.Channels = channels;
            if (hideShorts.HasValue) doc.HideShorts = hideShorts.Value;
            if (doc.Current.PlayedVideos is { } played)
                foreach (var removed in played.Keys.Except(doc.Current.Channels).ToArray())
                    played.Remove(removed);
            if (doc.Current.LastStarts is { } history)
                foreach (var removed in history.Keys.Except(doc.Current.Channels).ToArray())
                    history.Remove(removed);
            if (doc.Current.Progress is { } progress)
                foreach (var entry in progress.Where(p => !channels.Contains(p.Value.Channel)).ToArray())
                    progress.Remove(entry.Key);
            if (clearApiKey || apiKey != null)
            {
                if (clearApiKey || apiKey != retainedKey) doc.Current.Usage = null;
                if (clearApiKey && retainedKey != null) doc.ServerQuotaFrom = QuotaTracker.NextResetUtc();
                doc.Current.CompletedImport = null;
                doc.Current.HistoryLink = newLink;
                doc.Current.PersonalOAuth = personalOAuth;
                if (disconnect || newLink != Guid.Empty) doc.Current.Progress = null;
                doc.Current.KeyRevision = checked(doc.Current.KeyRevision + 1);
                doc.Current.EncryptedApiKey = apiKey == null ? null : Encrypt(doc, apiKey);
                doc.Current.PendingApiKey = null;
            }
            doc.Revision = checked(doc.Revision + 1);
            cancellationToken.ThrowIfCancellationRequested();
            Persist(doc);
            return PublicView(doc);
        }
    }
    internal View Delete(Guid owner, long expectedRevision)
        => DeleteCancellable(owner, expectedRevision, CancellationToken.None);
    internal View DeleteCancellable(Guid owner, long expectedRevision, CancellationToken cancellationToken)
    {
        using var transfer = PersonalYouTubeTransferLease.EnterCancellable(_root, owner, cancellationToken);
        using (_storage.Enter(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var doc = Load(owner) ?? throw new InvalidOperationException("Profile unavailable.");
            if (doc.Revision != expectedRevision) throw new InvalidOperationException("Profile revision changed.");
            if (doc.Current.State == "Deleted") return PublicView(doc);
            Revoke(doc);
            cancellationToken.ThrowIfCancellationRequested();
            Persist(doc);
            return PublicView(doc);
        }
    }
    // Account removal must work even when the key is lost. Retain only the
    // generation identities needed for authorized cleanup and stale IDs.
    internal bool RevokeAccount(Guid owner)
    {
        using var scope = _storage.Enter();
        var doc = Load(owner, scrub: true);
        if (doc == null) return false;
        if (doc.Current.State == "Deleted") { PruneListings(doc); return true; }
        Revoke(doc);
        Persist(doc);
        return true;
    }
    internal View Recover(Guid owner)
    {
        using var scope = _storage.Enter();
        var doc = Load(owner, scrub: true) ?? throw new InvalidDataException("Missing profile during recovery.");
        PruneListings(doc);
        return PublicView(doc);
    }
    private static void Revoke(Document doc)
    {
        if (doc.Current.EncryptedApiKey != null) doc.ServerQuotaFrom = QuotaTracker.NextResetUtc();
        doc.Current.State = "Deleted";
        doc.HideShorts = false;
        doc.Current.PlayedVideos = null;
        doc.Current.LastStarts = null;
        doc.Current.PersonalOAuth = false; doc.Current.HistoryLink = Guid.Empty;
        doc.Current.CompletedImport = null;
        doc.Current.Progress = null;
        doc.Current.Channels = Array.Empty<string>();
        doc.Current.EncryptedApiKey = null;
        doc.Current.Usage = null;
        doc.Current.PendingApiKey = null;
        doc.Current.KeyRevision = checked(doc.Current.KeyRevision + 1);
        doc.Revision = checked(doc.Revision + 1);
    }
    internal Prepared Prepare(Guid owner)
    {
        using (_storage.Enter())
        {
            var doc = Load(owner) ?? throw new InvalidOperationException("Profile unavailable.");
            if (doc.Current.State != "Draft") throw new InvalidOperationException("Profile unavailable.");
            return new(owner, doc.Current.CollectionId, doc.Current.GenerationId, doc.Revision,
                doc.Current.KeyRevision, doc.Current.Channels.ToArray(), doc.Current.HistoryLink == Guid.Empty ? Decrypt(doc) : null)
                { HideShorts = doc.HideShorts, HistoryLink = doc.Current.HistoryLink, PersonalOAuth = doc.Current.PersonalOAuth };
        }
    }
    internal bool IsCurrent(Prepared request)
    {
        using (_storage.Enter())
        {
            return MatchesCurrent(request);
        }
    }
    private bool MatchesCurrent(Prepared request) => CurrentDocument(request) != null;
    private Document? CurrentDocument(Prepared request)
    {
        var doc = Load(request.OwnerUserId);
        return doc != null && doc.Current.State == "Draft" && doc.Revision == request.Revision
            && doc.Current.CollectionId == request.CollectionId && doc.Current.GenerationId == request.GenerationId
            && doc.Current.KeyRevision == request.KeyRevision && doc.Current.HistoryLink == request.HistoryLink
            && doc.Current.PersonalOAuth == request.PersonalOAuth && doc.HideShorts == request.HideShorts ? doc : null;
    }

    internal Dictionary<string, HashSet<string>>? ReadPlayed(Prepared request)
    {
        using var scope = _storage.Enter();
        return CurrentDocument(request)?.Current.PlayedVideos;
    }

    internal DateTimeOffset? LastStart(Prepared request, string channel, string video)
    {
        using var scope = _storage.Enter();
        return CurrentDocument(request)?.Current.LastStarts?.GetValueOrDefault(channel) is { } dates
            && dates.TryGetValue(video, out var date) ? date : null;
    }

    // Playback starts are independent of the user's manual played/unplayed marks.
    internal void RecordStart(Prepared request, string channel, string video, Func<bool> currentTree)
    {
        using var scope = _storage.Enter();
        var doc = CurrentDocument(request);
        if (doc == null || !currentTree() || !doc.Current.Channels.Contains(channel)) return;
        var history = doc.Current.LastStarts ??= new();
        if (!history.TryGetValue(channel, out var dates)) history[channel] = dates = new();
        var now = DateTimeOffset.UtcNow;
        if (dates.TryGetValue(video, out var last) && now - last < TimeSpan.FromSeconds(5)) return;
        dates[video] = now;
        if (dates.Count > 500) dates.Remove(dates.MinBy(pair => pair.Value).Key);
        Replace(ProfilePath(request.OwnerUserId), JsonSerializer.SerializeToUtf8Bytes(doc));
    }

    // Like quota usage, marks are private metadata, not a settings revision.
    // Serialize read/modify/write with refresh publication and profile removal.
    internal Dictionary<string, HashSet<string>>? SetPlayed(Prepared request, string channel, string[] videos, bool played,
        Func<bool> currentTree, CancellationToken token, Action<DateTimeOffset>? singleMark = null)
    {
        using var scope = _storage.Enter(token);
        var doc = CurrentDocument(request);
        if (doc == null || !currentTree() || !doc.Current.Channels.Contains(channel) || videos.Length == 0)
            return null;
        var sync = singleMark != null && videos.Length == 1 && request.HistoryLink != Guid.Empty;
        var existing = doc.Current.Progress?.GetValueOrDefault(videos[0]);
        if (sync && existing is { Manual: true } && (existing.Count > 0) == played)
            return doc.Current.PlayedVideos ?? new();
        bool changed = false;
        if (doc.Current.Progress is { } positions)
            foreach (var video in videos) changed |= positions.Remove(video);
        var channels = doc.Current.PlayedVideos ??= new();
        if (!channels.TryGetValue(channel, out var marks))
        {
            if (!played && !changed) return channels;
            channels[channel] = marks = new();
        }
        var before = marks.Count;
        if (played) marks.UnionWith(videos);
        else marks.ExceptWith(videos);
        if (marks.Count == before && !changed) return channels;
        if (marks.Count == 0) channels.Remove(channel);
        var stamp = DateTimeOffset.UtcNow;
        if (sync)
        {
            var progress = doc.Current.Progress ??= new();
            progress[videos[0]] = new(channel, 0, played ? 1 : 0, stamp, false, Manual: true);
            if (progress.Count > 2000) progress.Remove(progress.MinBy(p => p.Value.Updated).Key);
        }
        token.ThrowIfCancellationRequested();
        Replace(ProfilePath(request.OwnerUserId), JsonSerializer.SerializeToUtf8Bytes(doc));
        if (sync) singleMark!(stamp);
        return channels;
    }
    // A short, synchronous server-owned publication runs in the same critical
    // section as Save/Delete. Never perform network work, await, or queue later
    // publication here. This serializes profile changes against publication;
    // it does not make other stores/native mutations crash-atomic or authorize
    // native media. Those consumers still need their own durable bindings.
    internal bool PublishIfCurrent(Prepared request, Action publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        using (_storage.Enter())
        {
            if (!MatchesCurrent(request)) return false;
            publish();
            return true;
        }
    }
    private void Persist(Document doc)
    {
        if (doc.Current.State != "Deleted")
        {
            var key = Key(true);
            CryptographicOperations.ZeroMemory(key);
        }
        Replace(ProfilePath(doc.OwnerUserId), JsonSerializer.SerializeToUtf8Bytes(doc),
            () => PersonalYouTubeRecoveryHistory.For(_root)?.Record(PublicView(doc)));
        ShortsPreferences[(_storage, doc.OwnerUserId)] = doc.HideShorts;
        PruneListings(doc);
    }
    private static void Replace(string path, byte[] bytes, Action? beforeCommit = null)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = PersonalYouTubeStorage.Create(temporary))
            { file.Write(bytes); file.Flush(true); }
            // Advance the external authority before the profile becomes
            // visible. A crash between the two writes can only revoke.
            beforeCommit?.Invoke();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private byte[] Key(bool create)
    {
        var path = Path.Combine(_root, "encryption.key");
        var marker = path + ".id";
        PersonalYouTubeSyncLedger.NoLinks(path);
        PersonalYouTubeSyncLedger.NoLinks(marker);
        if (!File.Exists(path) && create)
        {
            if (File.Exists(marker) || Directory.EnumerateFiles(_root, "*.json").Any(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)))
                throw new InvalidDataException("Existing profile encryption key unavailable.");
            var bytes = RandomNumberGenerator.GetBytes(32);
            try
            {
                Replace(path, bytes);
                Replace(marker, SHA256.HashData(bytes));
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        if (!File.Exists(path)) throw new InvalidDataException("Profile encryption key unavailable.");
        var key = File.ReadAllBytes(path);
        try
        {
            if (key.Length != 32) throw new InvalidDataException("Invalid profile encryption key.");
            var digest = SHA256.HashData(key);
            if (!File.Exists(marker)) throw new InvalidDataException("Profile encryption key identity unavailable.");
            if (!File.ReadAllBytes(marker).SequenceEqual(digest))
            {
                var request = Path.Combine(_root, "rotate-encryption-key.request");
                if (!File.Exists(request) || !File.ReadAllBytes(request).SequenceEqual(digest))
                    throw new CryptographicException("Profile encryption key mismatch.");
            }
            return key;
        }
        catch { CryptographicOperations.ZeroMemory(key); throw; }
    }

    private IEnumerable<Document> Profiles()
    {
        foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var owner)) continue;
            yield return Load(owner) ?? throw new InvalidDataException("Missing profile.");
        }
    }

    // An operator places an empty request in the stopped server's private
    // directory. The key replacement is the only commit point. Until then
    // every profile still has its authenticated original ciphertext.
    internal void RotateIfRequested()
    {
        using var scope = _storage.Enter();
        var request = Path.Combine(_root, "rotate-encryption-key.request");
        if (!File.Exists(request)) return;
        var expected = File.ReadAllBytes(request);
        if (expected.Length is not (0 or 32)) throw new InvalidDataException("Invalid key rotation request.");
        var current = Key(false);
        try
        {
            var profiles = Profiles().ToArray();
            foreach (var doc in profiles.Where(doc => doc.Current.EncryptedApiKey != null)) Decrypt(doc, current);
            if (!expected.SequenceEqual(SHA256.HashData(current)))
            {
                var next = RandomNumberGenerator.GetBytes(32);
                try
                {
                    Replace(request, SHA256.HashData(next));
                    foreach (var doc in profiles.Where(doc => doc.Current.EncryptedApiKey != null))
                    {
                        var secret = Decrypt(doc, current);
                        doc.Current.PendingApiKey = Encrypt(doc, secret, next);
                        if (Decrypt(doc, next, doc.Current.PendingApiKey) != secret)
                            throw new CryptographicException("Key rotation verification failed.");
                        Replace(ProfilePath(doc.OwnerUserId), JsonSerializer.SerializeToUtf8Bytes(doc));
                    }
                    Replace(Path.Combine(_root, "encryption.key"), next);
                }
                finally { CryptographicOperations.ZeroMemory(next); }
            }
            var marker = Path.Combine(_root, "encryption.key.id");
            Replace(marker, File.ReadAllBytes(request));
            foreach (var doc in profiles.Where(doc => doc.Current.PendingApiKey != null))
            {
                doc.Current.EncryptedApiKey = doc.Current.PendingApiKey;
                doc.Current.PendingApiKey = null;
                Replace(ProfilePath(doc.OwnerUserId), JsonSerializer.SerializeToUtf8Bytes(doc));
            }
            File.Delete(request);
        }
        finally { CryptographicOperations.ZeroMemory(current); }
    }
    private static byte[] AssociatedData(Document doc) => Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"personal-youtube:v1:{doc.OwnerUserId:N}:{doc.Current.CollectionId:N}:{doc.Current.GenerationId:N}:{doc.Current.KeyRevision}") + (doc.Current.HistoryLink == Guid.Empty ? "" : ":oauth:" + doc.Current.HistoryLink.ToString("N"))
        + (doc.Current.PersonalOAuth ? ":personal" : ""));
    private string Encrypt(Document doc, string secret)
    {
        var key = Key(true);
        try { return Encrypt(doc, secret, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static string Encrypt(Document doc, string secret, byte[] key)
    {
        var plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12); var cipher = new byte[plain.Length]; var tag = new byte[16];
            using var aes = new AesGcm(key);
            aes.Encrypt(nonce, plain, cipher, tag, AssociatedData(doc));
            return Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    private string? Decrypt(Document doc)
    {
        if (doc.Current.EncryptedApiKey == null) return null;
        var key = Key(false);
        try { return Decrypt(doc, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static string Decrypt(Document doc, byte[] key)
    {
        try { return Decrypt(doc, key, doc.Current.EncryptedApiKey!); }
        catch (CryptographicException) when (doc.Current.PendingApiKey != null)
        {
            return Decrypt(doc, key, doc.Current.PendingApiKey);
        }
    }
    private static string Decrypt(Document doc, byte[] key, string encrypted)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encrypted); }
        catch (FormatException) { throw new InvalidDataException("Invalid encrypted profile key."); }
        if (bytes.Length < 29 || bytes.Length > (doc.Current.HistoryLink == Guid.Empty ? 284 : doc.Current.PersonalOAuth ? 8220 : 4124)) throw new InvalidDataException("Invalid encrypted profile key.");
        var plain = new byte[bytes.Length - 28];
        try
        {
            using var aes = new AesGcm(key);
            aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain, AssociatedData(doc));
            return Encoding.UTF8.GetString(plain);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
