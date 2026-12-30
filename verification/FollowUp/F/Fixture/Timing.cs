using System.Collections.Concurrent;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Security;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpF/Timing", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class Timing : IReturn<object>
{
    public string Action { get; set; } = "";
    public string Channel { get; set; } = "";
    public string OwnerUserId { get; set; } = "";
}

public sealed partial class FixtureService
{
    public object Post(Timing request)
    {
        var marker = Path.Combine(_paths.DataPath, "followup-e.fixture");
        if (!File.Exists(marker) || File.ReadAllText(marker) != "isolated-e" || RefreshJobs == null)
            throw new InvalidOperationException("Isolated test required.");
        if (request.Action == "Age")
        {
            var owner = _users.GetUserById(request.OwnerUserId);
            if (owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator)
                throw new InvalidOperationException("Synthetic user required.");
            var repository = (IAuthenticationRepository)Production("Plugin").GetMethod("ResolveService", Any)!
                .MakeGenericMethod(typeof(IAuthenticationRepository)).Invoke(null, new object?[] { null })!;
            var query = new AuthenticationInfoQuery { UserId = owner.InternalId, IsActive = true };
            var token = repository.Get(query).Items.Single();
            token.DateCreated = DateTimeOffset.UtcNow.AddDays(-31);
            repository.Update(token);
            return new { Aged = repository.Get(query).Items.Single().DateCreated < DateTimeOffset.UtcNow.AddDays(-30) };
        }
        return DRefreshCatalog.Control(request.Action, request.Channel);
    }
}

internal sealed partial class DRefreshCatalog
{
    private sealed class Pause
    {
        internal readonly ManualResetEventSlim Release = new(false);
        internal volatile bool Reached;
        internal volatile bool Cancelled;
    }
    private static readonly ConcurrentDictionary<string, Pause> Pauses = new();
    internal static object Control(string action, string channel)
    {
        if (action == "Arm") Pauses[channel] = new();
        var pause = Pauses[channel];
        if (action == "Release") pause.Release.Set();
        return new { pause.Reached, pause.Cancelled };
    }
    static partial void BeforeResponse(string channel, CancellationToken cancellationToken)
    {
        if (!Pauses.TryGetValue(channel, out var pause)) return;
        using var registration = cancellationToken.Register(() => pause.Cancelled = true);
        pause.Reached = true;
        if (!pause.Release.Wait(TimeSpan.FromSeconds(45))) throw new TimeoutException();
    }
}
