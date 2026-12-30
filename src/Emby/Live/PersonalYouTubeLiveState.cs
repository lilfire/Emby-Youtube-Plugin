using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Consumer authority and resource ownership for file-backed native live
// providers. Installed with the other private-reference boundaries; every
// grant still requires current native contracts and consumer authority.
internal static partial class PersonalYouTubeLiveGate
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const string Owner = "emby.youtubeplugin.personal-live";
    private const string OpenPrefix = "pyt-open-v1-", LivePrefix = "pyt-live-v1-";
    private static readonly AsyncLocal<Frame?> Current = new();
    private static readonly AsyncLocal<int> Internal = new();
    private static readonly ConcurrentDictionary<string, Offer> Offers = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, LiveLease> Leases = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, LiveLease> RawLeases = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, LiveLease> Consumers = new(StringComparer.Ordinal);
    private static readonly List<(MethodInfo Method, MethodInfo Callback, string Kind)> Hooks = new();
    private static ILibraryManager? _library;
    private static IUserManager? _users;
    private static ISessionManager? _sessions;
    private static ISessionContext? _sessionContext;
    private static IAuthorizationContext? _authorization;
    private static IJsonSerializer? _json;
    private static IHttpResultFactory? _results;
    private static IMediaSourceManager? _manager;
    private static PersonalYouTubeNativeAccess? _access;
    private static PersonalYouTubeNativeBindings? _bindings;
    private static PersonalYouTubeSourceAttestations? _originals;
    private static PersonalYouTubePublicationJournal? _journal;
    private static PersonalYouTubeLiveHistory? _history;
    private static PersonalYouTubeSyncLedger? _ledger;
    private static string? _directory;
    private static Type? _harmony;
    private static bool _installed;
    private static string _error = "NotInitialized", _lastFailure = "";
    private static long _sequence, _discovered, _opened, _closed, _denied, _reads, _recovered;
    private static Timer? _timer;
    private static int _sweeping;
    internal sealed record State(bool Installed, string Error, long Discovered, long Opened, long Closed, long Denied,
        long Reads, int ActiveConsumers, long Recovered, string LastFailure);
    internal static State Snapshot()
    {
        try
        {
            var installed = _installed && Hooks.Count > 0 && Hooks.All(hook => {
                var info = _harmony!.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new object[] { hook.Method });
                return info?.GetType().GetField(hook.Kind)!.GetValue(info) is System.Collections.IEnumerable entries
                    && entries.Cast<object>().Any(p => (string?)p.GetType().GetField("owner")!.GetValue(p) == Owner
                        && (MethodInfo?)p.GetType().GetProperty("PatchMethod")!.GetValue(p) == hook.Callback);
            });
            return new(installed, installed ? "" : _error, _discovered, _opened, _closed, _denied, _reads, Leases.Count, _recovered, Volatile.Read(ref _lastFailure));
        }
        catch { return new(false, "PatchVerificationFailed", _discovered, _opened, _closed, _denied, _reads, Leases.Count, _recovered, Volatile.Read(ref _lastFailure)); }
    }
    private static ResourceNotFoundException Missing() => new("Media source not found.");
    private static object? Get(object? value, string name) => value?.GetType().GetProperty(name, All)?.GetValue(value);
    private static void Set(object value, string name, object? data) => value.GetType().GetProperty(name, All)!.SetValue(value, data);
    private static long Number(object? value) => Convert.ToInt64(value ?? 0, CultureInfo.InvariantCulture);
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string Opaque(string prefix) => prefix + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    private static MediaSourceInfo Copy(MediaSourceInfo source) => _json!.DeserializeFromString<MediaSourceInfo>(_json.SerializeToString(source));
    private static bool PrivateItem(long id) => id > 0 && _access!.DecideReference(id.ToString(CultureInfo.InvariantCulture), null) != Access.Unknown;
    private static bool PrivatePath(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && (_journal!.IsPrivatePath(path) || _journal.IsInternalCachePath(path)
            || Leases.Values.Any(lease => lease.Input != null && SamePath(path, lease.Input.NativePath)
                || lease.Conversions.Values.Any(converted => converted.Input != null && SamePath(path, converted.Input.NativePath))));
    private static T Bypass<T>(Func<T> action) { Internal.Value++; try { return action(); } finally { Internal.Value--; } }
    private static async Task BypassAsync(Func<Task> action) { Internal.Value++; try { await action().ConfigureAwait(false); } finally { Internal.Value--; } }

    internal sealed class Credential
    {
        internal readonly Guid UserId;
        internal readonly long UserNumber, DeviceNumber;
        internal readonly string Token, DeviceId;
        internal readonly SessionInfo Session;
        internal Credential(User user, string token, SessionInfo session)
        { UserId = user.Id; UserNumber = user.InternalId; Token = token; Session = session; DeviceNumber = session.InternalDeviceId; DeviceId = session.DeviceId; }
        internal User? User()
        {
            var user = _users!.GetUserById(UserNumber);
            return user?.Id == UserId && !user.Policy.IsDisabled && user.Policy.EnableMediaPlayback ? user : null;
        }
        internal bool Current() => User() != null && PersonalYouTubeItemListGate.UserDeviceTokenActive(Token, UserNumber, DeviceNumber, DeviceId)
            && _sessions!.Sessions.Any(session => ReferenceEquals(session, Session)) && Session.UserInternalId == UserNumber
            && Session.DeviceId == DeviceId && Session.InternalDeviceId == DeviceNumber;
        internal bool Same(Credential other) => UserId == other.UserId && UserNumber == other.UserNumber
            && DeviceNumber == other.DeviceNumber && DeviceId == other.DeviceId && Token == other.Token;
    }
    private static bool SourceCurrent(PersonalYouTubeSourceAttestations.Entry proof, Credential credential)
    {
        try
        {
            if (!credential.Current() || credential.Session.AdditionalUsers?.Length is > 0
                || credential.UserId != proof.Owner || _originals!.Find(proof.SourceId) != proof) return false;
            var binding = _bindings!.Find(proof.SourceId.ToString(CultureInfo.InvariantCulture));
            var item = _library!.GetItemById(proof.SourceId);
            return binding != null && binding.OwnerUserId == proof.Owner && binding.CollectionId == proof.Collection
                && binding.GenerationId == proof.Generation && binding.ItemId == proof.SourceGuid && item is Video
                && item.Id == proof.SourceGuid && SamePath(item.Path, proof.Path) && File.Exists(proof.Path)
                && _access!.DecideReference(proof.SourceId.ToString(CultureInfo.InvariantCulture), credential.User()) == Access.Allowed;
        }
        catch { return false; }
    }
    internal sealed record Offer(string Token, Credential Credential, PersonalYouTubeSourceAttestations.Entry Source,
        string Consumer, object Provider, string NativeToken, string ProviderToken, string SourceId, DateTimeOffset Expires);
    internal sealed class Frame
    {
        internal readonly IRequest Request;
        internal readonly object Dto;
        internal readonly Credential Credential;
        internal readonly string Mode;
        internal readonly Frame? Previous;
        internal readonly long ItemId;
        internal string Consumer;
        internal PersonalYouTubeSourceAttestations.Entry? Source;
        internal Offer? Offered;
        internal LiveLease? Lease;
        internal Conversion? Converted;
        internal bool OwnsConversion;
        internal PersonalYouTubeStaticSourceGate.Scope? FileScope;
        internal long? OutputEpoch;
        internal string? OutputAuthority;
        internal string Boundary = "";
        internal string? NativeOutput;
        internal HlsSession? HlsSession;
        internal Func<string>? NativeHlsPlaylist;
        internal string? PlaylistEncoding;
        internal FragmentGroup? Fragments;
        internal string? FragmentName;
        internal bool FragmentLeader, FragmentOutput;
        internal int? CaptionIndex;
        internal Stream? HlsBodyReader;
        internal volatile bool NativeActive = true;
        internal volatile bool Abandoned;
        internal Frame(IRequest request, object dto, Credential credential, string mode, long itemId, string consumer)
        { Request = request; Dto = dto; Credential = credential; Mode = mode; ItemId = itemId; Consumer = consumer; Previous = Current.Value; }
        private bool CurrentSource(bool reading)
        {
            if (Abandoned) return false;
            if (Lease == null || Mode == "Close")
                return Snapshot().Installed && PersonalYouTubeServiceReferenceGate.Snapshot().Installed
                    && (Source == null ? Credential.Current() : SourceCurrent(Source, Credential))
                    && (Lease == null || Lease.Credential.Same(Credential));
            // A single validation of this exact lease already checks both
            // installed gates, session, token, active publication, binding,
            // native item and original attestation. Never cache it across
            // calls. If Emby supplies another session, validate that too.
            if (Source == null || Lease.Source != Source || !Lease.Credential.Same(Credential)
                || !ReferenceEquals(Credential.Session, Lease.Credential.Session) && !SourceCurrent(Source, Credential))
                return false;
            return Lease.Current(Mode != "Open", reading);
        }
        internal bool Allowed() => AllowedForIO(false);
        internal bool AllowedForIO(bool reading)
        {
            if (OutputEpoch == null) return CurrentSource(reading);
            // A native version covers every library, including unrelated
            // background updates. Revalidate this exact source/owner/lease
            // against a stable new version instead of expiring a healthy body.
            // Never adopt a version merely because the old one changed.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                var version = PersonalYouTubeNativeSourceBarrier.Snapshot();
                if (!version.Installed) return false;
                if (version.Writers == 0)
                {
                    var authority = PersonalYouTubeSourceAuthorityStamp.Read(_directory!, Credential.UserId);
                    if (!CurrentSource(reading)) return false;
                    if (PersonalYouTubeNativeSourceBarrier.IsCurrent(version.Version)
                        && authority == PersonalYouTubeSourceAuthorityStamp.Read(_directory!, Credential.UserId))
                    {
                        OutputEpoch = version.Version; OutputAuthority = authority;
                        return true;
                    }
                }
                Thread.Sleep(5);
            } while (elapsed.Elapsed < TimeSpan.FromMilliseconds(250));
            return false;
        }
    }
    internal sealed class LiveLease
    {
        internal readonly Credential Credential;
        internal readonly PersonalYouTubeSourceAttestations.Entry Source;
        internal readonly PersonalYouTubeSyncLedger.Identity Identity;
        internal readonly string Consumer, OpaqueId, ConsumerKey;
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly object Gate = new();
        internal readonly ConcurrentDictionary<long, Conversion> Conversions = new();
        internal PersonalYouTubeSyncInput? Input;
        internal ILiveStream? ProviderStream, NativeStream;
        internal MediaSourceInfo? Media;
        internal string RawId = "";
        internal volatile bool Ready, Closed;
        internal readonly bool FileTransport;
        internal int ProviderClosed, NativeCloseStarted;
        internal Task? CloseTask;
        internal readonly TaskCompletionSource<bool> NativeEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long LastUsed = DateTimeOffset.UtcNow.UtcTicks;
        internal LiveLease(Offer offer, PersonalYouTubeSyncLedger.Identity identity)
        {
            Credential = offer.Credential; Source = offer.Source; Consumer = offer.Consumer; Identity = identity;
            OpaqueId = Opaque(LivePrefix); ConsumerKey = Credential.UserId.ToString("N") + ":" + Credential.DeviceNumber + ":" + Consumer;
        }
        internal LiveLease(PersonalYouTubeSourceAttestations.Entry source, Credential credential, string consumer, PersonalYouTubeSyncLedger.Identity identity)
        {
            Source = source; Credential = credential; Consumer = consumer; Identity = identity; FileTransport = true;
            OpaqueId = Opaque(LivePrefix); ConsumerKey = credential.UserId.ToString("N") + ":" + credential.DeviceNumber + ":" + consumer;
        }
        internal bool Current(bool ready = true, bool touch = false)
        {
            try
            {
                if (Closed || ready && !Ready || !Snapshot().Installed || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed || !SourceCurrent(Source, Credential)) return false;
                var entry = _ledger!.Find(Identity.JobItemId);
                if (entry?.Identity != Identity || entry.State != (Ready ? "Ready" : "Preparing")) return false;
                if (Ready && !FileTransport && !NativeRegistrationCurrent(this)) return false;
                if (touch) Interlocked.Exchange(ref LastUsed, DateTimeOffset.UtcNow.UtcTicks);
                return true;
            }
            catch { return false; }
        }
    }
    private static bool NativeRegistrationCurrent(LiveLease lease)
    {
        var streams = (IDictionary<string, ILiveStream>)_manager!.GetType().GetField("_openStreams", All)!.GetValue(_manager)!;
        return lease.Input != null && !string.IsNullOrEmpty(lease.RawId) && streams.TryGetValue(lease.RawId, out var stream)
            && ReferenceEquals(stream, lease.NativeStream) && SamePath(stream.MediaSource.Path, lease.Input.NativePath);
    }
    private static LiveLease CreateLease(Offer offer, CancellationToken cancel)
    {
        if (!SourceCurrent(offer.Source, offer.Credential) || !Guid.TryParse(offer.Consumer, out var consumer) || consumer == Guid.Empty) throw Missing();
        var id = Interlocked.Increment(ref _sequence); if (id <= 0) throw Missing();
        var proof = offer.Source;
        var identity = new PersonalYouTubeSyncLedger.Identity(proof.Owner, proof.Collection, proof.Generation, proof.SourceId,
            proof.SourceGuid, id, id, offer.Credential.DeviceId, "NativeLiveFile|" + offer.SourceId + "|" + offer.Consumer,
            proof.Path, proof.Length, proof.Sha256);
        var lease = new LiveLease(offer, identity);
        if (!Consumers.TryAdd(lease.ConsumerKey, lease)) throw Missing();
        try
        {
            var entry = _ledger!.Begin(identity, cancel);
            lease.Input = PersonalYouTubeSyncInput.Create(proof.Path, proof.Length, proof.Sha256,
                Path.Combine(entry.Directory, ".private-inputs"), () => lease.Current(false), cancel);
            if (!Leases.TryAdd(lease.OpaqueId, lease)) throw Missing();
            return lease;
        }
        catch { lease.Closed = true; lease.Input?.Dispose(); Consumers.TryRemove(lease.ConsumerKey, out _); _ledger!.Revoke(value => value == identity); _ledger.Purge(id); throw; }
    }
    private static Task CloseLease(LiveLease lease)
        => BeginCloseLease(lease).WaitAsync(PersonalYouTubeTransferLease.MaximumWait);

    // Closing immediately removes authority. The gate only elects one cleanup
    // owner. A caller can stop waiting without releasing a pathname while a
    // native provider or FFmpeg can still open it.
    private static Task BeginCloseLease(LiveLease lease)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(lease.Gate))
        {
            // The sweep may retry failed native stop or journal operations.
            // A closed lease never regains authority during a retry.
            if (lease.CloseTask is { IsCompleted: false } or { IsCompletedSuccessfully: true }) return lease.CloseTask;
            lease.Closed = true;
            lease.CloseTask = Task.Run(() => CloseLeaseCore(lease));
            _ = lease.CloseTask.ContinueWith(task => Volatile.Write(ref _lastFailure,
                "Close:" + task.Exception!.GetBaseException().GetType().Name),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return lease.CloseTask;
        }
    }
    private static async Task CloseLeaseCore(LiveLease lease)
    {
        try { lease.Cancellation.Cancel(); }
        catch (AggregateException) { Volatile.Write(ref _lastFailure, "Close:CancellationCallback"); }
        var jobs = lease.Conversions.Values.Select(c => c.Identity).Append(lease.Identity).ToHashSet();
        bool revoked = false;
        try { _ledger!.Revoke(jobs.Contains); revoked = true; }
        catch (Exception error) { Volatile.Write(ref _lastFailure, "Revoke:" + error.GetType().Name); }
        await lease.NativeEnded.Task.ConfigureAwait(false);
        if (Interlocked.Exchange(ref lease.NativeCloseStarted, 1) == 0)
        {
            try
            {
                if (!string.IsNullOrEmpty(lease.RawId)) await BypassAsync(() => (Task)NativeClose!.Invoke(_manager, new object[] { lease.RawId, lease.Consumer })!).ConfigureAwait(false);
                else await CloseProvider(lease).ConfigureAwait(false);
            }
            catch
            {
                // Some native close paths fail before reaching the provider.
                // ProviderClosed protects a provider already reached.
                await CloseProvider(lease).ConfigureAwait(false);
                throw;
            }
        }
        // Native construction can publish a job after the first stop check.
        // Join its producer and check again before releasing any descriptors.
        // If stopping fails the sweep retries with the handles still owned.
        foreach (var conversion in lease.Conversions.Values)
        {
            await StopConversion(conversion).ConfigureAwait(false);
            await conversion.Produced.Task.ConfigureAwait(false);
            await StopConversion(conversion).ConfigureAwait(false);
        }
        if (!revoked) _ledger!.Revoke(jobs.Contains);
        foreach (var conversion in lease.Conversions.Values)
        {
            conversion.Input?.Dispose();
            conversion.EndRequestOwnership();
            conversion.Cancellation.Dispose();
        }
        lease.Input?.Dispose();
        if (!string.IsNullOrEmpty(lease.RawId)) RawLeases.TryRemove(lease.RawId, out _);
        Consumers.TryRemove(lease.ConsumerKey, out _);
        Leases.TryRemove(lease.OpaqueId, out _);
        Interlocked.Increment(ref _closed);
        lease.Cancellation.Dispose();
        foreach (var identity in jobs)
            try { _ledger!.Purge(identity.JobItemId); } catch (IOException) { /* Sweep retries revoked entries. */ }
    }
    private static async Task CloseProvider(LiveLease lease)
    {
        if (lease.ProviderStream != null && Interlocked.Exchange(ref lease.ProviderClosed, 1) == 0)
            await lease.ProviderStream.Close().ConfigureAwait(false);
    }
    private static void Sweep(object? state)
    {
        if (Interlocked.Exchange(ref _sweeping, 1) != 0) return;
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var group in HlsReferences.ToArray().GroupBy(entry => entry.Value.Session))
                if (!group.Key.Current())
                {
                    foreach (var entry in group) HlsReferences.TryRemove(entry.Key, out _);
                    if (group.Key.Lease != null) _ = BeginCloseLease(group.Key.Lease);
                }
            foreach (var offer in Offers.Values.Where(offer => offer.Expires <= now || !SourceCurrent(offer.Source, offer.Credential))) Offers.TryRemove(offer.Token, out _);
            foreach (var lease in Leases.Values)
                if (!lease.Current(lease.Ready) || now.UtcTicks - Interlocked.Read(ref lease.LastUsed) > TimeSpan.FromMinutes(2).Ticks)
                    _ = BeginCloseLease(lease);
            foreach (var entry in _ledger!.Read().Where(entry => entry.State is "Revoked" or "Purging"))
            {
                var job = entry.Identity.JobItemId;
                if (Leases.Values.Any(lease => lease.Identity.JobItemId == job || lease.Conversions.ContainsKey(job))) continue;
                try { _ledger.Purge(job); } catch (IOException) { }
            }
        }
        catch (Exception error) { Volatile.Write(ref _lastFailure, "Sweep:" + error.GetBaseException().GetType().Name); }
        finally { Volatile.Write(ref _sweeping, 0); }
    }
}
