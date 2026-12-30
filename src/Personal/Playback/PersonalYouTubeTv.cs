using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Services;
using System.Security.Cryptography;
using System.Text;
using Gate = Emby.YouTubePlugin.PersonalYouTubeItemListGate;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;
using Track = Emby.YouTubePlugin.PersonalYouTubeTvTrack;

namespace Emby.YouTubePlugin;

// Shared and personal channels use one TV player. No tools run on browse or PlaybackInfo.
// Only the authenticated player can start a resolver for a known catalog ID.
internal sealed class PersonalYouTubeTv : IDisposable
{
    private static readonly HttpClient Media = new(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false, MaxConnectionsPerServer = 8
    });
    private readonly HttpClient _client;
    private readonly string _directory, _downloader, _node;
    private readonly Dictionary<string, Session> _sessions = new();
    private readonly SemaphoreSlim _resolvers = new(2), _reads = new(8);
    private readonly Timer _expiry;
    private bool _disposed;

    private sealed record Streams(Track Video, Track Audio);
    private sealed record Session(Guid Owner, Guid? Generation, long Revision, string Item, string Video, string Principal)
    {
        internal readonly CancellationTokenSource Stopped = new();
        internal readonly SemaphoreSlim Loading = new(1);
        internal DateTime Idle = DateTime.UtcNow.AddMinutes(5);
        internal readonly DateTime End = DateTime.UtcNow.AddHours(5);
        internal Streams? Tracks;
    }

    internal static PersonalYouTubeTv? Create(string directory, PluginConfiguration options, HttpClient? fixture)
    {
        if (!options.PersonalYouTubeTvHls || !new[] { options.PersonalYouTubeDownloaderPath, options.PersonalYouTubeNodePath }
            .All(path => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && File.Exists(path))) return null;
        return new(directory, options, fixture ?? Media);
    }

    private PersonalYouTubeTv(string directory, PluginConfiguration options, HttpClient client)
    {
        _directory = directory;
        _downloader = options.PersonalYouTubeDownloaderPath;
        _node = options.PersonalYouTubeNodePath;
        _client = client;
        _expiry = new(_ => Expire(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private static Exception Missing() => new ResourceNotFoundException("Item not found.");
    private static string Principal(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static string Query(string token) => "?api_key=" + Uri.EscapeDataString(token);

    // Select the playback format by app. Device names can be set freely by
    // users. The player may fetch fragments without a client name, so bind
    // those requests to the original authenticated session in ReadAsync.
    internal static bool SupportsClient(string? client) =>
        YouTubeChannel.IsAndroidTvClient(client)
        || string.Equals(client, "Emby for LG", StringComparison.OrdinalIgnoreCase)
        || string.Equals(client, "Emby for webOS", StringComparison.OrdinalIgnoreCase)
        || string.Equals(client, "Emby for Fire TV", StringComparison.OrdinalIgnoreCase);

    internal static bool Supports(long? ticks, string? id) =>
        ticks is > 0 and <= 5 * TimeSpan.TicksPerHour && id is { Length: 11 }
        && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_');

    internal bool Supports(Remote.Node node) => node.Video != null
        && node.Video.ProviderIds.TryGetValue("YouTube", out var id) && Supports(node.Video.RunTimeTicks, id);

    internal static MediaSourceInfo Source(Remote.Node node) => Source(node.Id, node.Id, node.Name, node.Video!.RunTimeTicks);

    internal static MediaSourceInfo Source(string item, string source, string name, long? ticks) => new() {
        Id = source, Path = "/YouTubePlugin/AndroidTv/" + item + "/index.m3u8",
        Protocol = MediaProtocol.Http, Container = "m3u8", IsRemote = true,
        SupportsDirectPlay = false, SupportsDirectStream = true, SupportsTranscoding = false,
        Name = name, RunTimeTicks = ticks, Bitrate = 4500000,
        DefaultAudioStreamIndex = 1,
        // AndroidTv 2.5.14g calls String.replace on both display titles
        // while binding the selector, before requesting the HLS manifest.
        MediaStreams = new() {
            new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264", DisplayTitle = "H.264" },
            new MediaStream { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", DisplayTitle = "AAC", IsDefault = true }
        }
    };

    internal MediaSourceInfo Open(Remote.Tree tree, Remote.Node node, string id, User user, string token) =>
        Open(new Session(user.Id, tree.Identity.GenerationId, tree.Identity.Revision, node.Id,
            node.Video!.ProviderIds["YouTube"], Principal(token)), Source(node), id, token);

    internal MediaSourceInfo OpenShared(string item, string video, MediaSourceInfo source, string id, User user, string token) =>
        Open(new Session(user.Id, null, 0, item, video, Principal(token)), source, id, token);

    private MediaSourceInfo Open(Session session, MediaSourceInfo source, string id, string token)
    {
        lock (_sessions)
        {
            if (_disposed) throw Missing();
            var own = _sessions.Where(p => p.Value.Principal == session.Principal).ToArray();
            if (own.Length >= 8) Remove(own.OrderBy(p => p.Value.Idle).First().Key);
            if (_sessions.Count >= 64) throw Missing();
            _sessions.Add(id, session);
        }
        source.DirectStreamUrl = "/YouTubePlugin/AndroidTv/" + id + "/index.m3u8" + Query(token);
        return source;
    }

    private void Remove(string id)
    {
        if (_sessions.Remove(id, out var session)) session.Stopped.Cancel();
    }

    private void Expire()
    {
        lock (_sessions)
            foreach (var (id, s) in _sessions.ToArray())
                if (_disposed || s.Idle <= DateTime.UtcNow || s.End <= DateTime.UtcNow) Remove(id);
    }

    internal void Stop(string id, Guid owner, string? token)
    {
        lock (_sessions)
            if (token != null && _sessions.TryGetValue(id, out var s) && s.Owner == owner && s.Principal == Principal(token))
                Remove(id);
    }

    private static bool CurrentProfile(Remote remote, Session s, User user) =>
        remote.Root is { } root && remote.For(user.Id) is { } tree
        && s.Generation == tree.Identity.GenerationId && s.Revision == tree.Identity.Revision
        && tree.Items.TryGetValue(s.Item, out var current) && current.Video?.ProviderIds["YouTube"] == s.Video
        && remote.Allowed(tree, user, root);

    // Virtual videos have no library row. Emby can accept their position and
    // pause reports without ever setting NowPlayingItem unless Item is present.
    // Never send personal catalog metadata to other session observers.
    internal void PopulateReport(Remote remote, MediaBrowser.Model.Session.PlaybackProgressInfo report,
        User user, string token)
    {
        if (!Remote.Virtual(report.ItemId) || string.IsNullOrEmpty(report.PlaySessionId)) return;
        Session s;
        lock (_sessions)
        {
            if (!_sessions.TryGetValue(report.PlaySessionId, out var match) || match.Generation == null
                || match.Item != report.ItemId || match.Owner != user.Id || match.Principal != Principal(token)
                || match.Idle <= DateTime.UtcNow || match.End <= DateTime.UtcNow) return;
            s = match;
        }
        if (!CurrentProfile(remote, s, user) || s.Stopped.IsCancellationRequested) throw Missing();
        report.Item = new BaseItemDto { Id = s.Item, Name = "YouTube", Type = "Video", MediaType = "Video" };
    }

    public void Dispose()
    {
        _expiry.Dispose();
        lock (_sessions) _disposed = true;
        Expire();
    }

    private static Uri Address(string line)
    {
        var url = new Uri(line, UriKind.Absolute);
        if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo != "" || url.Fragment != ""
            || !url.IdnHost.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase)
            || url.AbsolutePath != "/videoplayback") throw new InvalidDataException();
        return url;
    }

    private async Task<Streams> Resolve(Session session, Func<bool> allowed, CancellationToken token)
    {
        await session.Loading.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (session.Tracks != null) return session.Tracks;
            await _resolvers.WaitAsync(token).ConfigureAwait(false);
            try
            {
                void Check() { if (!allowed()) throw Missing(); }
                Check();
                var result = await PersonalYouTubeToolProcess.RunAsync(_directory, _downloader, new[] {
                    "--ignore-config", "--no-playlist", "--no-cache-dir", "--no-progress", "--simulate",
                    "--socket-timeout", "8", "--retries", "0", "--extractor-retries", "0",
                    "--js-runtimes", "node:" + _node, "-f",
                    "bv[protocol=https][ext=mp4][vcodec^=avc1][height<=720]+ba[protocol=https][ext=m4a][acodec^=mp4a]",
                    "--get-url", "https://www.youtube.com/watch?v=" + session.Video
                }, TimeSpan.FromSeconds(18), Check, token).ConfigureAwait(false);
                var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (result.ExitCode != 0 || lines.Length != 2) throw Missing();
                var video = Address(lines[0]);
                var audio = Address(lines[1]);
                Check();
                var tracks = await Task.WhenAll(Track.Load(_client, video, true, token),
                    Track.Load(_client, audio, false, token)).ConfigureAwait(false);
                if (Math.Abs(tracks[0].Duration - tracks[1].Duration) > 2) throw Missing();
                return session.Tracks = new(tracks[0], tracks[1]);
            }
            finally { _resolvers.Release(); }
        }
        finally { session.Loading.Release(); }
    }

    private static string Master(Streams streams, string query) =>
        "#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"audio\",NAME=\"Audio\",DEFAULT=YES,AUTOSELECT=YES,URI=\"a.m3u8"
        + query + "\"\n#EXT-X-STREAM-INF:BANDWIDTH=" + (streams.Video.Peak + streams.Audio.Peak)
        + ",CODECS=\"" + streams.Video.Codec + "," + streams.Audio.Codec + "\",AUDIO=\"audio\"\nv.m3u8" + query + "\n";

    internal async Task<object> ReadAsync(Remote remote, GetPersonalYouTubeTv input, User? user, string? token,
        IRequest request, IHttpResultFactory results)
    {
        if (user == null || string.IsNullOrEmpty(token)
            || !Gate.RequestMatchesPrincipal(request, user.Id, user.InternalId, token)) throw Missing();
        Session s;
        lock (_sessions)
        {
            if (!_sessions.TryGetValue(input.Playback, out var match) || match.Owner != user.Id || match.Principal != Principal(token)
                || match.Idle <= DateTime.UtcNow || match.End <= DateTime.UtcNow) throw Missing();
            s = match;
            s.Idle = DateTime.UtcNow.AddMinutes(5);
        }
        bool Allowed()
        {
            if (s.Stopped.IsCancellationRequested || !Gate.UserTokenActive(token, user.InternalId)) return false;
            // Only a server-created shared session can omit a profile generation.
            // A removed personal item must never fall through to a library lookup.
            if (s.Generation == null) return remote.SharedAllowed(s.Item, s.Video, user);
            return CurrentProfile(remote, s, user);
        }
        if (!Allowed() || s.Tracks == null && input.Part != "index.m3u8") throw Missing();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(s.Stopped.Token, request.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(input.Part == "index.m3u8" ? 25 : 12));
        try
        {
            var streams = await Resolve(s, Allowed, deadline.Token).ConfigureAwait(false);
            var query = Query(token);
            var part = input.Part;
            var mime = "application/vnd.apple.mpegurl";
            byte[] body;
            if (part == "index.m3u8") body = Encoding.UTF8.GetBytes(Master(streams, query));
            else if (part == "v.m3u8" || part == "a.m3u8")
                body = Encoding.UTF8.GetBytes((part[0] == 'v' ? streams.Video : streams.Audio).Playlist(part[..1], query));
            else
            {
                if (!part.StartsWith("v-", StringComparison.Ordinal) && !part.StartsWith("a-", StringComparison.Ordinal)) throw Missing();
                var video = part[0] == 'v';
                mime = video ? "video/mp4" : "audio/mp4";
                await _reads.WaitAsync(deadline.Token).ConfigureAwait(false);
                try
                {
                    if (!Allowed()) throw Missing();
                    body = await (video ? streams.Video : streams.Audio).Read(_client, part[2..], deadline.Token).ConfigureAwait(false);
                }
                finally { _reads.Release(); }
            }
            if (!Allowed()) throw Missing();
            // Do not hold the owner's mutation lease while a slow client reads.
            // Stop is immediate. Throttle profile and token database reads within
            // a single fragment, including after a stalled connection resumes.
            var verified = Environment.TickCount64;
            bool Current()
            {
                if (request.CancellationToken.IsCancellationRequested || s.Stopped.IsCancellationRequested) return false;
                var now = Environment.TickCount64;
                if (now - verified < 200) return true;
                if (!Allowed()) return false;
                verified = now;
                return true;
            }
            Stream stream = new PersonalYouTubeAssetSourceGate.GuardedStream(new MemoryStream(body, false), Current);
            var result = results.GetResult(request, stream, mime, new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
            Gate.RegisterWriter(result, user.Id, Allowed, revocableBody: true);
            return result;
        }
        // Signed upstream URLs, process diagnostics and credentials must never
        // reach a client or the Emby exception log.
        catch (Exception) { throw Missing(); }
    }
}
