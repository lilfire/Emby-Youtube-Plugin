using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Security;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

[Route("/YouTubePlugin/MyProfile/ChannelSearch", "POST")]
[Authenticated]
public sealed class SearchPersonalChannels : IRequiresRequestStream
{
    public Stream RequestStream { get; set; } = null!;
}

internal sealed record ChannelMatch(string Id, string Name, string? Handle, string? Description, string? Image)
{
    internal static string? Thumbnail(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host is "yt3.ggpht.com" or "yt3.googleusercontent.com" or "i.ytimg.com") ? url : null;
}

internal sealed record ChannelMatches(ChannelMatch[] Items, string? NextPageToken = null, string? ErrorCode = null);

// Search uses the same private, bounded transport and error mapping as the catalog.
// The first search can precede creation of a profile. Never create a draft just to search.
internal sealed partial class PersonalYouTubeCatalog
{
    private static readonly Regex ChannelId = new(@"\AUC[A-Za-z0-9_-]{22}\z");
    private static readonly Regex Handle = new(@"\A@[\p{L}\p{M}\p{N}_.·-]{1,100}\z");

    private static string SearchQuery(string input, string? page)
    {
        var text = input.Trim();
        if (text.Length is 0 or > 512 || text.Any(char.IsControl) || page != null && !ValidToken(page))
            throw new ArgumentException();

        const string invalidLink = "InvalidChannelLink";
        if (Regex.IsMatch(text, @"\A(?:[\w+.-]+:|//|www\.|(?:[\w-]+\.)+(?:youtube\.com|youtu\.be|[\w-]+/)|(?:youtube\.com|youtu\.be)(?:/|\z))",
                RegexOptions.IgnoreCase))
        {
            if (!text.Contains("://")) text = "https://" + text.TrimStart('/');
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
                || uri.UserInfo.Length != 0 || !uri.IsDefaultPort
                || uri.Host is not ("www.youtube.com" or "m.youtube.com" or "youtube.com" or "music.youtube.com"))
                throw new PersonalYouTubeJobFailure(invalidLink);
            var path = Uri.UnescapeDataString(uri.AbsolutePath).Trim('/');
            if (path.StartsWith("channel/", StringComparison.Ordinal) && ChannelId.IsMatch(path[8..]))
                text = path[8..];
            else if (Handle.IsMatch(path)) text = path;
            else throw new PersonalYouTubeJobFailure(invalidLink);
        }
        if (ChannelId.IsMatch(text) || Handle.IsMatch(text))
        {
            if (page != null) throw new ArgumentException();
            return "channels?part=snippet&" + (text.StartsWith('@') ? "forHandle=" : "id=") + Uri.EscapeDataString(text);
        }
        if (text.StartsWith('@')) throw new PersonalYouTubeJobFailure(invalidLink);
        return "search?part=snippet&type=channel&maxResults=5&q=" + Uri.EscapeDataString(text)
            + (page == null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
    }

    internal PersonalYouTubeStore.View SearchProfile(Guid owner) => _store.Read(owner);

    internal async Task<ChannelMatches> SubscriptionsAsync(Guid owner, long revision, string? page, CancellationToken token)
    {
        if (page != null && !ValidToken(page)) throw new ArgumentException();
        var profile = SearchProfile(owner);
        if (profile.Revision != revision) throw new InvalidOperationException();
        if (!profile.PersonalOAuth || profile.HistoryLink == Guid.Empty)
            return new(Array.Empty<ChannelMatch>(), ErrorCode: "PersonalOAuthRequired");
        var snapshot = _store.Prepare(owner);
        if (snapshot.Revision != revision || !snapshot.PersonalOAuth || snapshot.HistoryLink != profile.HistoryLink)
            throw new InvalidOperationException();

        // Never fall back to a shared credential for this private list.
        var path = "subscriptions?part=snippet&mine=true&order=alphabetical&maxResults=50" +
            "&fields=nextPageToken,items(snippet(title,resourceId/channelId,thumbnails))" +
            (page == null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
        try
        {
            using var doc = await ReadLinked(path, snapshot, token).ConfigureAwait(false);
            var root = doc.RootElement;
            var next = YouTubeApi.GetString(root, "nextPageToken");
            if (next != null && (!ValidToken(next) || next == page))
                throw new PersonalYouTubeJobFailure("YouTubeRequestFailed");
            var found = new Dictionary<string, ChannelMatch>(StringComparer.Ordinal);
            foreach (var item in root.GetProperty("items").EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("snippet", out var snippet)
                    || snippet.ValueKind != JsonValueKind.Object) continue;
                // snippet.channelId belongs to the subscriber.
                var id = YouTubeApi.GetNestedString(snippet, "resourceId", "channelId");
                var name = YouTubeApi.GetString(snippet, "title");
                if (id == null || !ChannelId.IsMatch(id) || string.IsNullOrWhiteSpace(name)) continue;
                found.TryAdd(id, new(id, name, null, null, ChannelMatch.Thumbnail(YouTubeApi.GetBestThumbnail(item))));
            }
            return new(found.Values.ToArray(), next);
        }
        catch (PersonalYouTubeJobFailure failure) when (failure.Code == "YouTubeKeyRejected")
        {
            return new(Array.Empty<ChannelMatch>(), ErrorCode: "HistoryAuthFailed");
        }
    }

