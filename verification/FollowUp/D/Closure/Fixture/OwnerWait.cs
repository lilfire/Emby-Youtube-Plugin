using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/OwnerWait", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class DOwnerWaitRequest : IReturn<object>
{
    public string OwnerUserId { get; set; } = "";
    public bool Release { get; set; }
}

public sealed partial class FixtureService
{
    private static readonly object OwnerWaitGate = new();
    private static TaskCompletionSource<bool>? OwnerWaitRelease;
    private static Task? OwnerWaitTask;
    private static Guid OwnerWaitSubject;
    // Explicit queue-contention adapter. This holds the real production gate;
    // it is not evidence of a stalled native writer or TCP body backpressure.
    public object Get(DOwnerWaitRequest request)
    {
        lock (OwnerWaitGate)
        {
            var state = Production("PersonalYouTubeTransferLease").GetMethod("Snapshot", Any)!
                .Invoke(null, new object[] { Personal, OwnerWaitSubject });
            return new { Held = Get(state, "Held"), Waiting = Get(state, "Waiting"),
                MaximumWaitSeconds = ((TimeSpan)Production("PersonalYouTubeTransferLease").GetField("MaximumWait", Any)!.GetValue(null)!).TotalSeconds,
                AdapterCompleted = OwnerWaitTask?.IsCompleted ?? true };
        }
    }
    public async Task<object> Post(DOwnerWaitRequest request)
    {
        Task? wait = null;
        lock (OwnerWaitGate)
        {
            if (request.Release) { OwnerWaitRelease?.TrySetResult(true); wait = OwnerWaitTask; }
            else
            {
                var owner = _users.GetUserById(request.OwnerUserId);
                if (owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator
                    || !File.Exists(Path.Combine(_paths.DataPath, "followup-b-software-only.fixture")))
                    throw new ArgumentException("Owned synthetic A only.");
                if (OwnerWaitTask != null && !OwnerWaitTask.IsCompleted) throw new InvalidOperationException("Adapter already holding gate.");
                var lease = (IDisposable)Production("PersonalYouTubeTransferLease").GetMethod("Enter", Any)!
                    .Invoke(null, new object[] { Personal, owner.Id })!;
                OwnerWaitSubject = owner.Id;
                OwnerWaitRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = OwnerWaitRelease;
                OwnerWaitTask = Task.Run(async () => {
                    using (lease) await Task.WhenAny(release.Task, Task.Delay(TimeSpan.FromSeconds(70))).ConfigureAwait(false);
                });
            }
        }
        if (wait != null) await wait.ConfigureAwait(false);
        return Get(request);
    }
}
