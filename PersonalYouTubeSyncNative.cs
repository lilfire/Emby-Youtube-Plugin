using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dlna;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeSyncGate
{
    private sealed class Work : IDisposable
    {
        internal readonly object NativeItem;
        internal readonly PersonalYouTubeSyncLedger.Identity Identity;
        internal readonly CancellationTokenSource Cancellation;
        internal readonly Work? Previous;
        internal PersonalYouTubeSyncInput? Input;
        internal MediaBrowser.Model.Dto.MediaSourceInfo? FrozenMedia;
        internal Task? Task;
        internal Work(object nativeItem, PersonalYouTubeSyncLedger.Identity identity, CancellationToken token)
        { NativeItem = nativeItem; Identity = identity; Cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); Previous = WorkScope.Value; }
        public void Dispose() { Input?.Dispose(); Cancellation.Dispose(); }
    }
    private static void AfterExpansion(User __4, ref long[] __result)
    {
        if (Internal.Value > 0 || __result == null) return;
        if (!Installed()) { __result = Array.Empty<long>(); return; }
        __result = __result.Where(id => ReferenceAllowed(id.ToString(System.Globalization.CultureInfo.InvariantCulture), __4)).ToArray();
    }
    private static void BeforeSaveJob(object __0)
    {
        if (Internal.Value > 0) return;
        if (!Installed()) throw Missing();
        var request = CurrentRequest;
        if (request == null && !JobReferences(__0).Any(Private)) return;
        if (!JobAllowed(__0, request?.User, request == null)) throw Missing();
        if (JobReferences(__0).Any(Private)) CheckTarget(Get(__0, "TargetId") as string, _users!.GetUserById(Number(Get(__0, "UserId")))!, true);
    }
    private static void BeforeSaveItem(object __0)
    {
        Interlocked.Increment(ref _nativeWrites);
        Volatile.Write(ref _lastWriteStatus, Get(__0, "Status")?.ToString() ?? "null");
        if (Internal.Value > 0) { Interlocked.Increment(ref _bypassedWrites); return; }
        if (!Installed()) throw Missing();
        var sourceId = Number(Get(__0, "ItemId"));
        if (!Private(sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture))) return;
        var job = Job(Number(Get(__0, "JobId"))) ?? throw Missing();
        var request = CurrentRequest;
        if (!JobAllowed(job, request?.User, request == null)) throw Missing();
        var owner = _users!.GetUserById(Number(Get(job, "UserId"))) ?? throw Missing();
        if (!ReferenceAllowed(sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture), owner)) throw Missing();
        CheckTarget(Get(job, "TargetId") as string, owner, true);
        if (Get(__0, "Status")?.ToString() != "ReadyToTransfer") return;
        var id = Number(Get(__0, "Id")); var entry = _ledger!.Find(id) ?? throw Missing();
        if (!IdentityAllowed(entry.Identity, owner)) throw Missing();
        var path = Get(__0, "OutputPath") as string;
        if (string.IsNullOrEmpty(path)) throw Missing();
        var original = string.Equals(Path.GetFullPath(path), entry.Identity.SourcePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (!original && (!Workers.TryGetValue(id, out var work) || work.Input == null)) throw Missing();
        if (entry.State == "Preparing")
        {
            var outputs = new List<(string Path, bool Original)> { (path, original) };
            if (OperatingSystem.IsWindows() && Workers.TryGetValue(id, out var inputWork) && inputWork.Input != null)
                outputs.Add((inputWork.Input.NativePath, false));
            if (Get(__0, "AdditionalFiles") is Array additional)
                foreach (var file in additional.Cast<object>())
                    if (Get(file, "Path") is string additionalPath) outputs.Add((additionalPath, false));
            _ledger.Attest(id, outputs); Interlocked.Increment(ref _attested);
        }
        else if (entry.State != "Ready") throw Missing();
        // Do not persist a temporary Windows path or Linux descriptor in the
        // native metadata. The output is separate and its bytes are attested.
        if (Get(__0, "MediaSource") is object media && Workers.TryGetValue(id, out var active) && active.Input != null)
        {
            if (Get(media, "Path") as string == active.Input.NativePath) Set(media, "Path", entry.Identity.SourcePath);
        }
    }
    private static bool BeforeProcess(object __instance, object __0, ref CancellationToken __3, ref Task __result, out Work? __state)
    {
        __state = null;
        if (Internal.Value > 0) return true;
        try
        {
            if (!Installed()) throw Missing();
            var sourceId = Number(Get(__0, "ItemId"));
            if (!Private(sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture))) return true;
            var job = Job(Number(Get(__0, "JobId"))) ?? throw Missing();
            if (!JobAllowed(job, null, true)) throw Missing();
            var binding = _bindings!.Find(sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture)) ?? throw Missing();
            var proof = _originals!.Find(sourceId) ?? throw Missing();
            var profile = string.Join("|", new[] { "Quality", "Profile", "Bitrate", "Container", "VideoCodec", "AudioCodec" }
                .Select(field => Convert.ToString(Get(job, field), System.Globalization.CultureInfo.InvariantCulture) ?? ""));
            var identity = new PersonalYouTubeSyncLedger.Identity(binding.OwnerUserId, binding.CollectionId, binding.GenerationId,
                sourceId, binding.ItemId, Number(Get(__0, "JobId")), Number(Get(__0, "Id")), Get(__0, "TargetId") as string ?? "",
                profile, proof.Path, proof.Length, proof.Sha256);
            if (!IdentityAllowed(identity)) throw Missing();
            var temporary = __instance.GetType().GetMethods(All).Single(method => method.Name == "GetTemporaryPath"
                && method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == __0.GetType())
                .Invoke(__instance, new[] { __0 }) as string ?? throw Missing();
            var expected = _ledger!.Begin(identity);
            if (Path.GetFullPath(temporary) != expected.Directory) throw Missing();
            var work = new Work(__0, identity, __3);
            if (!Workers.TryAdd(identity.JobItemId, work)) { work.Dispose(); throw Missing(); }
            WorkScope.Value = work; __state = work; __3 = work.Cancellation.Token;
            Interlocked.Increment(ref _prepared);
            return true;
        }
        catch
        {
            Interlocked.Increment(ref _denied); __result = Task.FromException(Missing()); return false;
        }
    }
    private static void AfterProcess(ref Task __result, Work? __state)
    {
        if (__state == null) return;
        WorkScope.Value = __state.Previous;
        __state.Task = __result;
        __result = CompleteWork(__result, __state);
    }
    private static Exception? ProcessFailed(Exception? __exception, Work? __state)
    {
        if (__exception != null && __state != null)
        {
            WorkScope.Value = __state.Previous; Workers.TryRemove(__state.Identity.JobItemId, out _); __state.Dispose();
        }
        return __exception;
    }
    private static async Task CompleteWork(Task task, Work work)
    {
        try
        {
            await task.ConfigureAwait(false);
            // Native has a metadata-only phase which legitimately remains
            // Queued before conversion. Revoke a terminal failure, not that
            // intermediate Preparing intent.
            if (!IdentityAllowed(work.Identity) || Get(work.NativeItem, "Status")?.ToString() is "Failed" or "Cancelled")
                _ledger!.Revoke(identity => identity == work.Identity);
        }
        catch
        {
            _ledger!.Revoke(identity => identity == work.Identity);
            throw;
        }
        finally { Workers.TryRemove(work.Identity.JobItemId, out _); work.Dispose(); }
    }
    private static void AfterVideoInfo(ref Task<StreamInfo> __result)
    {
        var work = WorkScope.Value;
        if (work != null) __result = FreezeVideoInfo(__result, work);
    }
    private static async Task<StreamInfo> FreezeVideoInfo(Task<StreamInfo> task, Work work)
    {
        var info = await task.ConfigureAwait(false);
        if (!IdentityAllowed(work.Identity) || work.Cancellation.IsCancellationRequested) throw Missing();
        if (Get(info, "PlayMethod")?.ToString() == "Transcode")
        {
            var media = Get(info, "MediaSource") as MediaBrowser.Model.Dto.MediaSourceInfo ?? throw Missing();
            if (Path.GetFullPath(media.Path) != work.Identity.SourcePath) throw Missing();
            work.Input ??= PersonalYouTubeSyncInput.Create(work.Identity.SourcePath, work.Identity.SourceLength,
                work.Identity.SourceSha256, Path.Combine(_ledger!.Find(work.Identity.JobItemId)!.Directory, ".private-inputs"),
                () => !work.Cancellation.IsCancellationRequested && IdentityAllowed(work.Identity));
            var json = Plugin.ResolveService<MediaBrowser.Model.Serialization.IJsonSerializer>() ?? throw Missing();
            var copy = json.DeserializeFromString<MediaBrowser.Model.Dto.MediaSourceInfo>(json.SerializeToString(media));
            copy.Path = work.Input.NativePath; work.FrozenMedia = copy; Set(info, "MediaSource", copy);
        }
        return info;
    }
    private static bool BeforeEncoderSources(BaseItem __0, User? __1,
        ref Task<List<MediaBrowser.Model.Dto.MediaSourceInfo>> __result)
    {
        var work = WorkScope.Value;
        if (work?.Input == null) return true;
        try
        {
            if (!Installed() || work.FrozenMedia == null || __0.InternalId != work.Identity.SourceId
                || __0.Id != work.Identity.SourceGuid || __1 != null && __1.Id != work.Identity.Owner
                || work.Cancellation.IsCancellationRequested || !IdentityAllowed(work.Identity)
                || !Workers.TryGetValue(work.Identity.JobItemId, out var active) || !ReferenceEquals(active, work)) throw Missing();
            var json = Plugin.ResolveService<MediaBrowser.Model.Serialization.IJsonSerializer>() ?? throw Missing();
            var copy = json.DeserializeFromString<MediaBrowser.Model.Dto.MediaSourceInfo>(json.SerializeToString(work.FrozenMedia));
            copy.Path = work.Input.NativePath;
            __result = Task.FromResult(new List<MediaBrowser.Model.Dto.MediaSourceInfo> { copy });
            Interlocked.Increment(ref _encoderSources);
        }
        catch { __result = Task.FromException<List<MediaBrowser.Model.Dto.MediaSourceInfo>>(Missing()); }
        return false;
    }
    private static void CancelNative(object item)
    {
        var manager = Manager;
        item = WithoutNativeDelete(item);
        Bypass(() => manager.GetType().GetMethods(All).Single(method => method.Name == "CancelJobItem"
            && method.GetParameters().Length == 2 && method.GetParameters()[1].ParameterType == typeof(bool))
            .Invoke(manager, new[] { item, (object)false }));
        Interlocked.Increment(ref _cancelled);
    }
    private static object WithoutNativeDelete(object item)
    {
        var json = Plugin.ResolveService<MediaBrowser.Model.Serialization.IJsonSerializer>() ?? throw Missing();
        var copy = json.DeserializeFromString(json.SerializeToString(item), item.GetType());
        Set(copy, "TemporaryPath", ""); return copy;
    }
    private static bool BeforeCancelItem(object[] __args)
    {
        if (Internal.Value > 0) return true;
        var item = __args[0];
        var id = Number(Get(item, "Id"));
        var entry = _ledger!.Find(id);
        if (entry == null && !Private(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture))) return true;
        if (entry != null) _ledger.Revoke(identity => identity.JobItemId == id);
        if (Workers.TryGetValue(id, out var work)) { work.Cancellation.Cancel(); return false; }
        // Native deletion recursively follows TemporaryPath. Never delegate
        // private filesystem deletion to it; the provenance ledger owns purge.
        __args[0] = WithoutNativeDelete(item);
        return true;
    }
    private static void BeforeTransferred(object[] __args)
    {
        var item = __args[0]; var id = Number(Get(item, "Id"));
        var entry = _ledger!.Find(id);
        if (entry == null && !Private(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture))) return;
        if (entry != null) _ledger.Revoke(identity => identity.JobItemId == id);
        __args[0] = WithoutNativeDelete(item);
    }
    private static void BeforeCancelJob(long __0, out bool __state)
    {
        __state = false;
        var entries = _ledger!.Read().Where(entry => entry.Identity.JobId == __0).ToArray();
        var job = Job(__0);
        if (entries.Length == 0 && (job == null || !JobReferences(job).Any(Private))) return;
        _ledger.Revoke(identity => identity.JobId == __0);
        foreach (var work in Workers.Values.Where(work => work.Identity.JobId == __0)) work.Cancellation.Cancel();
        SuppressNativeCleanup.Value++; __state = true;
    }
    private static Exception? CancelJobFinished(Exception? __exception, bool __state)
    { if (__state) SuppressNativeCleanup.Value--; return __exception; }
    private static bool BeforeTemporaryPaths(ref List<string> __result)
    {
        if (SuppressNativeCleanup.Value <= 0) return true;
        __result = new List<string>(); return false;
    }
    // Revoke first. Stop and join the actual native writer before any purge.
    // No deletion is attempted while an active Work still owns the job-item.
    internal static void Sweep()
    {
        if (!_installed || Interlocked.Exchange(ref _sweeping, 1) != 0) return;
        try
        {
            if (!Installed()) return;
            foreach (var entry in _ledger!.Read())
            {
                if (entry.State == "Purged") continue;
                var item = JobItem(entry.Identity.JobItemId);
                var revoked = entry.State is "Revoked" or "Purging" || !IdentityAllowed(entry.Identity)
                    || item == null || Job(entry.Identity.JobId) == null
                    || Number(Get(item, "ItemId")) != entry.Identity.SourceId || Number(Get(item, "JobId")) != entry.Identity.JobId;
                if (!revoked) continue;
                _ledger.Revoke(identity => identity == entry.Identity);
                if (Workers.TryGetValue(entry.Identity.JobItemId, out var work)) { work.Cancellation.Cancel(); continue; }
                if (item != null) CancelNative(item);
                if (_ledger.Purge(entry.Identity.JobItemId)) Interlocked.Increment(ref _purged);
            }
            Volatile.Write(ref _sweepError, "");
        }
        catch (Exception error) { Volatile.Write(ref _sweepError, error.GetType().Name); }
        finally { Volatile.Write(ref _sweeping, 0); }
    }
}
