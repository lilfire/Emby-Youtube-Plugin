using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Emby.YouTubePlugin;

internal static class AdmissionChecks
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(4);

    internal static async Task Run(string root, Action<string, bool> check)
    {
        var folder = Path.Combine(root, "bounded-admission");
        var store = new PersonalYouTubeStore(folder);
        var owner = Guid.NewGuid();
        var saved = store.Save(owner, 0, Array.Empty<string>(), null, false);
        var profile = Path.Combine(folder, owner.ToString("N") + ".json");
        var before = File.ReadAllBytes(profile);
        var gate = typeof(PersonalYouTubeStore).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
        using (var outer = PersonalYouTubeTransferLease.EnterMonitor(gate))
        {
            var inner = PersonalYouTubeTransferLease.EnterMonitor(gate);
            inner.Dispose();
            inner.Dispose();
            check("Nested admission retains the original monitor after double disposal", Monitor.IsEntered(gate));
        }
        check("Last disposal releases the original monitor", !Monitor.IsEntered(gate));
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = Task.Factory.StartNew(() =>
        {
            lock (gate)
            {
                ready.Set();
                if (!release.Wait(TimeSpan.FromSeconds(50))) throw new TimeoutException("Test did not release storage gate");
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            if (!ready.Wait(Short)) throw new TimeoutException("Storage gate not held");
            var watch = Stopwatch.StartNew();
            var timedRead = Task.Run(() => store.Read(owner));
            using var admission = new SemaphoreSlim(0, 1);
            var timedRefresh = PersonalYouTubeTransferLease.WaitForAdmission(admission, CancellationToken.None);
            foreach (bool delete in new[] { false, true })
            {
                using var cts = new CancellationTokenSource();
                var change = Task.Run(() => delete
                    ? store.DeleteCancellable(owner, saved.Revision, cts.Token)
                    : store.SaveCancellable(owner, saved.Revision, Array.Empty<string>(), null, false, false, cts.Token));
                var waiting = Stopwatch.StartNew();
                while (!PersonalYouTubeTransferLease.Snapshot(folder, owner).Held && waiting.Elapsed < Short)
                    await Task.Delay(10);
                var label = delete ? "Delete" : "Save";
                check(label + " reaches contended storage while holding its owner lease",
                    PersonalYouTubeTransferLease.Snapshot(folder, owner).Held && !change.IsCompleted);
                var elapsed = Stopwatch.StartNew();
                cts.Cancel();
                try { await change.WaitAsync(Short); throw new Exception(label + " committed while cancelled"); }
                catch (OperationCanceledException) { }
                check(label + " cancels behind storage and releases the owner lease",
                    elapsed.Elapsed < Short && !PersonalYouTubeTransferLease.Snapshot(folder, owner).Held);
            }
            using var stop = new CancellationTokenSource();
            var pending = PersonalYouTubeTransferLease.WaitForAdmission(admission, stop.Token);
            stop.Cancel();
            try { await pending.WaitAsync(Short); throw new Exception("Cancelled admission succeeded"); }
            catch (OperationCanceledException) { }
            check("Cancelled async admission never changes capacity", admission.CurrentCount == 0);
            await VerifyMedia(folder, check);
            try { await timedRead.WaitAsync(TimeSpan.FromSeconds(36)); throw new Exception("Contended read entered"); }
            catch (PersonalYouTubeTransferLease.WaitTimeoutException) { }
            check("Actual profile monitor times out after thirty seconds", watch.Elapsed.TotalSeconds is >= 29 and < 36);
            try { await timedRefresh.WaitAsync(Short); throw new Exception("Contended refresh entered"); }
            catch (PersonalYouTubeTransferLease.WaitTimeoutException) { }
            check("Real asynchronous storage admission is bounded without inventing capacity",
                watch.Elapsed.TotalSeconds is >= 29 and < 36 && admission.CurrentCount == 0);
            admission.Release();
            await PersonalYouTubeTransferLease.WaitForAdmission(admission, CancellationToken.None);
            check("Async gate admits exactly one caller after release", admission.CurrentCount == 0);
        }
        finally
        {
            release.Set();
            await holder.WaitAsync(Short);
        }
        check("Both cancelled mutations leave the on-disk profile unchanged",
            before.SequenceEqual(File.ReadAllBytes(profile)) && store.Read(owner).Revision == saved.Revision);
        check("Storage retry can delete the original revision", store.Delete(owner, saved.Revision).State == "Deleted");
    }

    private static async Task VerifyMedia(string folder, Action<string, bool> check)
    {
        var source = Path.Combine(folder, "source.mp4");
        var content = new byte[3 * 65536 + 5];
        new Random(1207).NextBytes(content);
        File.WriteAllBytes(source, content);
        var digest = Convert.ToHexString(SHA256.HashData(content));
        var inputs = Path.Combine(folder, "copies");
        using var abort = new CancellationTokenSource();
        int calls = 0;
        try
        {
            using var abandoned = PersonalYouTubeSyncInput.Create(source, content.Length, digest, inputs, () =>
            {
                if (++calls == 3) abort.Cancel();
                return true;
            }, abort.Token);
            throw new Exception("Cancelled copy succeeded");
        }
        catch (OperationCanceledException) { }
        check("Cancellation after a copied chunk removes exactly the partial input",
            calls == 3 && (!Directory.Exists(inputs) || !Directory.EnumerateFiles(inputs).Any()));
        using (var good = PersonalYouTubeSyncInput.Create(source, content.Length, digest, inputs, () => true))
        using (var reader = good.OpenRead())
            check("Fresh copy after cancellation returns the attested bytes",
                new PersonalYouTubeTransferLease.MediaBudget(default).Digest(reader) == digest);

        var ledger = new PersonalYouTubeSyncLedger(Path.Combine(folder, "proofs"), Path.Combine(folder, "outputs"));
        PersonalYouTubeSyncLedger.Identity Identity(long id) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            id + 100, Guid.NewGuid(), id, id, "owner-device", "original", source, content.Length, digest);
        var a = Identity(4001);
        var b = Identity(4002);
        var aEntry = ledger.Begin(a);
        var output = Path.Combine(aEntry.Directory, "render.mp4");
        File.WriteAllBytes(output, content);
        using var paused = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        IEnumerable<(string Path, bool Original)> Files()
        {
            yield return (source, true);
            paused.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not resume attestation");
            yield return (output, false);
        }
        var pending = Task.Run(() => ledger.Attest(a.JobItemId, Files()));
        try
        {
            if (!paused.Wait(Short)) throw new TimeoutException("Hashing did not reach second input");
            await Task.Run(() => ledger.Revoke(x => x == a)).WaitAsync(Short);
            check("A can be revoked while attestation is between two files",
                !pending.IsCompleted && ledger.Find(a.JobItemId)?.State == "Revoked");
            var bProof = await Task.Run(() =>
            {
                ledger.Begin(b);
                return ledger.Attest(b.JobItemId, new[] { (source, true) });
            }).WaitAsync(Short);
            check("B publishes a verified output during the suspended A attestation", bProof.State == "Ready");
        }
        finally { resume.Set(); }
        try { await pending.WaitAsync(Short); throw new Exception("Stale attestation succeeded"); }
        catch (InvalidDataException) { }
        check("Completing A cannot overwrite revocation or B's attestation",
            ledger.Find(a.JobItemId)?.State == "Revoked" && ledger.Find(b.JobItemId)?.State == "Ready");
        ledger.Revoke(x => x == b);
        check("Purging both jobs preserves the original source",
            ledger.Purge(a.JobItemId) && ledger.Purge(b.JobItemId) && content.SequenceEqual(File.ReadAllBytes(source)));
    }
}