    internal async Task<ChannelMatches> LookupAsync(Guid owner, long revision, string? query, string? page,
        PersonalYouTubeRemote remote, CancellationToken token)
    {
        var profile = _store.Read(owner);
        if (profile.Revision != revision) throw new InvalidOperationException();
        var found = new Dictionary<string, ChannelMatch>(StringComparer.Ordinal);
        var requests = new List<string>();
        if (query != null) requests.Add(SearchQuery(query, page));
        else
        {
            // Resolve only IDs from this owner's persisted revision, never IDs supplied by a client.
            var tree = remote.For(owner);
            if (tree != null && tree.Identity.GenerationId == profile.GenerationId && tree.Identity.Revision == revision)
                foreach (var node in tree.Listings.Values.Select(listing => listing.Folder))
                    if (node.Parent == null && node.Name != node.ChannelId && !string.IsNullOrWhiteSpace(node.Name))
                        found[node.ChannelId] = new(node.ChannelId, node.Name, null, null, ChannelMatch.Thumbnail(node.Image));
            foreach (var batch in profile.Channels.Where(id => !found.ContainsKey(id)).Chunk(50))
                requests.Add("channels?part=snippet&maxResults=50&id=" + string.Join(",", batch));
        }

        string? next = null;
        foreach (var request in requests)
        {
            var search = request.StartsWith("search?", StringComparison.Ordinal);
            var linked = UsesOAuth(profile.HistoryLink, profile.PersonalOAuth) ? _store.Prepare(owner) : null;
            var key = profile.HasApiKey ? _store.Prepare(owner).ApiKey : ServerApiKey()?.Trim();
            if (SearchProfile(owner).Revision != revision) throw new InvalidOperationException();
            if (linked == null && string.IsNullOrEmpty(key)) return new(found.Values.ToArray(), null, "MissingKey");

            // The shared policy may wait for the key or retry. Check identity and
            // charge only actual attempts, including any direct quota probe.
            var sent = false;
            Task<JsonDocument> Read(string path)
            {
                if (linked != null) return ReadLinked(path, linked, token, () => sent = true);
                if (string.IsNullOrEmpty(key)) throw new InvalidOperationException();
                var url = "https://www.googleapis.com/youtube/v3/" + path + "&key=" + Uri.EscapeDataString(key);
                return YouTubeRequestPolicy.ReadAsync(_client, url, key, RequestLimit, RetryDelays, () =>
                {
                    if (SearchProfile(owner).Revision != revision || UsesOAuth(profile.HistoryLink, profile.PersonalOAuth)
                        || (!profile.HasApiKey && key != ServerApiKey()?.Trim()))
                        throw new InvalidOperationException();
                    RecordAttempt(owner, revision, key, profile.HasApiKey, path);
                    sent = true;
                }, token, serverKey: !profile.HasApiKey);
            }

            try
            {
                using var doc = await Read(request).ConfigureAwait(false);
                var root = doc.RootElement;
                if (search && YouTubeApi.GetString(root, "nextPageToken") is string more && ValidToken(more)) next = more;
                foreach (var item in root.GetProperty("items").EnumerateArray())
                {
                    var id = search ? YouTubeApi.GetNestedString(item, "id", "channelId") : YouTubeApi.GetString(item, "id");
                    var name = YouTubeApi.GetNestedString(item, "snippet", "title");
                    if (id == null || !ChannelId.IsMatch(id) || string.IsNullOrWhiteSpace(name)
                        || query == null && !profile.Channels.Contains(id, StringComparer.Ordinal)) continue;
                    var handle = YouTubeApi.GetNestedString(item, "snippet", "customUrl");
                    var description = YouTubeApi.GetNestedString(item, "snippet", "description")?.Trim();
                    found.TryAdd(id, new(id, name, handle != null && Handle.IsMatch(handle) ? handle : null,
                        description?.Length > 160 ? description[..160] + "…" : description,
                        ChannelMatch.Thumbnail(YouTubeApi.GetBestThumbnail(item))));
                    if (query != null && found.Count == 5) break;
                }
            }
            catch (PersonalYouTubeJobFailure failure)
            {
                var code = failure.Code;
                if (code == "YouTubeKeyRejected") code = linked != null ? "HistoryAuthFailed" : profile.HasApiKey ? "PersonalKeyRejected" : "ServerKeyRejected";
                if (code == "YouTubeQuotaExceeded" && search)
                {
                    code = "SearchQuotaExceeded";
                    // Probe the independent channels quota once on an actual
                    // rejection. A locally blocked search must not send traffic.
                    if (sent)
                    {
                        try
                        {
                            using var probe = await Read("channels?part=id&forHandle=YouTube").ConfigureAwait(false);
                            code = "DirectLookupAvailable";
                        }
                        catch (PersonalYouTubeJobFailure) { /* No direct lookup suggestion. */ }
                    }
                }
                return new(found.Values.ToArray(), null, code);
            }
        }
        return new(found.Values.ToArray(), next);
    }
}

