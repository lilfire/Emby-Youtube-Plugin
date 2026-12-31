using System.Text.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Events;

namespace Emby.YouTubePlugin;

public sealed class PersonalYouTubeJobView
{
    public Guid OwnerUserId { get; set; }
    public Guid JobId { get; set; }
    public long ProfileRevision { get; set; }
    public string State { get; set; } = "Idle";
    public string? ErrorCode { get; set; }
    public int CompletedVideos { get; set; }
    public int TotalVideos { get; set; }
    public long? LibraryId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PersonalYouTubeQuotaView? Quota { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PersonalQuotaView? ServerQuota { get; set; }
}

// One job per owner. Status never contains keys, URLs, channel names, paths
// or raw provider exceptions. The service chooses the authenticated owner.
internal sealed class PersonalYouTubeJobs : IDisposable
{
    private sealed class Slot
    {
        internal readonly CancellationTokenSource Cancellation;
        internal readonly PersonalYouTubeJobView View;
        internal readonly Func<Slot, Task> Run;
        internal Task? Cancelling;
        internal Slot(CancellationTokenSource cancellation, PersonalYouTubeJobView view, Func<Slot, Task> run)
        { Cancellation = cancellation; View = view; Run = run; }
    }
    // One running job and at most the newest waiting one. Repeated saves
    // replace the waiting job, and the entry is removed when both are done.
    private sealed class Owner
    { internal Slot Current = null!; internal Slot? Waiting; internal Task Loop = Task.CompletedTask; }
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly PersonalYouTubeStore _profiles;
    private readonly Func<PersonalYouTubeStore.Prepared, Action<string, int, int>, CancellationToken, Task<PersonalYouTubeInitialRefresh.Result>> _execute;
    private readonly Func<Guid, CancellationToken, Task>? _cleanup;
    private readonly Func<Guid, PersonalYouTubeJobView, bool>? _readyValid;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<Guid, Owner> _owners = new();
    // Status that could not be written, for example on a full volume.
    private readonly Dictionary<Guid, PersonalYouTubeJobView> _unsaved = new();
    private bool _disposed;
    private IUserManager? _users;
    private bool _cleanupOnly;
    internal static PersonalYouTubeJobs? Current { get; set; }
    internal PersonalYouTubeRemote? Remote { get; init; }
    internal PersonalYouTubeCatalog? Catalog { get; init; }
    internal bool HasServerApiKey => Catalog?.HasServerApiKey == true;
    internal bool HasPersonalChannels(Guid owner) =>
        Remote != null && owner != Guid.Empty && _profiles.Read(owner).Channels.Length > 0;
    // Only names and key presence enter the admin view. A first search can
    // precede creation of the profile, so include today's callers as well.
    internal Dictionary<Guid, QuotaMember> QuotaMembers(ICollection<Guid> callers)
    {
        var members = new Dictionary<Guid, QuotaMember>();
        if (_users == null || Remote == null) return members;
        var ids = callers.ToHashSet();
        if (Directory.Exists(_directory))
            foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) ids.Add(id);
        foreach (var id in ids)
        {
            if (QuotaUser(id) is not { } name) continue;
            try
            {
                var profile = _profiles.Read(id);
                var source = PersonalYouTubeCatalog.GetQuotaSource(profile, Catalog);
                var own = source != QuotaSource.ServerApiKey;
                var deferred = !own && profile.ServerQuotaFrom > DateTimeOffset.UtcNow;
                if (deferred || own || profile.Channels.Length > 0 || callers.Contains(id))
                    members[id] = new(id, name, source, deferred);
            }
            catch (InvalidDataException) { /* Unavailable profiles cannot send requests. */ }
        }
        return members;
    }
    internal string? QuotaUser(Guid id) =>
        _users?.GetUserById(id.ToString("N")) is { Policy.IsDisabled: false } user ? user.Name : null;
    internal PersonalYouTubeJobs(string directory,
        Func<PersonalYouTubeStore.Prepared, Action<string, int, int>, CancellationToken, Task<PersonalYouTubeInitialRefresh.Result>> execute,
        Func<Guid, CancellationToken, Task>? cleanup = null, Func<Guid, PersonalYouTubeJobView, bool>? readyValid = null)
    { _directory = Path.GetFullPath(directory); _profiles = new(_directory); _execute = execute; _cleanup = cleanup; _readyValid = readyValid; }

