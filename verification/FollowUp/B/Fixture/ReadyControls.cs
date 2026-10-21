using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpB/EmitReady", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class EmitReadyRequest : IReturn<object>
{
    public string DeviceId { get; set; } = "";
}
[Route("/FollowUpB/ReadyProbe", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class ReadyProbeRequest : IReturn<object> { public string DeviceId { get; set; } = ""; }
public sealed partial class FixtureService
{
    public object Get(ReadyProbeRequest request)
    {
        if (!request.DeviceId.StartsWith("followup-b-", StringComparison.Ordinal)) throw new ArgumentException("Synthetic device required.");
        var session = _sessions.Sessions.Single(s => s.DeviceId == request.DeviceId);
        var user = _users.GetUserById(session.UserInternalId);
        if (user?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) != true) throw new ArgumentException("Synthetic user required.");
        var gate = Production("PersonalYouTubeSyncGate");
        var allowed = gate.GetMethod("EventAllowed", Any)!.Invoke(null, new object[] { "SyncItemsReady", "\"\"", user, request.DeviceId });
        var type = Native("Emby.Server.Sync.SyncManager"); var manager = type.GetField("Current", Any)!.GetValue(null)!;
        var targets = (List<string>)type.GetMethod("GetTargetsWithReadySyncItems", Any)!.Invoke(manager, new object[] { CancellationToken.None })!;
        return new { Allowed = allowed, NativeProducerIncludesDevice = targets.Contains(request.DeviceId), Gate = gate.GetMethod("Snapshot", Any)!.Invoke(null, null) };
    }
    public async Task<object> Post(EmitReadyRequest request)
    {
        if (!request.DeviceId.StartsWith("followup-b-", StringComparison.Ordinal)
            || !_sessions.Sessions.Any(session => session.DeviceId == request.DeviceId
                && _users.GetUserById(session.UserInternalId)?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) == true))
            throw new ArgumentException("Actual synthetic recipient required.");
        // Same native device-send method and empty string used by the real
        // DownloadNotificationScheduledTask, including its owned call bridge.
        await _sessions.SendMessageToUserDeviceSessions(request.DeviceId, "SyncItemsReady", "", CancellationToken.None);
        return new { Submitted = true };
    }
}
