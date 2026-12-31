using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Emby.YouTubePlugin;

// Private metadata input. Check the profile generation before publishing.
internal sealed partial class PersonalYouTubeCatalog
{
    internal sealed record Video(string Id, string Title, string Description);
    internal sealed record Page(Guid OwnerUserId, Guid CollectionId, Guid GenerationId,
        long Revision, long KeyRevision, string ChannelId, Video[] Videos, string? NextPageToken)
    {
        internal string? Name { get; init; }
        internal string? Thumbnail { get; init; }
        internal YouTubeBrand? Brand { get; init; }
    }
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    // Covers headers and the complete body of one attempt.
    internal TimeSpan RequestLimit { get; set; } = TimeSpan.FromSeconds(30);
    internal TimeSpan[] RetryDelays { get; set; } = YouTubeRequestPolicy.DefaultDelays();
    private readonly PersonalYouTubeStore _store;
    private readonly HttpClient _client;
    private readonly Action<string, Guid>? _chargeServer;
    // Resolve the current administrator setting at request time. Keep the
    // shared key out of profile snapshots, job state and public responses.
    internal Func<string?> ServerApiKey { private get; init; } = static () => null;
    private YouTubeHistory? _history;
    internal YouTubeHistory? History { get => Volatile.Read(ref _history); init => _history = value; }
    internal void ReplaceHistory(YouTubeHistory? next)
    {
        var previous = Interlocked.Exchange(ref _history, next);
        QuotaTracker.RefreshMembers();
        previous?.Dispose();
    }

    // The link is kept for reactivation. Only a disabled shared client changes the
    // catalog credential. Failed OAuth requests must never spend server quota.
    internal bool UsesOAuth(Guid link, bool personal) =>
        link != Guid.Empty && (personal || History?.SharedDisabled != true);

    internal static QuotaSource GetQuotaSource(PersonalYouTubeStore.View profile, PersonalYouTubeCatalog? catalog)
    {
        if (profile.HasApiKey) return QuotaSource.PersonalApiKey;
        if (profile.HistoryLink == Guid.Empty || catalog?.UsesOAuth(profile.HistoryLink, profile.PersonalOAuth) == false)
            return QuotaSource.ServerApiKey;
        return profile.PersonalOAuth ? QuotaSource.PersonalOAuth : QuotaSource.ServerOAuth;
    }

    internal bool UsesOwnQuota(PersonalYouTubeStore.View profile) =>
        GetQuotaSource(profile, this) != QuotaSource.ServerApiKey;

    internal bool ServerKeyFallback(PersonalYouTubeStore.View profile) =>
        profile.HistoryLink != Guid.Empty && !UsesOwnQuota(profile) && HasServerApiKey;

    internal bool HasServerApiKey => !string.IsNullOrWhiteSpace(ServerApiKey());
    internal PersonalYouTubeCatalog(PersonalYouTubeStore store, HttpClient? client = null,
        Action<string, Guid>? testMeter = null)
    {
        _store = store;
        _client = client ?? Client;
        // Synthetic HTTP clients must never charge the live server ledger.
        _chargeServer = client == null ? (path, owner) => QuotaTracker.RecordCall(path, owner) : testMeter;
    }

    internal async Task<Page> ReadPageAsync(PersonalYouTubeStore.Prepared snapshot,
        string channelId, string? pageToken, CancellationToken cancellationToken)
    {
        // Local-library verification reads one page at a time.
        await foreach (var page in ReadPagesAsync(snapshot, channelId, cancellationToken, pageToken).ConfigureAwait(false))
            return page;
        throw new InvalidDataException("Missing YouTube playlist response.");
    }

    private PersonalYouTubeStore.Prepared ValidateSnapshot(PersonalYouTubeStore.Prepared snapshot, string channelId)
    {
        // A copied snapshot cannot introduce a different key or channel list.
        var current = _store.Prepare(snapshot.OwnerUserId);
        if (!_store.IsCurrent(snapshot) || current.ApiKey != snapshot.ApiKey
            || !current.Channels.SequenceEqual(snapshot.Channels, StringComparer.Ordinal)
            || !current.Channels.Contains(channelId, StringComparer.Ordinal))
            throw new InvalidOperationException("Personal YouTube profile changed or channel unavailable.");
        if (current.ApiKey == null && !UsesOAuth(current.HistoryLink, current.PersonalOAuth) && !HasServerApiKey)
            throw new InvalidOperationException("YouTube API key required.");
        return current;
    }

