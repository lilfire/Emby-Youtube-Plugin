using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using MediaBrowser.Controller.Library;
using Profile = Emby.YouTubePlugin.PersonalYouTubeStore.Prepared;

namespace Emby.YouTubePlugin;

// Stored only inside the authenticated, encrypted per-profile credential.
// A plain class avoids generated record formatting of private fields.
internal sealed class OAuthClient
{
    internal readonly string Id, Secret;
    internal OAuthClient(string id, string secret)
    {
        if (!new HistorySettings { ClientId = id, ClientSecret = secret }.Valid())
            throw new InvalidDataException();
        Id = id;
        Secret = secret;
    }

    internal string Pack(string refresh)
    {
        static string Encode(string s) => Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(s));
        return Encode(Id) + "." + Encode(Secret) + "." + refresh;
    }

    internal static (OAuthClient Client, string Refresh) Unpack(string payload)
    {
        static string Decode(string s) => System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(s));
        var fields = payload.Split('.', 3);
        if (fields.Length != 3 || fields[2].Length is 0 or > 4096) throw new InvalidDataException();
        return (new(Decode(fields[0]), Decode(fields[1])), fields[2]);
    }
}

// All account state is per server instance. Neither the credential nor the tracking
// URLs belong in a DTO, API key query parameter, cache key, or exception log.
internal sealed partial class YouTubeHistory : IDisposable
{
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly PersonalYouTubeStore _store;
    private readonly Func<Guid,bool> _enabled;
    private readonly OAuthClient? _shared;
    private readonly string _playerName, _playerVersion;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<Guid, Account> _accounts = new();