public sealed class YouTubeChannelSearchService : IService, IRequiresRequest
{
    private static readonly ConcurrentDictionary<Guid, byte> Pending = new();
    private readonly IAuthorizationContext _authorization;
    private readonly IUserManager _users;
    private readonly IAuthenticationRepository _tokens;
    private readonly IHttpResultFactory _results;
    private readonly ILibraryManager _library;
    private readonly IChannelManager _channels;
    public IRequest Request { get; set; } = null!;

    public YouTubeChannelSearchService(IAuthorizationContext authorization, IUserManager users,
        IAuthenticationRepository tokens, IHttpResultFactory results, ILibraryManager library, IChannelManager channels)
    {
        _authorization = authorization;
        _users = users;
        _tokens = tokens;
        _results = results;
        _library = library;
        _channels = channels;
    }

    // Match MyProfile's active session checks, including optional maximum session age.
    private User? Principal()
    {
        var auth = _authorization.GetAuthorizationInfo(Request);
        var user = auth.User;
        if (user == null || user.Id == Guid.Empty || user.Policy.IsDisabled || string.IsNullOrEmpty(auth.Token)) return null;
        var live = _users.GetUserById(user.Id.ToString("N"));
        var tokens = _tokens.Get(new AuthenticationInfoQuery { AccessToken = auth.Token, IsActive = true }).Items;
        var days = Plugin.Instance?.Options.PersonalYouTubeProfileSessionMaxAgeDays ?? 0;
        if (live == null || live.Policy.IsDisabled || live.InternalId != user.InternalId ||
            tokens.Length != 1 || !tokens[0].IsActive || tokens[0].UserId != live.InternalId ||
            !string.Equals(tokens[0].AccessToken, auth.Token, StringComparison.Ordinal) ||
            days < 0 || days > 0 && (DateTimeOffset.UtcNow - tokens[0].DateCreated).TotalDays >= days) return null;
        return live;
    }

