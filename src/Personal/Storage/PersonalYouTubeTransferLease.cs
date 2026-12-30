using System.Collections.Concurrent;

namespace Emby.YouTubePlugin;

// One process, one owner: profile mutations and native write tasks share this
// gate. No thread-affine monitor is held across an asynchronous transfer.
internal static class PersonalYouTubeTransferLease
{
    internal static readonly TimeSpan MaximumWait = TimeSpan.FromSeconds(30);
    internal sealed class WaitTimeoutException : IOException
    {
        internal WaitTimeoutException() : base("Personal owner is busy.") { }
    }
    // Synchronous admission only. Keep Monitor re-entrancy and the original
    // gate identity. Nothing awaiting native I/O may keep a monitor across
    // an await. Be idempotent for Harmony postfix + finalizer execution.
    private sealed class MonitorLease : IDisposable
    {
        private object? _gate;
        internal MonitorLease(object gate) => _gate = gate;
        public void Dispose()
        {
            var gate = Interlocked.Exchange(ref _gate, null);
            if (gate != null) Monitor.Exit(gate);
        }
    }
    internal static IDisposable EnterMonitor(object gate, CancellationToken token = default)
    {
        var start = Environment.TickCount64;
        token.ThrowIfCancellationRequested();
        while (true)
        {
            var remaining = (long)MaximumWait.TotalMilliseconds - (Environment.TickCount64 - start);
            if (remaining <= 0) throw new WaitTimeoutException();
            var slice = token.CanBeCanceled ? Math.Min(50, remaining) : remaining;
            if (Monitor.TryEnter(gate, (int)slice))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    return new MonitorLease(gate);
                }
                catch { Monitor.Exit(gate); throw; }
            }
            token.ThrowIfCancellationRequested();
        }
    }
    internal static async Task WaitForAdmission(SemaphoreSlim gate, CancellationToken token)
    {
        if (!await gate.WaitAsync(MaximumWait, token).ConfigureAwait(false)) throw new WaitTimeoutException();
        if (!token.IsCancellationRequested) return;
        gate.Release();
        token.ThrowIfCancellationRequested();
    }
    // A finite budget for synchronous private media I/O. A native Read or
    // Write already in the kernel cannot be preempted safely. Observe the
    // deadline and request cancellation on both sides of bounded chunks.
    internal readonly struct MediaBudget
    {
        private readonly CancellationToken _token;
        private readonly long _deadline;
        internal MediaBudget(CancellationToken token)
        {
            _token = token;
            _deadline = Environment.TickCount64 + 120000;
        }
        internal void Check()
        {
            _token.ThrowIfCancellationRequested();
            if (Environment.TickCount64 >= _deadline) throw new IOException("Private media operation timed out.");
        }
        internal string Digest(Stream input)
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            while (true)
            {
                Check();
                var count = input.Read(buffer, 0, buffer.Length);
                Check();
                if (count == 0) return Convert.ToHexString(hash.GetHashAndReset());
                hash.AppendData(buffer, 0, count);
            }
        }
    }

    private sealed class Entry
    {
        internal bool Writer;
        internal int Readers, Waiting, WaitingWriters;
    }
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Entry>> Roots = new(StringComparer.OrdinalIgnoreCase);
    internal sealed record State(bool Held, int Waiting);
    internal static State Snapshot(string directory, Guid owner)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Roots.TryGetValue(root, out var owners) || !owners.TryGetValue(owner, out var entry)) return new(false, 0);
        lock (entry) return new(entry.Writer || entry.Readers > 0, entry.Waiting);
    }
    private sealed class Lease : IDisposable
    {
        private Entry? _entry;
        private readonly bool _shared;
        internal Lease(Entry entry, bool shared) { _entry = entry; _shared = shared; }
        public void Dispose()
        {
            var entry = Interlocked.Exchange(ref _entry, null);
            if (entry == null) return;
            lock (entry)
            {
                if (_shared) entry.Readers--;
                else entry.Writer = false;
                Monitor.PulseAll(entry);
            }
        }
    }
    internal static IDisposable Enter(string directory, Guid owner)
        => EnterCancellable(directory, owner, CancellationToken.None);
    internal static IDisposable EnterCancellable(string directory, Guid owner, CancellationToken cancellationToken)
        => TryEnterCancellable(directory, owner, MaximumWait, cancellationToken) ?? throw new WaitTimeoutException();
    internal static IDisposable? TryEnter(string directory, Guid owner, TimeSpan timeout)
        => TryEnterCancellable(directory, owner, timeout, CancellationToken.None);
    // A timeout bounds admission, not the lifetime of a native operation that
    // already owns the gate. Never release another operation's lease early.
    internal static IDisposable? TryEnterCancellable(string directory, Guid owner, TimeSpan timeout, CancellationToken cancellationToken)
        => TryEnterOwner(directory, owner, timeout, cancellationToken, shared: false);
    internal static IDisposable? TryEnterListRead(string directory, Guid owner, TimeSpan timeout, CancellationToken cancellationToken)
        => TryEnterOwner(directory, owner, timeout, cancellationToken, shared: true);
    private static IDisposable? TryEnterOwner(string directory, Guid owner, TimeSpan timeout, CancellationToken cancellationToken, bool shared)
    {
        if (owner == Guid.Empty) throw new ArgumentException("An authenticated owner is required.");
        if (timeout < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        if (timeout > MaximumWait) timeout = MaximumWait;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var entry = Roots.GetOrAdd(root, _ => new()).GetOrAdd(owner, _ => new());
        var deadline = Environment.TickCount64 + (long)Math.Ceiling(timeout.TotalMilliseconds);
        lock (entry)
        {
            entry.Waiting++;
            if (!shared) entry.WaitingWriters++;
            try
            {
                while (entry.Writer || (shared ? entry.WaitingWriters > 0 : entry.Readers > 0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0) return null;
                    Monitor.Wait(entry, (int)Math.Min(cancellationToken.CanBeCanceled ? 50 : remaining, remaining));
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (shared) entry.Readers++;
                else entry.Writer = true;
                return new Lease(entry, shared);
            }
            finally
            {
                entry.Waiting--;
                if (!shared && --entry.WaitingWriters == 0) Monitor.PulseAll(entry);
            }
        }
    }
    internal static async Task Complete(Task task, IDisposable lease)
    {
        try { await task.ConfigureAwait(false); }
        finally { lease.Dispose(); }
    }
}