    private string StatusPath(Guid owner) => Path.Combine(_directory, "jobs", owner.ToString("N") + ".json");
    private void Persist(PersonalYouTubeJobView view)
    {
        view.UpdatedAt = DateTimeOffset.UtcNow;
        try { Write(view); _unsaved.Remove(view.OwnerUserId); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) { _unsaved[view.OwnerUserId] = view; }
    }
    private void Write(PersonalYouTubeJobView view)
    {
        var path = StatusPath(view.OwnerUserId);
        PersonalYouTubeStorage.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using(var file = PersonalYouTubeStorage.Create(temporary))
            { file.Write(JsonSerializer.SerializeToUtf8Bytes(view)); file.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if(File.Exists(temporary)) File.Delete(temporary); }
    }
    internal PersonalYouTubeJobView Read(Guid owner)
    {
        if(owner == Guid.Empty) throw new ArgumentException("Owner required.");
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            if(_unsaved.TryGetValue(owner, out var unsaved))
                return JsonSerializer.Deserialize<PersonalYouTubeJobView>(JsonSerializer.SerializeToUtf8Bytes(unsaved))!;
            var path = StatusPath(owner);
            PersonalYouTubeJobView? view;
            // Parser messages include paths and offsets; report a fixed error.
            try { view = File.Exists(path) ? JsonSerializer.Deserialize<PersonalYouTubeJobView>(File.ReadAllText(path)) : null; }
            catch(JsonException) { throw new InvalidDataException("Invalid personal job status."); }
            if(view != null && (view.OwnerUserId != owner || view.JobId == Guid.Empty || view.ProfileRevision <= 0))
                throw new InvalidDataException("Invalid personal job status.");
            return view ?? new() { OwnerUserId = owner };
        }
    }
    // A media or HTTP cancellation callback may perform synchronous I/O. Run
    // it off the profile request and the shared status monitor. Called with
    // the monitor held; the owner's loop waits for it before the next job.
    private static void Retire(Slot running) => running.Cancelling ??= Task.Run(() => {
        try { running.Cancellation.Cancel(); }
        catch (AggregateException) { PluginLog.Write("[YT] Refresh cancellation callback failed."); }
    });
    internal void StartHistory()
    {
        if (Remote != null && _users != null && !_disposed) Catalog?.History?.StartSync(Remote, _users, _directory);
    }
    internal void Notify(Guid owner) => Enqueue(owner, null);
    internal void NotifySaved(Guid owner, long revision, bool forceRefresh = false)
        => Enqueue(owner, null, revision, forceRefresh);

    internal void NotifyUpload(PersonalYouTubeRemote.Tree tree, HashSet<string> channels)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            var owner = tree.Identity.OwnerUserId;
            if (_disposed || Remote?.For(owner) is not { } current || current.Identity.Revision != tree.Identity.Revision
                || !_profiles.IsCurrent(tree.Identity) || _owners.ContainsKey(owner)) return;
            Enqueue(owner, channels);
        }
    }

    private void Enqueue(Guid owner, HashSet<string>? onlyChannels, long? savedRevision = null, bool forceRefresh = false, bool recover = false)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            if(_disposed) return;
            var profile = _profiles.Read(owner);
            if(profile.Revision == 0 || savedRevision.HasValue && savedRevision != profile.Revision) return;
            if (profile.State == "Deleted") Catalog?.History?.Removed(owner);
            var needsSettings = profile.Channels.Length == 0 || (!profile.HasApiKey && profile.HistoryLink == Guid.Empty && !HasServerApiKey);
            var terminal = profile.State == "Deleted" ? "Deleted" : needsSettings ? "WaitingForSettings" : null;
            var snapshot = terminal == null ? _profiles.Prepare(owner) : null;
            if (snapshot != null && snapshot.Revision != profile.Revision) return;
            if (savedRevision.HasValue && snapshot != null && !forceRefresh)
            {
                onlyChannels = Remote?.ReuseSaved(snapshot);
                // A save can supersede recovery before it has published a tree.
                recover = onlyChannels == null;
            }
            _owners.TryGetValue(owner, out var state);
            // A waiting job has not run, so nothing observes its token yet.
            if(state != null) { Retire(state.Current); state.Waiting?.Cancellation.Cancel(); }
            Remote?.Invalidate(owner, profile.Revision);
            var view = new PersonalYouTubeJobView {
                OwnerUserId = owner, JobId = Guid.NewGuid(), ProfileRevision = profile.Revision,
                State = terminal == null ? "Queued" : _cleanup == null ? terminal : "Cleaning"
            };
            Func<Slot, Task> run;
            if(terminal != null) run = _cleanup == null ? _ => Task.CompletedTask : slot => CleanAsync(owner, slot, terminal);
            else run = slot => ExecuteAsync(owner, slot, snapshot!, onlyChannels, recover);
            var next = new Slot(CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token), view, run);
            Persist(view);
            if(state != null) { state.Waiting?.Cancellation.Dispose(); state.Waiting = next; return; }
            state = new() { Current = next };
            _owners[owner] = state;
            state.Loop = Task.Run(() => LoopAsync(owner, state));
        }
    }
    internal void ObserveAccounts(IUserManager users, bool cleanupOnly = false)
    {
        _users = users;
        _cleanupOnly = cleanupOnly;
        users.UserDeleted += AccountDeleted;
        if (!cleanupOnly) users.UserPolicyUpdated += PolicyChanged;
    }
    private void AccountDeleted(object? sender, GenericEventArgs<User> args)
    {
        QuotaTracker.RefreshMembers();
        if (_cleanupOnly && Current != null) return;
        var owner = args.Argument.Id;
        try
        {
            if (_profiles.RevokeAccount(owner)) Notify(owner);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            PluginLog.Write("[YT] Account cleanup pending recovery.");
        }
    }
    private void PolicyChanged(object? sender, GenericEventArgs<User> args)
    {
        QuotaTracker.RefreshMembers();
        if (!args.Argument.Policy.IsDisabled) return;
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            if (!_owners.TryGetValue(args.Argument.Id, out var state) ||
                (state.Waiting ?? state.Current).View.State == "Cleaning") return;
            Retire(state.Current);
            state.Waiting?.Cancellation.Cancel();
        }
    }
    private async Task LoopAsync(Guid owner, Owner state)
    {
        while(true)
        {
            var slot = state.Current;
            // Reporting can fail when the status monitor stays busy. That must
            // not end the loop, or this owner's later saves would never run.
            try { await slot.Run(slot).ConfigureAwait(false); }
            catch(Exception error) { PluginLog.Write("[YT] Refresh status was not recorded (" + error.GetType().Name + ")."); }
            while(true)
            {
                Task? cancelling;
                lock(_gate)
                {
                    cancelling = slot.Cancelling;
                    if(cancelling == null || cancelling.IsCompleted)
                    {
                        slot.Cancellation.Dispose();
                        if(state.Waiting == null) { _owners.Remove(owner); return; }
                        state.Current = state.Waiting; state.Waiting = null;
                        break;
                    }
                }
                await cancelling.ConfigureAwait(false);
            }
        }
    }
    private async Task CleanAsync(Guid owner, Slot slot, string terminal)
    {
        try { await _cleanup!(owner, slot.Cancellation.Token).ConfigureAwait(false); Update(owner, slot, terminal, 0, 0); }
        catch(OperationCanceledException) { Update(owner, slot, "Cancelled", 0, 0); }
        catch(Exception) { Update(owner, slot, "Failed", 0, 0, error: "CleanupFailed"); }
    }
    private async Task ExecuteAsync(Guid owner, Slot slot, PersonalYouTubeStore.Prepared snapshot, HashSet<string>? onlyChannels, bool recover)
    {
        try
        {
            slot.Cancellation.Token.ThrowIfCancellationRequested();
            if(!_profiles.IsCurrent(snapshot)) throw new OperationCanceledException();
            if (Remote != null)
            {
                if (_cleanup != null && onlyChannels == null) await _cleanup(owner, slot.Cancellation.Token).ConfigureAwait(false);
                if (recover) onlyChannels = Remote.Restore(snapshot, slot.Cancellation.Token);
                var count = await Remote.RefreshAsync(snapshot, (done, total) => Update(owner, slot, "Fetching", done, total),
                    slot.Cancellation.Token, onlyChannels).ConfigureAwait(false);
                if (!_profiles.IsCurrent(snapshot)) throw new OperationCanceledException();
                Update(owner, slot, "Ready", count, count);
                Remote.History?.TreeReady(snapshot);
                return;
            }
            var result = await _execute(snapshot, (state, done, total) => Update(owner, slot, state, done, total), slot.Cancellation.Token).ConfigureAwait(false);
            if(!_profiles.IsCurrent(snapshot)) throw new OperationCanceledException();
            Update(owner, slot, "Ready", result.Videos.Length, result.Videos.Length, result.Root.InternalId);
        }
        catch(OperationCanceledException) { Update(owner, slot, "Cancelled", 0, 0); }
        catch(Exception error)
        {
            var frames = new System.Diagnostics.StackTrace(error).GetFrames()?.Take(4)
                .Select(frame => frame.GetMethod()?.DeclaringType?.Name + "." + frame.GetMethod()?.Name) ?? Array.Empty<string>();
            PluginLog.Write("[YT] Personal refresh failed at " + slot.View.State + " (" + error.GetType().Name + "): " + string.Join(" <- ", frames));
            Update(owner, slot, "Failed", 0, 0, error: PersonalYouTubeJobFailure.StorageCode(error) ?? "RefreshFailed");
        }
    }
    private void Update(Guid owner, Slot slot, string state, int done, int total, long? library = null, string? error = null)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
        {
            // Only the newest job for an owner may report.
            if(_disposed || !_owners.TryGetValue(owner, out var current) || current.Current != slot || current.Waiting != null) return;
            slot.View.State = state; slot.View.CompletedVideos = done; slot.View.TotalVideos = total;
            slot.View.LibraryId = library; slot.View.ErrorCode = error;
            Persist(slot.View);
        }
    }
    // Emby can request the public root repeatedly during one channel scan.
    // Never wait for personal metadata on the calling request.
    private long _nextScan;
    internal void OnChannelScan()
    {
        if (Remote == null || _disposed) return;
        var now = DateTime.UtcNow.Ticks;
        var next = Interlocked.Read(ref _nextScan);
        if (now < next || Interlocked.CompareExchange(ref _nextScan, now + TimeSpan.FromMinutes(30).Ticks, next) != next) return;
        _ = Task.Run(() => {
            try
            {
                foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var owner)) continue;
                    try
                    {
                        var user = _users?.GetUserById(owner.ToString("N"));
                        if (user == null || user.Policy.IsDisabled) continue;
                        using (PersonalYouTubeTransferLease.EnterMonitor(_gate))
                        {
                            if (_disposed || _owners.ContainsKey(owner)) continue;
                            var profile = _profiles.Read(owner);
                            if (profile.State == "Draft" && profile.Channels.Length > 0
                                && (HasServerApiKey || Catalog?.UsesOwnQuota(profile) == true)) Notify(owner);
                        }
                    }
                    catch (Exception) { PluginLog.Write("[YT] Personal metadata scan skipped an unavailable profile."); }
                }
            }
            catch (Exception) { PluginLog.Write("[YT] Personal metadata scan unavailable."); }
        });
    }
    internal void Recover()
    {
        Interlocked.Exchange(ref _nextScan, DateTime.UtcNow.AddMinutes(30).Ticks);
        if(!Directory.Exists(_directory)) return;
        foreach(var path in Directory.EnumerateFiles(_directory, "*.json"))
        {
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var owner)) continue;
            PersonalYouTubeStore.View profile;
            try
            {
                var user = _users?.GetUserById(owner.ToString("N"));
                if (_users != null && user == null) _profiles.RevokeAccount(owner);
                profile = _profiles.Recover(owner);
                if (_cleanupOnly && profile.State != "Deleted") continue;
                if (user?.Policy.IsDisabled == true && profile.State != "Deleted") continue;
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                PluginLog.Write("[YT] Personal job recovery skipped an unreadable profile.");
                continue;
            }
            try
            {
                // A Ready status alone cannot serve a new process. Rebuild the
                // private tree from disk before requesting any missing channels.
                if (Remote != null) { Enqueue(owner, null, recover: true); continue; }
                // A fresh job overwrites an unreadable status file. Preparing
                // that job still needs the same per-owner failure boundary.
                PersonalYouTubeJobView status;
                try { status = Read(owner); }
                catch (InvalidDataException) { Notify(owner); continue; }
                if(profile.State == "Draft" && status.State == "Ready" && status.ProfileRevision == profile.Revision && (_readyValid == null || _readyValid(owner, status))) continue;
                Notify(owner);
            }
            catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or InvalidDataException)
            {
                PluginLog.Write("[YT] Personal job recovery skipped an unreadable owner state.");
            }
        }
    }
    internal Task DrainAsync()
    { using (PersonalYouTubeTransferLease.EnterMonitor(_gate)) return Task.WhenAll(_owners.Values.Select(state => state.Loop)); }
    public void Dispose()
    {
        lock(_gate)
        {
            if(_disposed) return;
            _disposed = true;
            if (_users != null)
            {
                _users.UserDeleted -= AccountDeleted;
                if (!_cleanupOnly) _users.UserPolicyUpdated -= PolicyChanged;
            }
            if(ReferenceEquals(Current, this)) Current = null;
        }
        _lifetime.Cancel();
        Catalog?.History?.Dispose();
        Remote?.Tv?.Dispose();
    }
}
