using System.Net;
using System.Text.Json;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    // Only emit known protocol outcomes. Never log exceptions, request/response
    // text, user or media identifiers, timing parameters, or signed URLs.
    private enum ReportStep { Profile, SavePosition, Authorize, Player, TvMetadata, HistoryPlayer, Browse, BasicBrowse, PlaybackUrl, WatchtimeUrl, Playback, Watchtime, Confirm, MarkPlayed, RemoveHistory }
    private sealed class ReportTrace
    {
        private ReportStep _step = ReportStep.Profile;
        private HttpStatusCode? _http;
        private string? _reason;
        internal bool InvalidBrowseArgument => _step == ReportStep.Browse
            && _http == HttpStatusCode.BadRequest && _reason == "InvalidArgument";

        internal void Begin(ReportStep step)
        {
            _step = step;
            _http = null;
            _reason = null;
        }

        internal void Response(HttpStatusCode status) => _http = status;

        internal InvalidDataException Reject(string reason)
        {
            _reason = reason;
            return new InvalidDataException();
        }

        internal void PlayerStatus(string? status, JsonElement playability, StampError? stampError)
        {
            _reason = status switch
            {
                "LOGIN_REQUIRED" => "LoginRequired",
                "UNPLAYABLE" when NeedsReload(playability) => stampError?.ToString() ?? "ReloadRequired",
                "UNPLAYABLE" => "Unplayable",
                "ERROR" => "PlayerError",
                "LIVE_STREAM_OFFLINE" => "LiveOffline",
                "CONTENT_CHECK_REQUIRED" => "ContentCheckRequired",
                "AGE_CHECK_REQUIRED" => "AgeCheckRequired",
                null => "MissingPlayability",
                _ => "PlayerRefused"
            };
        }

        internal void HttpFailure(JsonElement body)
        {
            var error = Field(body, "error");
            var errors = Field(error, "errors");
            var reason = errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                ? Text(errors[0], "reason") : null;
            _reason = reason switch
            {
                "insufficientPermissions" => "InsufficientPermissions",
                "accessNotConfigured" => "AccessNotConfigured",
                "quotaExceeded" or "dailyLimitExceeded" => "Quota",
                "authError" => "AuthError",
                _ => Text(error, "status") switch
                {
                    "PERMISSION_DENIED" => "PermissionDenied",
                    "INVALID_ARGUMENT" => "InvalidArgument",
                    "UNAUTHENTICATED" => "Unauthenticated",
                    "RESOURCE_EXHAUSTED" => "ResourceExhausted",
                    "FAILED_PRECONDITION" => "FailedPrecondition",
                    _ => "HttpRejected"
                }
            };
        }

        internal string Result(Exception? failure, bool lookup = false, string? outcome = null)
        {
            var reason = _reason ?? outcome ?? (failure switch
            {
                null => "Accepted",
                OperationCanceledException => "TimedOutOrCancelled",
                HttpRequestException { InnerException: System.Net.Sockets.SocketException } => "ConnectionFailed",
                HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException } => "TlsFailed",
                HttpRequestException => "TransportFailed",
                InvalidDataException when _http != null && (int)_http >= 300 => "HttpRejected",
                JsonException => "InvalidJson",
                InvalidOperationException => "InvalidState",
                PersonalYouTubeJobFailure => "AuthorizationFailed",
                IOException => "IoFailed",
                _ => "Failed"
            });
            var http = _http.HasValue ? ((int)_http.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
            var operation = lookup ? "lookup" : "report";
            return $"[YT] History {operation} step={_step} http={http} result={reason}";
        }
    }

    internal Action<string> ReportLog { private get; init; } = PluginLog.Write;
    internal Action<string> LookupLog { private get; init; } = PluginLog.Write;

    private void LogLookup(ReportTrace trace, string? outcome, Exception? error = null)
    {
        try { LookupLog(trace.Result(error, true, outcome)); }
        catch (Exception) { /* Diagnostics must not change the detail response. */ }
    }

    private void LogReport(Playback session, ReportTrace trace, Exception? failure)
    {
        var message = trace.Result(failure);
        // A long video can produce hundreds of intervals. Log the first
        // outcome per playback and subsequent changes, including recovery.
        if (session.LastDiagnostic == message) return;
        session.LastDiagnostic = message;
        try { ReportLog(message); }
        catch (Exception) { /* Logging must not change the outcome of playback. */ }
    }
}
