using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Emby.YouTubePlugin;

// A native converter must read exactly the original bytes attested at
// publication. Rechecking a mutable pathname before/after ffmpeg is insufficient.
// Windows holds a no-write/no-delete shared file; Linux uses a sealed memfd.
internal sealed class PersonalYouTubeSyncInput : IDisposable
{
    private readonly FileStream _file;
    private readonly object _gate = new();
    private readonly SafeFileHandle[] _directories;
    private int _disposed;
    internal string NativePath { get; }
    private PersonalYouTubeSyncInput(FileStream file, string path, SafeFileHandle[] directories) { _file = file; NativePath = path; _directories = directories; }
    [DllImport("libc", SetLastError = true)] private static extern int memfd_create(string name, uint flags);
    [DllImport("libc", SetLastError = true)] private static extern int fcntl(int descriptor, int command, int argument);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle ReOpenFile(SafeFileHandle original, uint desiredAccess, uint shareMode, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    private static SafeFileHandle[] LockDirectories(string path)
    {
        var handles = new List<SafeFileHandle>();
        try
        {
            var paths = new Stack<string>();
            for (var current = Path.GetFullPath(path); Path.GetDirectoryName(current) is string parent; current = parent) paths.Push(current);
            foreach (var current in paths)
            {
                PersonalYouTubeSyncLedger.NoLinks(current);
                // Prevent renaming any pathname component while a native
                // process opens the frozen file. Locking only the file would
                // still permit substituting an ancestor on some filesystems.
                var handle = CreateFileW(current, 0, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                if (handle.IsInvalid) { handle.Dispose(); throw new IOException("Cannot lock frozen input directory."); }
                handles.Add(handle);
                PersonalYouTubeSyncLedger.NoLinks(current);
            }
            return handles.ToArray();
        }
        catch { foreach (var handle in handles) handle.Dispose(); throw; }
    }
    internal Stream OpenRead(CancellationToken cancel = default)
    {
        using (PersonalYouTubeTransferLease.EnterMonitor(_gate, cancel))
        {
            if (_disposed != 0) throw new ObjectDisposedException(nameof(PersonalYouTubeSyncInput));
            if (OperatingSystem.IsLinux()) return new FileStream(NativePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var handle = ReOpenFile(_file.SafeFileHandle, 0x80000000, 1, 0x08000000);
            if (handle.IsInvalid) { handle.Dispose(); throw new IOException("Frozen input reader unavailable."); }
            try { return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }
    }
    internal static PersonalYouTubeSyncInput Create(string source, long length, string digest, string directory, Func<bool> allowed,
        CancellationToken cancel = default)
    {
        var budget = new PersonalYouTubeTransferLease.MediaBudget(cancel);
        budget.Check();
        if (length <= 0 || digest.Length != 64 || !digest.All(Uri.IsHexDigit) || !allowed())
            throw new InvalidDataException("Original Sync input unavailable.");
        PersonalYouTubeSyncLedger.NoLinks(source);
        FileStream frozen; string nativePath; SafeFileHandle[] directories = Array.Empty<SafeFileHandle>();
        if (OperatingSystem.IsLinux())
        {
            var fd = memfd_create("private-youtube-sync", 3); // CLOEXEC | ALLOW_SEALING
            if (fd < 0) throw new IOException("Cannot allocate sealed Sync input.");
            var handle = new SafeFileHandle((IntPtr)fd, true);
            try { frozen = new FileStream(handle, FileAccess.ReadWrite); }
            catch { handle.Dispose(); throw; }
            nativePath = $"/proc/{Environment.ProcessId}/fd/{fd}";
        }
        else if (OperatingSystem.IsWindows())
        {
            PersonalYouTubeSyncLedger.NoLinks(directory); Directory.CreateDirectory(directory);
            PersonalYouTubeSyncLedger.NoLinks(directory);
            directories = LockDirectories(directory);
            nativePath = Path.Combine(Path.GetFullPath(directory), Guid.NewGuid().ToString("N") + ".mp4");
            try { frozen = new FileStream(nativePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
                65536, FileOptions.SequentialScan); }
            catch { foreach (var handle in directories) handle.Dispose(); throw; }
        }
        else throw new PlatformNotSupportedException("No audited native Sync input mechanism.");
        SafeFileHandle? created = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Keep the identity of the file we created, including through
                // the writer -> reader handoff. No replacement by pathname.
                created = ReOpenFile(frozen.SafeFileHandle, 0x80000000, 3, 0);
                if (created.IsInvalid) throw new IOException("Cannot guard frozen input handoff.");
            }
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                if (input.Length != length) throw new InvalidDataException("Original Sync input length changed.");
                var buffer = new byte[65536]; int read; long copied = 0;
                while (true)
                {
                    budget.Check();
                    read = input.Read(buffer);
                    budget.Check();
                    if (read == 0) break;
                    if (!allowed()) throw new UnauthorizedAccessException("Sync input revoked.");
                    copied = checked(copied + read);
                    if (copied > length) throw new InvalidDataException("Original Sync input grew.");
                    budget.Check();
                    hash.AppendData(buffer, 0, read); frozen.Write(buffer, 0, read);
                }
                if (copied != length || Convert.ToHexString(hash.GetHashAndReset()) != digest)
                    throw new InvalidDataException("Original Sync input content changed.");
            }
            budget.Check();
            frozen.Flush(); frozen.Position = 0;
            budget.Check();
            if (OperatingSystem.IsWindows())
            {
                // FFmpeg's Windows reader does not share DELETE access. A
                // DeleteOnClose writer therefore cannot be its input. Reopen
                // read-only, then verify the locked object before exposing its
                // pathname; this closes the close/reopen substitution window.
                frozen.Dispose(); NoLinkSnapshot(nativePath);
                frozen = new FileStream(nativePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
                if (frozen.Length != length || budget.Digest(frozen) != digest)
                    throw new InvalidDataException("Frozen converter input changed during lock handoff.");
                frozen.Position = 0;
            }
            if (OperatingSystem.IsLinux() && fcntl(frozen.SafeFileHandle.DangerousGetHandle().ToInt32(), 1033, 15) != 0)
                throw new IOException("Cannot seal native Sync input."); // F_ADD_SEALS: SEAL|SHRINK|GROW|WRITE
            if (!allowed()) throw new UnauthorizedAccessException("Sync input revoked.");
            budget.Check();
            return new(frozen, nativePath, directories);
        }
        catch
        {
            try
            {
                frozen.Dispose();
                if (created is { IsInvalid: false })
                {
                    // Reopen by identity with delete sharing before releasing
                    // the no-delete handle. Never unlink a path in a catch.
                    using var identity = ReOpenFile(created, 0, 7, 0);
                    created.Dispose();
                    if (!identity.IsInvalid)
                    {
                        using var deletion = ReOpenFile(identity, 0x10000, 7, 0x04000000);
                    }
                }
            }
            finally { foreach (var handle in directories) handle.Dispose(); }
            throw;
        }
        finally { created?.Dispose(); }
    }
    private static void NoLinkSnapshot(string path) => PersonalYouTubeSyncLedger.NoLinks(path);
    public void Dispose()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                if (!OperatingSystem.IsWindows()) { _file.Dispose(); return; }
                // Keep object identity while dropping the no-delete reader
                // lock. ReOpenFile addresses that object, not a pathname.
                // A sharing failure leaves the attested cache for the ledger.
                using var identity = ReOpenFile(_file.SafeFileHandle, 0, 7, 0);
                _file.Dispose();
                if (identity.IsInvalid) return;
                using var deletion = ReOpenFile(identity, 0x10000, 7, 0x04000000);
            }
            finally { foreach (var handle in _directories) handle.Dispose(); }
        }
    }
}
