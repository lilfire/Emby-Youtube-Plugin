using System.Net.Http;
using System.Xml;
using System.Xml.Linq;

namespace Emby.YouTubePlugin;

// RSS is a hint, never a source of catalog entries, credentials or permissions.
// Keep feed history in memory only. A restart seeds a new baseline and regular
// Emby scans still reconcile missed notifications and deletions.
internal sealed class YouTubeUploadWatcher
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 512 * 1024 };
    private readonly Dictionary<string, HashSet<string>> _seen = new(StringComparer.Ordinal);
    private int _offset;

    internal async Task PollAsync(PluginConfiguration config, CancellationToken token)
    {
        var shared = YouTubeChannel.PublicFeeds(config);
        var jobs = PersonalYouTubeJobs.Current;
        var subscriptions = jobs?.Remote?.Subscriptions().ToArray() ?? Array.Empty<PersonalYouTubeRemote.Tree>();
        var sources = shared.Concat(subscriptions.SelectMany(t => t.Identity.Channels))
            .Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        foreach (var id in _seen.Keys.Except(sources, StringComparer.Ordinal).ToArray()) _seen.Remove(id);
        if (sources.Length == 0) return;

        var changed = new HashSet<string>(StringComparer.Ordinal);
        // Bound each interval even if hundreds of users subscribe.
        foreach (var id in sources.Skip(_offset % sources.Length).Concat(sources).Take(Math.Min(64, sources.Length)))
        {
            token.ThrowIfCancellationRequested();
            _offset = (_offset + 1) % sources.Length;
            try
            {
                var filter = id.StartsWith("UC", StringComparison.Ordinal) ? "channel_id" : "playlist_id";
                var bytes = await Client.GetByteArrayAsync("https://www.youtube.com/feeds/videos.xml?"
                    + filter + "=" + Uri.EscapeDataString(id), token).ConfigureAwait(false);
                var ids = ReadFeed(bytes);
                if (_seen.TryGetValue(id, out var prior))
                {
                    if (ids.Any(video => !prior.Contains(video))) changed.Add(id);
                    // Remember entries that temporarily disappear or reorder.
                    _seen[id] = ids.Concat(prior).Distinct(StringComparer.Ordinal).Take(128).ToHashSet(StringComparer.Ordinal);
                }
                else _seen[id] = ids;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or XmlException)
            { /* Keep the previous baseline. Never log a private subscription. */ }
        }
        if (changed.Count == 0) return;
        foreach (var tree in subscriptions)
        {
            var updates = tree.Identity.Channels.Where(changed.Contains).ToHashSet(StringComparer.Ordinal);
            if (updates.Count > 0) jobs!.NotifyUpload(tree, updates);
        }
        foreach (var id in changed.Where(shared.Contains))
            await ChannelRefreshInvoker.RefreshSourceAsync(id, token).ConfigureAwait(false);
    }

    internal static HashSet<string> ReadFeed(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512 * 1024
        });
        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace yt = "http://www.youtube.com/xml/schemas/2015";
        var root = XElement.Load(reader);
        if (root.Name != atom + "feed") throw new XmlException("Invalid Atom feed.");
        return root.Elements(atom + "entry").Select(entry => entry.Element(yt + "videoId")?.Value ?? "")
            .Where(id => id.Length == 11 && id.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                or >= '0' and <= '9' or '_' or '-')).Take(128).ToHashSet(StringComparer.Ordinal);
    }
}
