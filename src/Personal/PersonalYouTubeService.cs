using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Security;
using MediaBrowser.Model.Services;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Emby.YouTubePlugin;

[Route("/YouTubePlugin/AndroidTv/{Playback}/{Part}", "GET")]
[Authenticated]
public sealed class GetPersonalYouTubeTv
{
    public string Playback { get; set; } = "";
    public string Part { get; set; } = "";
}

[Route("/YouTubePlugin/MyProfile", "GET")]
[Authenticated]
public sealed class GetPersonalYouTubeProfile : IReturn<PersonalYouTubeProfileView> { }

[Route("/YouTubePlugin/MyJob", "GET")]
[Authenticated]
public sealed class GetPersonalYouTubeJob : IReturn<PersonalYouTubeJobView> { }

[Route("/YouTubePlugin/PersonalServerStatus", "GET")]
[Authenticated]
public sealed class GetPersonalYouTubeServerStatus { }

[Route("/YouTubePlugin/MyProfile", "POST")]
[Authenticated]
public sealed class SavePersonalYouTubeProfile : IRequiresRequestStream, IReturn<PersonalYouTubeProfileView>
{
    public Stream RequestStream { get; set; } = null!;
}

[Route("/YouTubePlugin/MyProfile/Delete", "POST")]
[Authenticated]
public sealed class DeletePersonalYouTubeProfile : IRequiresRequestStream, IReturn<PersonalYouTubeProfileView>
{
    public Stream RequestStream { get; set; } = null!;
}

[Route("/YouTubePlugin/MyProfile/History", "POST")]
[Authenticated]
public sealed class ManageYouTubeHistory : IRequiresRequestStream
{
    public Stream RequestStream { get; set; } = null!;
}

public sealed class PersonalYouTubeProfileView
{
    public Guid OwnerUserId { get; set; }
    public Guid CollectionId { get; set; }
    public Guid GenerationId { get; set; }
    public long Revision { get; set; }
    public long KeyRevision { get; set; }
    public string State { get; set; } = "Absent";
    public string[] Channels { get; set; } = Array.Empty<string>();
    public bool HasApiKey { get; set; }
    public bool HistoryAvailable { get; set; }
    public bool HistoryLinked { get; set; }
    public bool SharedOAuthAvailable { get; set; }
    public bool PersonalOAuthAvailable { get; set; }
    public bool PersonalOAuth { get; set; }
    public bool PersonalPair { get; set; }
    public bool HistoryTracking { get; set; }
    public string? HistoryStatus { get; set; }
    public HistorySyncView? HistorySync { get; set; }
    public Guid? HistoryRequestId { get; set; }
    public string? HistoryUserCode { get; set; }
    public string? HistoryVerificationUrl { get; set; }
    public bool HasServerApiKey { get; set; }
    public bool ServerKeyFallback { get; set; }
    public bool HideShorts { get; set; }
    public PersonalYouTubeLimitsView? Limits { get; set; }
    public PersonalYouTubeQuotaView? Quota { get; set; }
}

public sealed record PersonalYouTubeQuotaView(DateTime Day, long SearchCallsToday, long SearchDailyLimit,
    long OtherUnitsToday, long OtherDailyLimit)
{
    internal static PersonalYouTubeQuotaView? From(PersonalYouTubeStore.View profile, PersonalYouTubeCatalog? catalog = null)
    {
        if (!profile.HasApiKey && (profile.HistoryLink == Guid.Empty || catalog?.UsesOwnQuota(profile) == false)) return null;
        var today = QuotaTracker.CurrentQuotaDay();
        var usage = profile.Usage?.Day == today ? profile.Usage : null;
        return new(today, usage?.SearchCalls ?? 0, QuotaTracker.SearchDailyLimit,
            usage?.OtherUnits ?? 0, QuotaTracker.OtherDailyLimit);
    }
}

public sealed class PersonalYouTubeLimitsView
{
    public int VideosPerChannel { get; set; }
}

public sealed partial class PersonalYouTubeService : IService, IRequiresRequest
{
    private readonly IAuthorizationContext _authorization;
    private readonly PersonalYouTubeStore _store;
    private readonly IHttpResultFactory _results;
    private readonly IUserManager _users;
    private readonly IAuthenticationRepository _tokens;
    public IRequest Request { get; set; } = null!;

