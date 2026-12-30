using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Serialization;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeSyncGate
{
    private static long _readyChecks, _readyAllowed;
    private static string _readyFailure = "";
    // These messages identify native jobs, not library items. Validate the
    // owner and all sources before exposing names, paths, targets or progress.
    // A generic JSON Id filter would confuse job IDs with library IDs.
    internal static bool? EventAllowed(string name, string json, User? recipient, string? device = null)
    {
        if (name == "SyncItemsReady")
        {
            Interlocked.Increment(ref _readyChecks);
            if (json != "\"\"") { Volatile.Write(ref _readyFailure, "Payload"); return false; }
            return ReadyEventAllowed(recipient, device);
        }
        var model = name switch {
            "SyncJobCreated" => "Emby.Server.Sync.Model.SyncJobCreationResult",
            "SyncJobUpdated" or "SyncJobCancelled" => "MediaBrowser.Model.Sync.SyncJob",
            "SyncJobItemReady" or "SyncJobItemCancelled" => "Emby.Server.Sync.Model.SyncJobItem",
            _ => null
        };
        if (model == null) return null;
        if (recipient == null || recipient.Policy.IsDisabled || !Installed()) return false;
        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(model)).Single(t => t != null)!;
            var value = Plugin.ResolveService<IJsonSerializer>()!.DeserializeFromString(json, type);
            bool Item(object item, object? job)
            {
                var source = Number(Get(item, "ItemId"));
                if (source <= 0 || !ReferenceAllowed(source.ToString(System.Globalization.CultureInfo.InvariantCulture), recipient)) return false;
                var jobId = Number(Get(item, "JobId"));
                if (job != null) return jobId == Number(Get(job, "Id")) && JobAllowed(job, recipient);
                if (Job(jobId) is object parent) return JobAllowed(parent, recipient);
                var proof = _ledger!.Find(Number(Get(item, "Id")))?.Identity;
                return proof != null && proof.JobId == jobId && proof.SourceId == source && IdentityAllowed(proof, recipient);
            }
            if (name == "SyncJobCreated")
            {
                var job = Get(value, "Job");
                return job != null && JobAllowed(job, recipient)
                    && ((Get(value, "JobItems") as Array)?.Cast<object>() ?? Array.Empty<object>()).All(item => Item(item, job));
            }
            if (name is "SyncJobUpdated" or "SyncJobCancelled") return value != null && JobAllowed(value, recipient);
            return value != null && Item(value, null);
        }
        catch { return false; }
    }
    private static bool ReadyEventAllowed(User? recipient, string? device)
    {
        if (recipient == null || recipient.Policy.IsDisabled || string.IsNullOrEmpty(device) || !Installed())
        { Volatile.Write(ref _readyFailure, "Receiver"); return false; }
        var phase = "Target";
        try
        {
            CheckTarget(device, recipient);
            var target = Bypass(() => (long)Manager.GetType().GetMethod("GetInternalTargetId",
                All, null, new[] { typeof(string), typeof(bool), typeof(CancellationToken) }, null)!
                .Invoke(Manager, new object[] { device, false, CancellationToken.None })!);
            if (target <= 0) { Volatile.Write(ref _readyFailure, "UnknownTarget"); return false; }
            phase = "Query";
            var query = Activator.CreateInstance(NativeType("Emby.Server.Sync.Model.SyncJobItemQuery"))!;
            Set(query, "InternalTargetIds", new[] { target });
            var statuses = query.GetType().GetProperty("Statuses")!.PropertyType.GetElementType()!;
            var ready = Array.CreateInstance(statuses, 2);
            ready.SetValue(Enum.Parse(statuses, "ReadyToTransfer"), 0); ready.SetValue(Enum.Parse(statuses, "Transferring"), 1);
            Set(query, "Statuses", ready); Set(query, "AddMetadata", false); Set(query, "EnableTotalRecordCount", false);
            var repository = Manager.GetType().GetField("SyncRepository", All)!.GetValue(Manager)!;
            var items = Items(Bypass(() => repository.GetType().GetMethod("GetJobItems", new[] { query.GetType(), typeof(CancellationToken) })!
                .Invoke(repository, new[] { query, CancellationToken.None })));
            // An empty notification is still observable activity. Require an
            // actual currently ready job belonging to this receiver/target.
            var allowed = items.Any(item => Job(Number(Get(item, "JobId"))) is object job && JobAllowed(job, recipient)
                && (!Private(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture))
                    || _ledger!.Find(Number(Get(item, "Id"))) is { State: "Ready" } entry
                        && entry.Identity.Target == device && IdentityAllowed(entry.Identity, recipient)));
            if (allowed) Interlocked.Increment(ref _readyAllowed);
            Volatile.Write(ref _readyFailure, allowed ? "" : items.Length == 0 ? "NoReadyItems" : "JobProof");
            return allowed;
        }
        catch (Exception error) { Volatile.Write(ref _readyFailure, phase + ":" + error.GetBaseException().GetType().Name); return false; }
    }
    private static void AfterReadyTargets(CancellationToken __0, ref List<string> __result)
    {
        if (!Installed()) { __result = new(); return; }
        var targets = new HashSet<string>(__result, StringComparer.Ordinal);
        // The native global device enumeration may omit private owner targets.
        // Add only currently ready, provenance-bound app jobs; the real native
        // scheduled producer still sends through the recipient/transport gate.
        foreach (var entry in _ledger!.Read().Where(entry => entry.State == "Ready"))
        {
            __0.ThrowIfCancellationRequested();
            if (IdentityAllowed(entry.Identity) && JobItem(entry.Identity.JobItemId) is object item
                && Get(item, "Status")?.ToString() is "ReadyToTransfer" or "Transferring"
                && Number(Get(item, "JobId")) == entry.Identity.JobId
                && Get(item, "TargetId") as string == entry.Identity.Target
                && Job(entry.Identity.JobId) is object job && JobAllowed(job, _users!.GetUserById(entry.Identity.Owner)))
                targets.Add(entry.Identity.Target);
        }
        __result = targets.ToList();
    }
}