    private sealed class Account
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal volatile Pending? Pair;
        internal Guid Link;
        internal string? Access;
        internal string QuotaIdentity = "";
        internal DateTimeOffset Until;
        internal volatile string Status = "Idle";
        internal Receipt? LastReport;
    }

    private sealed record Receipt(Guid Link, string Video, long Ticks);

    // A successful status code only acknowledges the request. Compare the next
    // independent read for the same account and video to the last interval.
    private void ReadBack(Profile profile, string video, Resume resume)
    {
        if (resume.Estimated || !_accounts.TryGetValue(profile.OwnerUserId, out var account)) return;
        lock (account)
        {
            if (account.Status == "Accepted" && account.LastReport is { } last && last.Link == profile.HistoryLink
                && last.Video == video && Math.Abs(TimeSpan.FromTicks(last.Ticks).TotalSeconds - resume.Seconds) <= 2)
                account.Status = "Matched";
        }
    }

    private sealed class Pending
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly CancellationTokenSource Stop = new();
        internal volatile string State = "Waiting";
        internal volatile string? LastGoogleReplyUtc;
        internal DateTimeOffset Until;
        internal long Revision;
        internal bool Personal;
        internal string Display = "", VerificationUrl = "", Session = "";
    }

    // Returning to settings may create a fresh controller. Only the original
    // signed-in session can retrieve the short, user-visible pairing code.
    internal void RestorePair(PersonalYouTubeProfileView view, string session)
    {
        if (!_accounts.TryGetValue(view.OwnerUserId, out var account)
            || account.Pair is not { } pair || pair.Revision != view.Revision || pair.Session != session) return;
        var state = pair.State;
        if (state == "Waiting" && pair.Until <= _now()) state = "Expired";
        view.HistoryStatus = state;
        view.PersonalPair = pair.Personal;
        if (state == "Waiting")
        {
            view.HistoryRequestId = pair.Id;
            view.HistoryUserCode = pair.Display;
            view.HistoryVerificationUrl = pair.VerificationUrl;
        }
    }

    internal static YouTubeHistory? Create(PersonalYouTubeStore store, IUserManager users)
    {
        HistorySettings? settings;
        try { settings = HistorySettings.FromEnvironment() ?? store.ReadHistorySettings(); }
        catch (Exception) { return null; }
        return new(store, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
            owner => users.GetUserById(owner.ToString("N")) is { Policy.IsDisabled: false, Policy.EnableMediaPlayback: true },
            settings);
    }

    // A personal link works independently of the optional shared OAuth credentials.
    internal YouTubeHistory(PersonalYouTubeStore store, HttpMessageHandler handler, Func<Guid,bool> enabled,
        HistorySettings? settings, Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
        : this(store, handler, enabled,
            settings?.SharedEnabled == true ? settings.ClientId : "",
            settings?.SharedEnabled == true ? settings.ClientSecret : "",
            TvClientName, TvPlayerVersion, clock, delay) { }

    internal YouTubeHistory(PersonalYouTubeStore store, HttpMessageHandler handler, Func<Guid,bool> enabled,
        string clientId, string clientSecret, string playerName, string playerVersion, Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _delay = delay ?? Task.Delay;
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _store = store; _enabled = enabled;
        _http = new(handler) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        _shared = clientId.Length == 0 && clientSecret.Length == 0 ? null : new OAuthClient(clientId, clientSecret);
        _playerName = playerName; _playerVersion = playerVersion;
    }

    internal bool CanTrack => _playerName.Length > 0 && _playerVersion.Length > 0;
    internal string Status(Guid owner) => !CanTrack ? "CatalogOnly" : _accounts.TryGetValue(owner, out var account) ? account.Status : "Idle";
    internal bool SharedDisabled => _shared == null;
    internal bool SharedAvailable => !SharedDisabled && !_shutdown.IsCancellationRequested;
    internal bool CanUse(Profile profile) => !_shutdown.IsCancellationRequested && (profile.PersonalOAuth || SharedAvailable);
    internal string QuotaIdentity(Profile profile) =>
        _accounts.TryGetValue(profile.OwnerUserId, out var account) && account.Link == profile.HistoryLink && CanUse(profile)
            ? account.QuotaIdentity : throw new InvalidOperationException();

    private static string? Text(JsonElement obj, string field) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString() : null;

    private static int Number(JsonElement obj, string field, int fallback) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
        ? n : fallback;

    private async Task<JsonElement> Form(OAuthClient client, string route, Dictionary<string,string> fields, CancellationToken ct)
    {
        fields["client_id"] = client.Id;
        if (route == "token") fields["client_secret"] = client.Secret;
        using var body = new FormUrlEncodedContent(fields);
        using var response = await _http.PostAsync("https://oauth2.googleapis.com/" + route, body, ct).ConfigureAwait(false);
        if ((int)response.StatusCode >= 500) throw new HttpRequestException();
        if ((int)response.StatusCode == 429 && fields.ContainsKey("device_code"))
            return JsonSerializer.SerializeToElement(new { error = "slow_down" });
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && Text(data,"error") == null) throw new InvalidDataException();
        return data;
    }

    private void Cache(Account account, Guid link, JsonElement result, OAuthClient client)
    {
        var token = Text(result, "access_token");
        if (string.IsNullOrEmpty(token) || token.Any(c => c < 33 || c > 126)) throw new InvalidDataException();
        account.QuotaIdentity = "oauth:" + client.Id;
        account.Link = link;
        account.Access = token;
        account.Until = _now().AddSeconds(Math.Clamp(Number(result, "expires_in", 300) - 60, 0, 3600));
    }

    internal async Task<object> PairAsync(Guid owner, long revision, string action, Guid requestId,
        Func<bool> stillOwner, CancellationToken ct, string session = "", Action<Guid, long>? linked = null,
        OAuthClient? personal = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        ct = lifetime.Token;
        var account = _accounts.GetOrAdd(owner, _ => new());
        await account.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var view = _store.Read(owner);
            if (!stillOwner()) throw new InvalidOperationException();
            // The previous shared connection remains usable until the personal grant is committed.
            if (action == "Poll" && view.HistoryLink != Guid.Empty && view.Revision != revision)
                return new { OwnerUserId = owner, State = "Linked", view.Revision };
            if (view.Revision != revision) throw new InvalidOperationException();
            if (action == "Disconnect")
            {
                var saved = _store.Link(owner, revision, null, ct);
                account.Pair?.Stop.Cancel();
                account.Pair = null; account.Access = null; account.Link = default; account.Status = "Idle";
                account.LastReport = null;
                _feeds.TryRemove(owner, out _);
                Forget(owner);
                return new { OwnerUserId = owner, State = "Disconnected", saved.Revision };
            }
            if (!_enabled(owner) || view.HasApiKey) throw new InvalidOperationException();
            if (action == "Start")
            {
                if (view.HistoryLink != Guid.Empty && (personal == null || view.PersonalOAuth))
                    throw new InvalidOperationException();
                var client = personal ?? _shared ?? throw new InvalidOperationException();
                var result = await Form(client, "device/code", new() { ["scope"] = "https://www.googleapis.com/auth/youtube" }, ct).ConfigureAwait(false);
                var code = Text(result, "device_code");
                var display = Text(result, "user_code");
                var url = Text(result,"verification_url") ?? Text(result,"verification_uri");
                if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(display) ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
                    uri.UserInfo != "" || uri.Host is not ("www.google.com" or "google.com" or "accounts.google.com"
                        or "youtube.com" or "www.youtube.com")) throw new InvalidDataException();
                var seconds = Math.Max(Number(result, "interval", 5), 5);
                var ttl = Math.Clamp(Number(result, "expires_in", 0), 0, 1800);
                if (seconds >= ttl || !stillOwner()) throw new InvalidDataException();
                var pair = new Pending { Revision = revision, Personal = personal != null, Until = _now().AddSeconds(ttl),
                    Display = display, VerificationUrl = url, Session = session };
                account.Pair?.Stop.Cancel();
                account.Pair = pair;
                // Do not let Emby's request lifetime or AsyncLocals escape into the worker.
                void StartWorker() => _ = Task.Run(() => AwaitApproval(owner, account, pair, code, seconds, stillOwner, linked, client));
                if (ExecutionContext.IsFlowSuppressed()) StartWorker();
                else using (ExecutionContext.SuppressFlow()) StartWorker();
                return new { OwnerUserId = owner, State = "Start", RequestId = pair.Id, VerificationUrl = url, UserCode = display, Interval = 2 };
            }
            var pending = account.Pair;
            if (pending == null || pending.Revision != revision || pending.Id != requestId || pending.Session != session)
                throw new InvalidOperationException();
            if (action == "Cancel")
            {
                account.Pair = null;
                pending.Stop.Cancel();
                return new { OwnerUserId = owner, State = "Cancelled" };
            }
            if (action != "Poll") throw new InvalidOperationException();
            // Browser requests only read status. They never redeem a code.
            return new { OwnerUserId = owner, State = pending.State, pending.LastGoogleReplyUtc, Interval = 2 };
        }
        finally { account.Gate.Release(); }
    }

    private async Task AwaitApproval(Guid owner, Account account, Pending pair, string code, int seconds,
        Func<bool> stillOwner, Action<Guid, long>? linked, OAuthClient client)
    {
        bool Current() => ReferenceEquals(account.Pair, pair) && _accounts.TryGetValue(owner, out var live)
            && ReferenceEquals(live, account) && stillOwner() && _enabled(owner)
            && _store.Read(owner).Revision == pair.Revision;

        try
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(pair.Stop.Token, _shutdown.Token);
            var ct = lifetime.Token;
            var remaining = pair.Until - _now();
            if (remaining <= TimeSpan.Zero) { pair.State = "Expired"; return; }
            lifetime.CancelAfter(remaining);
            while (true)
            {
                await _delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (_now() >= pair.Until) { pair.State = "Expired"; return; }
                if (!Current()) { pair.State = "Revoked"; return; }
                JsonElement data;
                try
                {
                    data = await Form(client, "token", new() { ["device_code"] = code,
                        ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code" }, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
                {
                    seconds = Math.Max(seconds, Math.Min(60, seconds * 2));
                    continue;
                }
                pair.LastGoogleReplyUtc = _now().UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                var error = Text(data, "error");
                if (error == "authorization_pending") continue;
                if (error == "slow_down") { seconds += 5; continue; }
                if (error != null)
                {
                    pair.State = error switch {
                        "access_denied" => "Denied",
                        "expired_token" => "Expired",
                        "invalid_client" or "unauthorized_client" => "ClientRejected",
                        _ => "PairFailed"
                    };
                    return;
                }
                var refresh = Text(data, "refresh_token");
                if (string.IsNullOrWhiteSpace(refresh)) { pair.State = "MissingRefresh"; return; }
                long revision;
                await account.Gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    if (_now() >= pair.Until) { pair.State = "Expired"; return; }
                    if (!Current()) { pair.State = "Revoked"; return; }
                    var saved = _store.Link(owner, pair.Revision, refresh, ct, pair.Personal ? client : null);
                    revision = saved.Revision;
                    account.Pair = null;
                    account.Access = null;
                    account.LastReport = null;
                    account.Link = default;
                    account.Status = "Idle";
                    Forget(owner);
                    if (!string.IsNullOrEmpty(Text(data, "access_token"))) Cache(account, saved.HistoryLink, data, client);
                }
                finally { account.Gate.Release(); }
                PluginLog.Write("[YT] YouTube account pairing saved.");
                linked?.Invoke(owner, revision);
                return;
            }
        }
        catch (OperationCanceledException) { pair.State = "Expired"; }
        catch (Exception) { pair.State = "PairFailed"; }
        finally
        {
            // Never retain a display code after the request has finished.
            pair.Display = pair.VerificationUrl = "";
            if (pair.State != "Waiting") PluginLog.Write("[YT] YouTube account pairing ended: " + pair.State);
        }
    }

    private bool Valid(Profile p) => CanUse(p) && p.HistoryLink != Guid.Empty
        && _enabled(p.OwnerUserId) && _store.IsCurrent(p);

    internal async Task<string> AccessAsync(Profile p, CancellationToken ct)
    {
        var state = _accounts.GetOrAdd(p.OwnerUserId, _ => new());
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Valid(p)) throw new InvalidOperationException();
            if (state.Link == p.HistoryLink && state.Access != null && state.Until > _now()) return state.Access;
            var secret = _store.RefreshSecret(p);
            var (client, refresh) = p.PersonalOAuth ? OAuthClient.Unpack(secret)
                : (_shared ?? throw new InvalidOperationException(), secret);
            var result = await Form(client, "token", new() {
                ["grant_type"] = "refresh_token", ["refresh_token"] = refresh },ct).ConfigureAwait(false);
            if (!Valid(p)) throw new InvalidOperationException();
            Cache(state, p.HistoryLink, result, client);
            return state.Access!;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.Status = "AuthFailed";
            throw new PersonalYouTubeJobFailure("HistoryAuthFailed");
        }
        finally { state.Gate.Release(); }
    }

    internal void Removed(Guid owner)
    {
        _feeds.TryRemove(owner, out _);
        if (_accounts.TryRemove(owner, out var removed)) removed.Pair?.Stop.Cancel();
        Forget(owner);
    }

    public void Dispose()
    {
        if (_manager != null) _manager.SessionStarted -= Opened;
        _shutdown.Cancel();
        _feeds.Clear();
        lock (_sync) _sessions.Clear();
        _http.Dispose();
        _accounts.Clear();
    }
}
