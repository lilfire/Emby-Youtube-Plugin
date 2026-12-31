using System.Globalization;
using System.Text.RegularExpressions;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    // Only the public TV player's version metadata is needed. No account or
    // video data goes to the page or script, and no downloaded code is run.
    private enum StampError { TvPageFailed, TvVersionMissing, TvScriptFailed, TvTimestampMissing }
    private sealed record TvStamp(int? Value, StampError? Error, DateTimeOffset RefreshAfter, DateTimeOffset Expires);
    private volatile TvStamp? _tvStamp;
    private readonly SemaphoreSlim _stampGate = new(1, 1);
    private static readonly Regex TvRevision = new(@"/s/player/([A-Za-z0-9_-]{1,64})/",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex TvTimestamp = new(@"\b(?:signatureTimestamp|sts)\b[""']?\s*:\s*([1-9][0-9]{7})\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    private async Task<string> PublicTvText(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com" + path);
        request.Headers.Add("User-Agent", TvAgent);
        // Deliberately bypass the authenticated Send helper. The same client
        // enforces the 4 MiB response limit and disables redirects and cookies.
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task<TvStamp> RefreshTvStamp(CancellationToken ct)
    {
        await _stampGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _now();
            if (_tvStamp is { } current && current.RefreshAfter > now) return current;
            var error = StampError.TvPageFailed;
            TvStamp Failed() => _tvStamp = new(null, error, now.AddMinutes(1), now);
            try
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromSeconds(5));
                var page = await PublicTvText("/tv", budget.Token).ConfigureAwait(false);
                error = StampError.TvVersionMissing;
                var revision = TvRevision.Match(page);
                if (!revision.Success) return Failed();
                error = StampError.TvScriptFailed;
                var script = await PublicTvText("/s/player/" + revision.Groups[1].Value
                    + "/tv-player-ias-tcl.vflset/tv-player-ias-tcl.js", budget.Token).ConfigureAwait(false);
                error = StampError.TvTimestampMissing;
                var match = TvTimestamp.Match(script);
                if (!match.Success) return Failed();
                var value = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                return _tvStamp = new(value, null, now.AddMinutes(15), now.AddHours(24));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or IOException or OperationCanceledException or RegexMatchTimeoutException or InvalidOperationException)
            {
                // Keep the existing metadata-only retry available during outages.
                return Failed();
            }
        }
        finally { _stampGate.Release(); }
    }
}
