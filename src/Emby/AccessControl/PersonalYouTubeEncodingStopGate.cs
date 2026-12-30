using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    internal static bool IsStopEncoding(object dto)
        => dto.GetType().FullName == "Emby.Server.MediaEncoding.Api.Hls.StopEncodingProcess";

    internal static void VerifyStopEncodingContract()
    {
        var dto = Native("Emby.Server.MediaEncoding.Api.Hls.StopEncodingProcess");
        var method = Native("Emby.Server.MediaEncoding.Api.Hls.HlsSegmentService").GetMethod("Any", new[] { dto });
        if (dto.GetProperty("DeviceId")?.PropertyType != typeof(string)
            || dto.GetProperty("PlaySessionId")?.PropertyType != typeof(string)
            || method?.ReturnType != typeof(Task)
            || Hash(method) != "F8999A7B24999445BE24C2941235F75116ECF5DECAA85250BC5744B9B367C0BD") throw Missing();
    }

    internal static bool BeforeStopEncoding(object dto, IRequest request, ref Task<object> result)
    {
        try
        {
            if (!Snapshot().Installed) throw Missing();
            var device = Get(dto, "DeviceId") as string ?? "";
            var consumer = Consumer(dto, request);
            // Native empty selectors can stop unrelated jobs. Private encoders
            // must always be addressed by an exact device/consumer pair.
            if (string.IsNullOrEmpty(device) || string.IsNullOrEmpty(consumer)) throw Missing();
            // RemoveActiveStream touches the segmented session by consumer
            // before it considers DeviceId. A forged device must not hide a
            // protected consumer from this check.
            var selected = Leases.Values.Where(lease => lease.Consumer == consumer).ToArray();
            if (selected.Length == 0) return true;
            var auth = _authorization!.GetAuthorizationInfo(request);
            var user = auth.User ?? throw Missing();
            if (!PersonalYouTubeItemListGate.RequestMatchesPrincipal(request, user.Id, user.InternalId, auth.Token)) throw Missing();
            var credential = new Credential(user, auth.Token, _sessionContext!.GetSession(request));
            if (!credential.Current() || credential.DeviceId != device) throw Missing();
            var owned = selected.Where(lease => lease.Credential.Same(credential) && lease.Current()).ToArray();
            if (owned.Length == 0) throw Missing();
            // Close only the captured owned leases. Do not forward a broad
            // native selector that could also match another native job.
            result = StopOwnedEncoding(owned, credential, request.CancellationToken);
            return false;
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _denied);
            PersonalYouTubeItemListGate.DiscardPrivateResult(null, request.Response);
            result = Task.FromException<object>(Missing());
            return false;
        }
    }

    private static async Task<object> StopOwnedEncoding(LiveLease[] leases, Credential credential, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        foreach (var lease in leases)
            if (!credential.Current() || !lease.Credential.Same(credential) || !lease.Current()) throw Missing();
        await Task.WhenAll(leases.Select(BeginCloseLease))
            .WaitAsync(PersonalYouTubeTransferLease.MaximumWait, cancel).ConfigureAwait(false);
        return null!;
    }
}