    // Keep channel metadata scoped to one refresh of one owner's channel.
    internal async IAsyncEnumerable<Page> ReadPagesAsync(PersonalYouTubeStore.Prepared snapshot,
        string channelId, [EnumeratorCancellation] CancellationToken cancellationToken, string? pageToken = null)
    {
        var current = ValidateSnapshot(snapshot, channelId);
        if (pageToken != null && !ValidToken(pageToken))
            throw new ArgumentException("Invalid YouTube page token.");

        // The shared credential does not change the owner's channel list or cache.
        using var channel = await ReadAsync("channels?part=contentDetails,snippet,brandingSettings,statistics&id="
            + Uri.EscapeDataString(channelId), current, cancellationToken).ConfigureAwait(false);
        var items = channel.RootElement.GetProperty("items");
        if (items.GetArrayLength() != 1 || items[0].GetProperty("id").GetString() != channelId)
            throw new InvalidDataException("YouTube channel unavailable.");
        var uploads = items[0].GetProperty("contentDetails").GetProperty("relatedPlaylists")
            .GetProperty("uploads").GetString();
        if (uploads == null || !Regex.IsMatch(uploads, @"\AUU[A-Za-z0-9_-]{22}\z"))
            throw new InvalidDataException("Invalid YouTube uploads playlist.");
        var name = YouTubeApi.GetNestedString(items[0], "snippet", "title");
        var thumbnail = YouTubeApi.GetBestThumbnail(items[0]);
        var brand = YouTubeBrand.Read(items[0]);
        var playlist = "playlistItems?part=snippet,contentDetails,status&maxResults=50&playlistId="
            + Uri.EscapeDataString(uploads);
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tokens.Count > 0) current = ValidateSnapshot(snapshot, channelId);
            var query = pageToken == null ? playlist : playlist + "&pageToken=" + Uri.EscapeDataString(pageToken);
            // ReadAsync rechecks the revision and charges each attempt, including retries.
            var page = await ReadPlaylistPageAsync(current, channelId, query, cancellationToken).ConfigureAwait(false);
            yield return page with { Name = name, Thumbnail = thumbnail, Brand = brand };
            pageToken = page.NextPageToken;
            if (pageToken != null && !tokens.Add(pageToken))
                throw new InvalidDataException("Repeated YouTube page token.");
        } while (pageToken != null && tokens.Count < 10);
    }

    private async Task<Page> ReadPlaylistPageAsync(PersonalYouTubeStore.Prepared current, string channelId,
        string query, CancellationToken cancellationToken)
    {
        using var videos = await ReadAsync(query, current, cancellationToken).ConfigureAwait(false);
        var result = new List<Video>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in videos.RootElement.GetProperty("items").EnumerateArray())
        {
            var id = item.GetProperty("contentDetails").GetProperty("videoId").GetString();
            var snippet = item.GetProperty("snippet");
            if (id == null || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z")
                || snippet.GetProperty("channelId").GetString() != channelId)
                throw new InvalidDataException("Invalid YouTube uploads item.");
            // Deleted and private entries stay in the playlist without media.
            if (item.TryGetProperty("status", out var status) && status.TryGetProperty("privacyStatus", out var privacy)
                && privacy.GetString() is not ("public" or "unlisted")) continue;
            // One video has one description per page: the first, newest entry.
            if (!seen.Add(id)) continue;
            result.Add(new(id, snippet.GetProperty("title").GetString() ?? "",
                snippet.GetProperty("description").GetString() ?? ""));
        }
        var next = videos.RootElement.TryGetProperty("nextPageToken", out var token) ? token.GetString() : null;
        if (next != null && !ValidToken(next)) throw new InvalidDataException("Invalid YouTube page token.");
        if (!_store.IsCurrent(current))
            throw new InvalidOperationException("Personal YouTube profile changed during retrieval.");
        return new(current.OwnerUserId, current.CollectionId, current.GenerationId, current.Revision,
            current.KeyRevision, channelId, result.ToArray(), next);
    }

    private static bool ValidToken(string token) => token.Length is > 0 and <= 2048 && !token.Any(char.IsControl);

    private void RecordAttempt(Guid owner, long revision, string key, bool personal, string query)
    {
        var endpoint = "/" + query.Split('?')[0] + "?";
        if (!personal)
        {
            _chargeServer?.Invoke(endpoint, owner);
            return;
        }
        // A pasted copy of the server credential is not an independent key.
        if (key == ServerApiKey()?.Trim()) throw new PersonalYouTubeJobFailure("YouTubeKeyRejected");
        if (ReferenceEquals(_client, Client)) _store.RecordPersonalCall(owner, revision, endpoint);
    }

    private async Task<JsonDocument> ReadLinked(string query, PersonalYouTubeStore.Prepared snapshot,
        CancellationToken cancellationToken, Action? sent = null)
    {
        var history = History ?? throw new PersonalYouTubeJobFailure("HistoryAuthFailed");
        var access = await history.AccessAsync(snapshot, cancellationToken).ConfigureAwait(false);
        return await YouTubeRequestPolicy.ReadAsync(_client, "https://www.googleapis.com/youtube/v3/" + query,
            history.QuotaIdentity(snapshot), RequestLimit, RetryDelays, () =>
            {
                if (!history.CanUse(snapshot) || !_store.IsCurrent(snapshot)) throw new InvalidOperationException();
                _store.RecordPersonalCall(snapshot.OwnerUserId, snapshot.Revision, "/" + query.Split('?')[0] + "?");
                sent?.Invoke();
            }, cancellationToken, serverKey: false, bearer: access).ConfigureAwait(false);
    }

    private Task<JsonDocument> ReadAsync(string query, PersonalYouTubeStore.Prepared snapshot,
        CancellationToken cancellationToken)
    {
        if (UsesOAuth(snapshot.HistoryLink, snapshot.PersonalOAuth)) return ReadLinked(query, snapshot, cancellationToken);
        var key = snapshot.ApiKey ?? ServerApiKey()?.Trim();
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("YouTube API key required.");
        var url = "https://www.googleapis.com/youtube/v3/" + query + "&key=" + Uri.EscapeDataString(key);
        return YouTubeRequestPolicy.ReadAsync(_client, url, key, RequestLimit, RetryDelays, () =>
        {
            if (!_store.IsCurrent(snapshot) || UsesOAuth(snapshot.HistoryLink, snapshot.PersonalOAuth)
                || (snapshot.ApiKey == null && key != ServerApiKey()?.Trim()))
                throw new InvalidOperationException("Personal YouTube profile changed.");
            RecordAttempt(snapshot.OwnerUserId, snapshot.Revision, key, snapshot.ApiKey != null, query);
        }, cancellationToken, serverKey: snapshot.ApiKey == null);
    }

}