    private bool Available(User user)
    {
        var policy = user.Policy;
        if (Plugin.Instance?.Options.PersonalYouTubeEnabled != true || !PersonalYouTubeDispatchGuard.Verified()
            || !policy.EnableMediaPlayback
            || policy.BlockUnratedItems.Contains(MediaBrowser.Model.Configuration.UnratedItem.ChannelContent)) return false;
        var roots = _library.GetItemList(new InternalItemsQuery { Recursive = true, IncludeItemTypes = new[] { "Channel" } });
        return roots.OfType<Channel>().Any(root => YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channels, root)
            && (policy.EnableAllChannels || policy.EnabledChannels.Any(c => Guid.TryParse(c, out var id) && id == root.Id))
            && root.IsVisible(user));
    }

    private object Reply(object payload, int status = 200)
    {
        var result = _results.GetResult(Request, JsonSerializer.SerializeToUtf8Bytes(payload), "application/json",
            new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
        Request.Response.StatusCode = status;
        return result;
    }

    private static async Task<(long Revision, string? Query, string? Page, bool Subscriptions)> Input(Stream stream, CancellationToken token)
    {
        var buffer = new byte[16385];
        int length = 0, count;
        while (length < buffer.Length &&
            (count = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false)) > 0) length += count;
        if (length == buffer.Length) throw new JsonException();
        using var doc = JsonDocument.Parse(buffer.AsMemory(0, length));
        var body = doc.RootElement;
        if (body.ValueKind != JsonValueKind.Object) throw new JsonException();
        var fields = new HashSet<string>();
        foreach (var property in body.EnumerateObject())
            if (property.Name is not ("ExpectedRevision" or "Query" or "PageToken" or "ResolveSaved" or "Subscriptions")
                || !fields.Add(property.Name)) throw new JsonException();
        if (!body.TryGetProperty("ExpectedRevision", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out var revision) || revision < 0) throw new JsonException();
        if (body.TryGetProperty("ResolveSaved", out var resolve) && resolve.ValueKind == JsonValueKind.True && fields.Count == 2)
            return (revision, null, null, false);
        if (fields.Contains("ResolveSaved") || (body.TryGetProperty("PageToken", out var page) &&
            page.ValueKind != JsonValueKind.String)) throw new JsonException();
        var next = fields.Contains("PageToken") ? page.GetString() : null;
        if (body.TryGetProperty("Subscriptions", out var subscriptions))
        {
            if (subscriptions.ValueKind != JsonValueKind.True || fields.Contains("Query")) throw new JsonException();
            return (revision, null, next, true);
        }
        if (!body.TryGetProperty("Query", out var query) || query.ValueKind != JsonValueKind.String) throw new JsonException();
        return (revision, query.GetString(), next, false);
    }

    public async Task<object> Post(SearchPersonalChannels request)
    {
        var user = Principal();
        if (user == null) return Reply(new { ErrorCode = "AuthenticationRequired" }, 401);
        var owner = user.Id;
        object Error(string code) => Reply(new { OwnerUserId = owner, ErrorCode = code });
        try
        {
            var input = await Input(request.RequestStream, Request.CancellationToken).ConfigureAwait(false);
            var jobs = PersonalYouTubeJobs.Current;
            if (Principal() is not { } live || live.Id != owner) return Reply(new { ErrorCode = "AuthenticationRequired" }, 401);
            if (jobs?.Catalog == null || jobs.Remote == null || !Available(live)) return Error("Disabled");
            if (!Pending.TryAdd(owner, 0)) return Error("Busy");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Request.CancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var result = input.Subscriptions
                    ? await jobs.Catalog.SubscriptionsAsync(owner, input.Revision, input.Page, timeout.Token).ConfigureAwait(false)
                    : await jobs.Catalog.LookupAsync(owner, input.Revision, input.Query, input.Page, jobs.Remote,
                        timeout.Token).ConfigureAwait(false);
                if (Principal() is not { } current || current.Id != owner)
                    return Reply(new { ErrorCode = "AuthenticationRequired" }, 401);
                if (jobs != PersonalYouTubeJobs.Current || !Available(current)) return Error("Disabled");
                var profile = jobs.Catalog.SearchProfile(owner);
                if (profile.Revision != input.Revision) return Error("ProfileConflict");
                return Reply(new { OwnerUserId = owner, result.Items, result.NextPageToken, result.ErrorCode,
                    Quota = PersonalYouTubeQuotaView.From(profile, jobs.Catalog) });
            }
            finally { Pending.TryRemove(owner, out _); }
        }
        catch (JsonException) { return Reply(new { ErrorCode = "InvalidRequest" }, 400); }
        catch (ArgumentException) { return Reply(new { ErrorCode = "InvalidRequest" }, 400); }
        catch (InvalidOperationException) { return Error("ProfileConflict"); }
        catch (PersonalYouTubeJobFailure failure) { return Error(failure.Code); }
        // No provider message, URL, user text or key goes back to Emby or its logs.
        catch (Exception) { return Error("YouTubeUnavailable"); }
    }
}
