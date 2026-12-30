using Emby.YouTubePlugin;

internal static class TransferLeaseChecks
{
    internal static async Task Run(string root, Action<string, bool> check)
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var store = new PersonalYouTubeStore(root);
        var av = store.Save(a, 0, Array.Empty<string>(), null, false);
        var bv = store.Save(b, 0, Array.Empty<string>(), null, false);
        var lease = PersonalYouTubeTransferLease.Enter(root, a);
        var native = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writing = PersonalYouTubeTransferLease.Complete(native.Task, lease);
        using var started = new ManualResetEventSlim();
        var deleting = Task.Run(() => { started.Set(); return new PersonalYouTubeStore(root).Delete(a, av.Revision); });
        try
        {
            if (!started.Wait(TimeSpan.FromSeconds(3))) throw new Exception("Delete did not start");
            check("Deletion waits for unfinished native write task", await Task.WhenAny(deleting, Task.Delay(150)) != deleting);
            check("Readback remains Draft while transfer is held", store.Read(a).State == "Draft");
            check("Other owner can save during A transfer", store.Save(b, bv.Revision, Array.Empty<string>(), null, false).Revision == bv.Revision + 1);
            check("Transfer wrapper remains pending until native task completes", !writing.IsCompleted);
        }
        finally { native.TrySetResult(); await writing.WaitAsync(TimeSpan.FromSeconds(3)); await deleting.WaitAsync(TimeSpan.FromSeconds(3)); }
        check("Deletion completes after native write task", (await deleting.WaitAsync(TimeSpan.FromSeconds(3))).State == "Deleted");
        lease.Dispose(); // idempotence must not increase semaphore capacity.
        Task? pending = null;
        using (PersonalYouTubeTransferLease.Enter(root, a))
        {
            var another = Task.Run(() => { using var held = PersonalYouTubeTransferLease.Enter(root, a); });
            check("Double release does not permit overlapping leases", await Task.WhenAny(another, Task.Delay(150)) != another);
            // Complete outside the using scope below.
            pending = another;
        }
        await pending!.WaitAsync(TimeSpan.FromSeconds(3));
        foreach (var cancelled in new[] { false, true })
        {
            var failed = cancelled ? Task.FromCanceled(new CancellationToken(true)) : Task.FromException(new IOException("synthetic failure"));
            var held = PersonalYouTubeTransferLease.Enter(root, a);
            try { await PersonalYouTubeTransferLease.Complete(failed, held); throw new Exception("Expected failure"); }
            catch (Exception error) when (cancelled ? error is OperationCanceledException : error is IOException) { }
            var reacquire = Task.Run(() => { using var next = PersonalYouTubeTransferLease.Enter(root, a); });
            await reacquire.WaitAsync(TimeSpan.FromSeconds(3));
            check(cancelled ? "Cancelled write releases owner lease" : "Faulted write releases owner lease", true);
        }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { using var unexpected = PersonalYouTubeTransferLease.EnterCancellable(root, a, cancelled.Token); throw new Exception("Cancelled admission succeeded"); }
            catch (OperationCanceledException) { }
            check("Already cancelled admission never takes an idle owner gate", !PersonalYouTubeTransferLease.Snapshot(root, a).Held);
        }
        av = store.Save(a, store.Read(a).Revision, Array.Empty<string>(), null, false);
        var before = File.ReadAllBytes(Path.Combine(root, a.ToString("N") + ".json"));
        using (PersonalYouTubeTransferLease.Enter(root, a))
        {
            using var cancelled = new CancellationTokenSource();
            var save = Task.Run(() => store.SaveCancellable(a, av.Revision, new[] { "UC" + new string('a', 22) }, null, false, false, cancelled.Token));
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (PersonalYouTubeTransferLease.Snapshot(root, a).Waiting == 0 && DateTime.UtcNow < deadline) await Task.Delay(10);
            check("Cancellation test reaches the actual contended owner wait", PersonalYouTubeTransferLease.Snapshot(root, a).Waiting == 1);
            cancelled.Cancel();
            try { await save.WaitAsync(TimeSpan.FromSeconds(3)); throw new Exception("Cancelled save succeeded"); }
            catch (OperationCanceledException) { }
            var state = PersonalYouTubeTransferLease.Snapshot(root, a);
            check("Cancelled profile save leaves the held gate and removes its waiter", state.Held && state.Waiting == 0);
            check("Cancelled queued save leaves profile bytes unchanged", before.SequenceEqual(File.ReadAllBytes(Path.Combine(root, a.ToString("N") + ".json"))));
        }
        // Keep the actual production 30-second limit; no shortened test knob.
        // A native writer that never completes must retain its own gate, while
        // profile deletion and an oversized requested wait both terminate.
        var heldLease = PersonalYouTubeTransferLease.Enter(root, a);
        var neverCompletes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldWrite = PersonalYouTubeTransferLease.Complete(neverCompletes.Task, heldLease);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timedDelete = Task.Run(() => store.Delete(a, av.Revision));
        var oversizedWait = Task.Run(() => PersonalYouTubeTransferLease.TryEnter(root, a, TimeSpan.FromHours(1)));
        try
        {
            bv = store.Read(b);
            check("B can persist while A is queued behind a hung writer", store.Save(b, bv.Revision, Array.Empty<string>(), null, false).Revision == bv.Revision + 1);
            try { await timedDelete.WaitAsync(TimeSpan.FromSeconds(35)); throw new Exception("Hung writer allowed deletion"); }
            catch (PersonalYouTubeTransferLease.WaitTimeoutException) { }
            var unexpected = await oversizedWait.WaitAsync(TimeSpan.FromSeconds(3));
            unexpected?.Dispose();
            check("Owner admission times out at the real 30-second bound", elapsed.Elapsed >= TimeSpan.FromSeconds(29) && elapsed.Elapsed < TimeSpan.FromSeconds(35));
            check("Caller cannot extend the maximum owner wait", unexpected == null);
            check("Timed-out deletion never commits profile bytes", before.SequenceEqual(File.ReadAllBytes(Path.Combine(root, a.ToString("N") + ".json"))));
            var state = PersonalYouTubeTransferLease.Snapshot(root, a);
            check("Wait timeout retains unfinished native ownership without orphan waiters", state.Held && state.Waiting == 0 && !heldWrite.IsCompleted);
        }
        finally { neverCompletes.TrySetResult(); await heldWrite.WaitAsync(TimeSpan.FromSeconds(3)); }
        check("Retry after native completion persists the originally expected revision", store.Delete(a, av.Revision).State == "Deleted");
        check("Bounded-wait matrix leaves no owner holder or waiter", !PersonalYouTubeTransferLease.Snapshot(root, a).Held && PersonalYouTubeTransferLease.Snapshot(root, a).Waiting == 0);
    }
}