    public Task<object> Get(GetPersonalYouTubeTv input)
    {
        var remote = PersonalYouTubeJobs.Current?.Remote;
        if (remote?.Tv == null) throw new MediaBrowser.Common.Extensions.ResourceNotFoundException("Item not found.");
        var auth = _authorization.GetAuthorizationInfo(Request);
        return remote.Tv.ReadAsync(remote, input, auth.User, auth.Token, Request, _results);
    }
    public PersonalYouTubeService(IAuthorizationContext authorization, IApplicationPaths paths, IHttpResultFactory results,
        IUserManager users, IAuthenticationRepository tokens)
    {
        _authorization = authorization;
        _store = new(Path.Combine(paths.DataPath, "youtube-personal"));
        _results = results;
        _users = users;
        _tokens = tokens;
    }
    private sealed class ProfileFailure : Exception
    {
        internal HttpStatusCode Status { get; }
        internal string Code { get; }
        internal ProfileFailure(HttpStatusCode status, string code, string message) : base(message)
        { Status = status; Code = code; }
    }
    private static Exception Error(HttpStatusCode status, string code, string message) => new ProfileFailure(status, code, message);
    private async Task<object> Respond<T>(Func<Task<T>> action) where T : class
    {
        object payload; var status = HttpStatusCode.OK;
        try { payload = await action().ConfigureAwait(false); }
        catch (ProfileFailure failure)
        { status = failure.Status; payload = new { ErrorCode = failure.Code, Message = failure.Message }; }
        var result = _results.GetResult(Request, JsonSerializer.SerializeToUtf8Bytes(payload), "application/json",
            new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
        Request.Response.StatusCode = (int)status;
        return result;
    }
    private Guid Owner()
    {
        var auth = _authorization.GetAuthorizationInfo(Request);
        var user = auth.User;
        if (user == null || user.Policy.IsDisabled || user.Id == Guid.Empty || string.IsNullOrEmpty(auth.Token))
            throw Error(HttpStatusCode.Unauthorized, "AuthenticationRequired", "Authentication required.");
        if (!SessionActive(_users, _tokens, user.Id, user.InternalId, auth.Token))
            throw Error(HttpStatusCode.Unauthorized, "AuthenticationRequired", "Authentication required.");
        return user.Id;
    }

    private static bool SessionActive(IUserManager users, IAuthenticationRepository repository, Guid id, long internalId, string token)
    {
        var live = users.GetUserById(id.ToString("N"));
        var tokens = repository.Get(new AuthenticationInfoQuery { AccessToken = token, IsActive = true }).Items;
        var maxDays = Plugin.Instance?.Options.PersonalYouTubeProfileSessionMaxAgeDays ?? 0;
        return live != null && !live.Policy.IsDisabled && live.InternalId == internalId &&
            tokens.Length == 1 && tokens[0].IsActive && tokens[0].UserId == live.InternalId &&
            string.Equals(tokens[0].AccessToken, token, StringComparison.Ordinal) &&
            maxDays >= 0 && (maxDays == 0 || (DateTimeOffset.UtcNow - tokens[0].DateCreated).TotalDays < maxDays);
    }

    private static string SessionTag(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    // Capture only the authentication services and the initiating session.
    // The request object is disposed long before the user can approve on a phone.
    private static Func<bool> SessionCheck(IUserManager users, IAuthenticationRepository repository, Guid owner,
        long internalId, string token) => () => SessionActive(users, repository, owner, internalId, token);

    private static void HistoryChanged(Guid owner, long revision)
    {
        QuotaTracker.RefreshMembers();
        PersonalYouTubeJobs.Current?.NotifySaved(owner, revision);
        PersonalYouTubeJobs.Current?.Catalog?.History?.Register(owner, initial: true);
        SyncPersonalHome();
    }

    private Guid ReadOwner()
    {
        var owner = Owner();
        var length = Request.Headers["Content-Length"];
        if (long.TryParse(length, out var size) && size > 32768)
            throw Error(HttpStatusCode.RequestEntityTooLarge, "ProfileTooLarge", "Profile body too large.");
        if (size != 0 || !string.IsNullOrEmpty(Request.Headers["Transfer-Encoding"]))
            throw Error(HttpStatusCode.BadRequest, "InvalidProfile", "Unexpected request body.");
        return owner;
    }
    private static PersonalYouTubeProfileView View(PersonalYouTubeStore.View value) => new()
    {
        OwnerUserId = value.OwnerUserId, CollectionId = value.CollectionId, GenerationId = value.GenerationId,
        Revision = value.Revision, KeyRevision = value.KeyRevision, State = value.State,
        Channels = value.Channels, HideShorts = value.HideShorts, HasApiKey = value.HasApiKey, Limits = Limits(),
        Quota = PersonalYouTubeQuotaView.From(value, PersonalYouTubeJobs.Current?.Catalog),
        ServerKeyFallback = PersonalYouTubeJobs.Current?.Catalog?.ServerKeyFallback(value) == true,
        SharedOAuthAvailable = PersonalYouTubeJobs.Current?.Catalog?.History?.SharedAvailable == true,
        PersonalOAuthAvailable = PersonalYouTubeJobs.Current?.Catalog?.History != null,
        PersonalOAuth = value.PersonalOAuth,
        HistoryTracking = PersonalYouTubeJobs.Current?.Catalog?.History?.CanTrack == true,
        HistoryAvailable = PersonalYouTubeJobs.Current?.Catalog?.History is { } history
            && (value.PersonalOAuth || history.SharedAvailable),
        HistoryLinked = value.HistoryLink != Guid.Empty,
        HistoryStatus = value.HistoryLink == Guid.Empty ? null : PersonalYouTubeJobs.Current?.Catalog?.History?.Status(value.OwnerUserId),
        HasServerApiKey = PersonalYouTubeJobs.Current?.HasServerApiKey == true
    };
    private static PersonalYouTubeLimitsView? Limits()
    {
        var limit = PersonalYouTubeJobs.Current?.Remote?.Limit
            ?? YouTubeChannel.ClampVideos(Plugin.Instance?.Options.MaxChannelVideos ?? 50);
        return new() { VideosPerChannel = limit };
    }
    private static PersonalYouTubeProfileView Execute(Func<PersonalYouTubeStore.View> action)
    {
        try { return View(action()); }
        catch (PersonalYouTubeTransferLease.WaitTimeoutException)
        { throw Error(HttpStatusCode.ServiceUnavailable, "ProfileBusy", "Personal profile is busy. Try again."); }
        catch (ArgumentException) { throw Error(HttpStatusCode.BadRequest, "InvalidProfile", "Invalid profile update."); }
        catch (InvalidOperationException) { throw Error(HttpStatusCode.Conflict, "ProfileConflict", "Profile revision changed or profile unavailable."); }
        catch (Exception error) when (error is IOException or InvalidDataException or CryptographicException or UnauthorizedAccessException)
        { throw Error(HttpStatusCode.ServiceUnavailable, "ProfileUnavailable", "Personal profile storage unavailable."); }
    }
    public Task<object> Get(GetPersonalYouTubeProfile request) => Respond(() => {
        var owner = ReadOwner();
        var view = Execute(() => _store.Read(owner));
        var history = PersonalYouTubeJobs.Current?.Catalog?.History;
        history?.RestorePair(view, SessionTag(_authorization.GetAuthorizationInfo(Request).Token));
        if (view.HistoryLinked) view.HistorySync = history?.Progress(owner, view.Revision);
        return Task.FromResult(view);
    });
    public Task<object> Post(ManageYouTubeHistory input) => Respond<object>(async () =>
    {
        var owner = Owner();
        var ct = Request.CancellationToken;
        try
        {
            var bytes = new byte[8193];
            int count, length = 0;
            while (length < bytes.Length && (count = await input.RequestStream.ReadAsync(bytes.AsMemory(length), ct).ConfigureAwait(false)) != 0)
                length += count;
            if (length == bytes.Length) throw new JsonException();
            using var doc = JsonDocument.Parse(bytes.AsMemory(0,length));
            var body = doc.RootElement;
            var action = body.GetProperty("Action").GetString() ?? "";
            var revision = body.GetProperty("ExpectedRevision").GetInt64();
            var id = body.TryGetProperty("RequestId",out var pair) ? Guid.Parse(pair.GetString()!) : Guid.Empty;
            if (Guid.Parse(body.GetProperty("OwnerUserId").GetString()!) != owner || Owner() != owner) throw new InvalidOperationException();
            var history = PersonalYouTubeJobs.Current?.Catalog?.History;
            if (history == null && action != "Disconnect") throw new InvalidOperationException();
            var auth = _authorization.GetAuthorizationInfo(Request);
            var check = SessionCheck(_users, _tokens, owner, auth.User.InternalId, auth.Token);
            if (action == "Sync")
            {
                if (history == null || !check() || _store.Read(owner).Revision != revision) throw new InvalidOperationException();
                var state = await history.FullSync(owner).WaitAsync(ct).ConfigureAwait(false);
                if (!check() || _store.Read(owner).Revision != revision) throw new InvalidOperationException();
                return new { OwnerUserId = owner, State = state, HistorySync = history.Progress(owner, revision) };
            }
            OAuthClient? personal = null;
            if (action == "Start" && body.TryGetProperty("PersonalOAuth", out var usePersonal) && usePersonal.GetBoolean())
                personal = new OAuthClient(body.GetProperty("ClientId").GetString() ?? "", body.GetProperty("ClientSecret").GetString() ?? "");
            object result = history != null
                ? await history.PairAsync(owner, revision, action, id, check, ct, SessionTag(auth.Token), HistoryChanged, personal)
                    .ConfigureAwait(false)
                : new { OwnerUserId = owner, State = "Disconnected", Revision = _store.Link(owner, revision, null, ct).Revision };
            if (action == "Disconnect") HistoryChanged(owner, _store.Read(owner).Revision);
            return result;
        }
        catch (ProfileFailure) { throw; }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            throw Error(HttpStatusCode.BadRequest, "HistoryLinkFailed", "YouTube account connection failed.");
        }
    });

    public Task<object> Get(GetPersonalYouTubeJob request) => Respond(() =>
    {
        var owner = ReadOwner();
        PersonalYouTubeJobView view;
        try
        {
            view = PersonalYouTubeJobs.Current?.Read(owner) ?? new() { OwnerUserId = owner, State = "Disabled" };
            if (view.ProfileRevision > 0 && view.State != "Deleted")
            {
                var profile = _store.Read(owner);
                if (profile.Revision == view.ProfileRevision) view.Quota = PersonalYouTubeQuotaView.From(profile, PersonalYouTubeJobs.Current?.Catalog);
            }
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException)
        { view = new() { OwnerUserId = owner, State = "Failed", ErrorCode = "StatusUnavailable" }; }
        try { view.ServerQuota = QuotaTracker.ForOwner(owner); }
        catch (Exception) { view.ServerQuota = null; }
        return Task.FromResult<object>(view);
    });
    public Task<object> Get(GetPersonalYouTubeServerStatus request) => Respond(() =>
    {
        var user = _users.GetUserById(ReadOwner().ToString("N"));
        if(user == null || !user.Policy.IsAdministrator)
            throw Error(HttpStatusCode.Forbidden, "AdministratorRequired", "Administrator required.");
        var options = Plugin.Instance?.Options;
        return Task.FromResult<object>(new {
            PersonalYouTubeEnabled = options?.PersonalYouTubeEnabled == true,
            WorkerRunning = PersonalYouTubeJobs.Current != null,
            HistorySettings = HistorySummary(),
            DispatchVerified = PersonalYouTubeDispatchGuard.Verified(),
            Creation = PersonalYouTubeNativeCreationHook.Snapshot(),
            References = PersonalYouTubeServiceReferenceGate.Snapshot(),
            Lists = PersonalYouTubeItemListGate.Snapshot(),
            Sync = PersonalYouTubeSyncGate.Snapshot(),
            Events = PersonalYouTubeEventGate.Snapshot(),
            Sessions = PersonalYouTubeSessionGate.Snapshot(),
            GlobalOutput = PersonalYouTubeGlobalOutputGate.Snapshot(),
            Live = PersonalYouTubeLiveGate.Snapshot(),
            RemotePlayback = PersonalYouTubeJobs.Current?.Remote != null
        });
    });
    private sealed class Input
    {
        public long? ExpectedRevision { get; set; }
        public string[]? Channels { get; set; }
        public string? ApiKey { get; set; }
        public bool ClearApiKey { get; set; }
        public bool? HideShorts { get; set; }
        public bool ForceRefresh { get; set; }
    }
    private static async Task<Input> ReadInput(Stream stream, bool deletion, CancellationToken cancellationToken)
    {
        if (stream == null) throw Error(HttpStatusCode.BadRequest, "InvalidProfile", "Profile body required.");
        // Bound the HTTP body independently of the number of saved channels.
        var maxBytes = deletion ? 32768 : 1024 * 1024;
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        while (true)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            if (buffer.Length + count > maxBytes)
                throw Error(HttpStatusCode.RequestEntityTooLarge, "ProfileTooLarge", "Profile body too large.");
            buffer.Write(bytes, 0, count);
        }
        try
        {
            using var doc = JsonDocument.Parse(buffer.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            var allowed = deletion ? new[] { "ExpectedRevision" } : new[] { "ExpectedRevision", "Channels", "ApiKey", "ClearApiKey", "HideShorts", "ForceRefresh" };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in doc.RootElement.EnumerateObject())
                if (!allowed.Contains(property.Name, StringComparer.OrdinalIgnoreCase) || !seen.Add(property.Name))
                    throw new JsonException();
            var input = JsonSerializer.Deserialize<Input>(doc.RootElement.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (input?.ExpectedRevision == null || input.ExpectedRevision < 0 || !deletion && input.Channels == null)
                throw new JsonException();
            return input;
        }
        catch (JsonException) { throw Error(HttpStatusCode.BadRequest, "InvalidProfile", "Invalid profile body."); }
    }
    public Task<object> Post(SavePersonalYouTubeProfile request) => Respond(async () => {
        var owner = Owner();
        var input = await ReadInput(request.RequestStream, false, Request.CancellationToken).ConfigureAwait(false);
        if (Owner() != owner) throw Error(HttpStatusCode.Unauthorized, "AuthenticationRequired", "Authentication required.");
        var view = Execute(() => _store.SaveCancellable(owner, input.ExpectedRevision!.Value, input.Channels!,
            input.ApiKey, input.ClearApiKey, PersonalYouTubeJobs.Current != null, Request.CancellationToken, input.HideShorts));
        var changed = view.Revision != input.ExpectedRevision;
        if (changed)
        {
            if (input.HideShorts.HasValue) PluginEntryPoint.RequestFolderWatchStateSync();
            QuotaTracker.RefreshMembers();
            SyncPersonalHome();
        }
        if (changed || input.ForceRefresh)
            PersonalYouTubeJobs.Current?.NotifySaved(owner, view.Revision, input.ForceRefresh);
        if (changed) PersonalYouTubeJobs.Current?.Catalog?.History?.Register(owner);
        return view;
    });
    public Task<object> Post(DeletePersonalYouTubeProfile request) => Respond(async () => {
        var owner = Owner();
        var input = await ReadInput(request.RequestStream, true, Request.CancellationToken).ConfigureAwait(false);
        if (Owner() != owner) throw Error(HttpStatusCode.Unauthorized, "AuthenticationRequired", "Authentication required.");
        var view = Execute(() => _store.DeleteCancellable(owner, input.ExpectedRevision!.Value, Request.CancellationToken));
        PluginEntryPoint.RequestFolderWatchStateSync();
        QuotaTracker.RefreshMembers();
        PersonalYouTubeJobs.Current?.Notify(owner);
        SyncPersonalHome();
        return view;
    });

    private static void SyncPersonalHome()
    {
        if (Plugin.Instance?.Options is { ShowLatestYouTubeOnHome: true } config
            && !YouTubeChannel.HasConfiguredSavedChannels(config.SavedItems))
            PluginEntryPoint.RequestHomeSectionSync("personal channel settings");
    }
}
