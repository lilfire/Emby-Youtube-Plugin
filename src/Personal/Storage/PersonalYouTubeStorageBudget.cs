using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Emby.YouTubePlugin;

// One server-wide turn for media tools and native publication, granted in
// arrival order. A job takes a new turn for every download, so another owner
// waits for at most one bounded step per waiting job, never a whole library.
// Other Emby media is never counted or removed here.
internal sealed class PersonalYouTubeStorageBudget : IDisposable
{
    private sealed class Queue
    {
        private readonly LinkedList<TaskCompletionSource<bool>> _waiting = new();
        private bool _held;
        internal async Task EnterAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            LinkedListNode<TaskCompletionSource<bool>> node;
            lock(_waiting)
            {
                if(!_held) { _held = true; return; }
                node = _waiting.AddLast(new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            }
            using var registration = token.Register(() => {
                // A waiter already removed by Exit owns the turn and must
                // return normally, otherwise that turn would be lost.
                lock(_waiting) { if(node.List == null) return; _waiting.Remove(node); }
                node.Value.TrySetCanceled(token);
            });
            await node.Value.Task.ConfigureAwait(false);
        }
        internal void Exit()
        {
            TaskCompletionSource<bool> next;
            lock(_waiting)
            {
                if(_waiting.First == null) { _held = false; return; }
                next = _waiting.First.Value; _waiting.RemoveFirst();
            }
            next.TrySetResult(true);
        }
    }
    private sealed class State
    {
        internal readonly Queue Turns = new(), Admissions = new();
        internal readonly List<Reservation> Reservations = new();
        internal TaskCompletionSource<bool> Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    // Both the staging file and its native copy of every byte are reserved.
    internal sealed class Reservation : IDisposable
    {
        private readonly State _state;
        private readonly string _directory;
        private readonly long _storageLimit;
        internal Guid Owner { get; }
        internal long Allowance { get; }
        internal Reservation(object state, string directory, Guid owner, long storageLimit, long allowance)
        { _state = (State)state; _directory = directory; Owner = owner; _storageLimit = storageLimit; Allowance = allowance; }
        // Repeated before every step because other processes share the volume.
        internal void Require(long upcoming)
        {
            RequireVolume(_directory, false);
            if(FreeBytes(_directory) < upcoming) throw new PersonalYouTubeJobFailure("StorageFull");
            if(checked(Used(_directory) + upcoming) > _storageLimit) throw new PersonalYouTubeJobFailure("StorageBudgetExceeded");
        }
        public void Dispose()
        {
            TaskCompletionSource<bool> released;
            // The first publication has created media by now. A failure here is
            // reported by the next reservation instead of this finished job.
            try { RequireVolume(_directory, true); } catch(Exception error) when(error is PersonalYouTubeJobFailure or InvalidDataException) { }
            lock(_state.Reservations)
            {
                if(!_state.Reservations.Remove(this)) return;
                released = _state.Released;
                _state.Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            released.TrySetResult(true);
        }
    }
    private const string VolumeFile = "media-volume.id", MediaVolumeFile = ".media-volume.id";
    private static readonly ConcurrentDictionary<string, State> States = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    // Test seam: null reads the actual volume.
    internal static Func<string, (long Free, long Total)>? VolumeReader { get; set; }
    private State? _state;
    private PersonalYouTubeStorageBudget(State state) => _state = state;
    internal static async Task<PersonalYouTubeStorageBudget> EnterAsync(string directory, CancellationToken token)
    {
        var root = Path.GetFullPath(directory);
        var state = States.GetOrAdd(root, _ => new());
        await state.Turns.EnterAsync(token).ConfigureAwait(false);
        return new(state);
    }
    internal static async Task<Reservation> ReserveAsync(string directory, Guid owner, long storageLimit, long collectionLimit, CancellationToken token)
    {
        if(storageLimit < 2048 || collectionLimit < 1024) throw new PersonalYouTubeJobFailure("InvalidServerSettings");
        var root = Path.GetFullPath(directory);
        var state = States.GetOrAdd(root, _ => new());
        await state.Admissions.EnterAsync(token).ConfigureAwait(false);
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                RequireVolume(root, true);
                Reservation[] others; Task released;
                lock(state.Reservations) { others = state.Reservations.ToArray(); released = state.Released.Task; }
                var promised = others.Sum(value => checked(value.Allowance * 2));
                var used = Used(root, others.Select(value => value.Owner).ToHashSet());
                var logical = Math.Max(0, storageLimit - used - promised) / 2;
                var physical = Math.Max(0, FreeBytes(root) - promised) / 2;
                var available = Math.Min(logical, physical);
                // Wait for running jobs rather than starting with a budget
                // that is small only because they are still active.
                if(available >= collectionLimit || others.Length == 0)
                {
                    if(available < 1024) throw new PersonalYouTubeJobFailure(physical < 1024 ? "StorageFull" : "StorageBudgetExceeded");
                    var reservation = new Reservation(state, root, owner, storageLimit, Math.Min(collectionLimit, available));
                    lock(state.Reservations) state.Reservations.Add(reservation);
                    return reservation;
                }
                await released.WaitAsync(token).ConfigureAwait(false);
            }
        }
        finally { state.Admissions.Exit(); }
    }
    private static long Used(string directory, IReadOnlySet<Guid>? reserved = null)
        => checked(Size(Path.Combine(directory, "media")) + Size(Path.Combine(directory, "buffer"), reserved));
    private static long Size(string path, IReadOnlySet<Guid>? excluded = null)
    {
        if(!Directory.Exists(path)) return 0;
        if((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new PersonalYouTubeJobFailure("StorageUnavailable");
        long total = 0;
        // Media tools rename and remove their own files while this runs.
        try
        {
            foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                try
                {
                    if((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new PersonalYouTubeJobFailure("StorageUnavailable");
                    if(entry is not FileInfo && excluded != null && Guid.TryParseExact(entry.Name, "N", out var owner) && excluded.Contains(owner)) continue;
                    total = checked(total + (entry is FileInfo file ? file.Length : Size(entry.FullName)));
                }
                catch(FileNotFoundException) { }
            }
        }
        catch(DirectoryNotFoundException) { }
        return total;
    }

    // Space usable by this plugin. A small part of the volume stays free for
    // the native databases and profile writes needed to recover from failure.
    // Media and staging can be separate mounts; the smallest one decides.
    internal static long FreeBytes(string directory) => new[] { directory, Path.Combine(directory, "media"), Path.Combine(directory, "buffer") }.Min(FreeOn);
    private static long FreeOn(string directory)
    {
        try
        {
            var path = Path.GetFullPath(directory);
            // Before the first save the storage root may not exist yet.
            while(!Directory.Exists(path)) path = Path.GetDirectoryName(path) ?? throw new DriveNotFoundException();
            (long Free, long Total) volume;
            if(VolumeReader != null) volume = VolumeReader(path);
            else if(OperatingSystem.IsWindows())
            {
                // Unlike DriveInfo this also resolves mounted folders and shares.
                if(!GetDiskFreeSpaceEx(path, out var free, out var total, out _)) throw new DriveNotFoundException();
                volume = ((long)Math.Min(free, long.MaxValue), (long)Math.Min(total, long.MaxValue));
            }
            else { var drive = new DriveInfo(path); volume = (drive.AvailableFreeSpace, drive.TotalSize); }
            return Math.Max(0, volume.Free - Math.Min(256L * 1024 * 1024, volume.Total / 20));
        }
        catch(Exception error) when(error is IOException and not PersonalYouTubeJobFailure or UnauthorizedAccessException or ArgumentException)
        { throw new PersonalYouTubeJobFailure("StorageUnavailable"); }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDiskFreeSpaceExW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);

    // A media directory on another or missing volume must not look like an
    // empty budget. The identity is stored beside the profiles and in media,
    // but only once media has content: the publication journal treats a media
    // directory that existed before the first publication as lost state.
    private static readonly object VolumeGate = new();
    private static void RequireVolume(string directory, bool record)
    {
        bool available;
        try { available = CheckVolumeLocked(directory, record); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        { throw new PersonalYouTubeJobFailure(PersonalYouTubeJobFailure.StorageCode(error)!); }
        if(!available) throw new PersonalYouTubeJobFailure("StorageUnavailable");
    }
    // Two finishing jobs must record one identity. Keep this lock in a method
    // of its own: in Release builds (SDK 8.0.416) a lock written directly inside
    // a try whose catch filter contains "or" stayed held after an exception.
    private static bool CheckVolumeLocked(string directory, bool record)
    { lock(VolumeGate) return CheckVolume(directory, record); }
    private static bool CheckVolume(string directory, bool record)
    {
        var expectedPath = Path.Combine(directory, VolumeFile);
        var media = Path.Combine(directory, "media");
        var actualPath = Path.Combine(media, MediaVolumeFile);
        static string? Read(string path) => File.Exists(path) && File.ReadAllText(path) is var text && Guid.TryParseExact(text, "N", out _) ? text : null;
        var expected = Read(expectedPath);
        if(expected != null && expected == Read(actualPath)) return true;
        var hasMedia = Directory.Exists(media) && Directory.EnumerateFileSystemEntries(media).Any();
        // Without a published current collection nothing can be missing.
        // The first publication records its volume once the job finishes.
        if((expected != null || !hasMedia) && HasPublished(directory)) return false;
        if(!record) return true;
        if(!hasMedia) { File.Delete(expectedPath); return true; }
        var identity = Guid.NewGuid().ToString("N");
        File.WriteAllText(actualPath, identity);
        File.WriteAllText(expectedPath, identity);
        PersonalYouTubeStorage.Restrict(actualPath, false);
        PersonalYouTubeStorage.Restrict(expectedPath, false);
        return true;
    }
    private static bool HasPublished(string directory)
    {
        var profiles = new PersonalYouTubeStore(directory);
        return new PersonalYouTubePublicationJournal(directory).Entries().Where(entry => entry.State == "Active").Any(entry =>
        {
            try
            {
                var view = profiles.Read(entry.OwnerUserId);
                return view.State == "Draft" && view.GenerationId == entry.GenerationId;
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // Unknown ownership cannot prove that the volume is disposable.
                return true;
            }
        });
    }
    // Startup must not replace intact collections while their volume is away.
    internal static bool VolumeAvailable(string directory)
    {
        var root = Path.GetFullPath(directory);
        if(!File.Exists(Path.Combine(root, VolumeFile))) return true;
        try { RequireVolume(root, false); return true; }
        catch(PersonalYouTubeJobFailure) { return !HasPublished(root); }
    }
    public void Dispose() => Interlocked.Exchange(ref _state, null)?.Turns.Exit();
}

internal sealed class PersonalYouTubeJobFailure : IOException
{
    internal string Code { get; }
    internal PersonalYouTubeJobFailure(string code) : base(code) { Code = code; }
    // Recognize actual disk errors without exposing their paths.
    internal static string? StorageCode(Exception? error)
    {
        string? code = null;
        for(; error != null; error = error.InnerException)
        {
            if(error is PersonalYouTubeJobFailure failure) return failure.Code;
            // An IOException, but the storage itself works.
            if(error is PersonalYouTubeTransferLease.WaitTimeoutException) return "StorageBusy";
            if(error is IOException && (error.HResult & 0xFFFF) is var number
                && (OperatingSystem.IsWindows() ? number is 39 or 112 : number is 28 or 122)) return "StorageFull";
            if(error is IOException or UnauthorizedAccessException) code = "StorageUnavailable";
        }
        return code;
    }
}
