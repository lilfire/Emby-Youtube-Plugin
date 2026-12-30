using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Emby.YouTubePlugin;

// One server owns the entire personal data tree, including the native
// journal. Standalone store operations hold the same lock for their duration.
internal sealed class PersonalYouTubeStorage
{
    private static readonly ConcurrentDictionary<string, PersonalYouTubeStorage> Roots =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string _root;
    private FileStream? _writer;
    private bool _attached;
    private bool _restricted;
    private int _depth;

    private PersonalYouTubeStorage(string root) => _root = root;
    internal static PersonalYouTubeStorage For(string root) =>
        Roots.GetOrAdd(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), path => new(path));

    internal IDisposable Enter(CancellationToken token = default)
    {
        var monitor = PersonalYouTubeTransferLease.EnterMonitor(this, token);
        try
        {
            if (_writer == null)
            {
                PersonalYouTubeSyncLedger.NoLinks(_root);
                Directory.CreateDirectory(_root);
                if (!_restricted) Restrict(_root, true);
                var path = Path.Combine(_root, ".writer.lock");
                PersonalYouTubeSyncLedger.NoLinks(path);
                var writer = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                try { if (!_restricted) Restrict(path, false); }
                catch { writer.Dispose(); throw; }
                _writer = writer;
                _restricted = true;
            }
            _depth++;
            return new Scope(this, monitor);
        }
        catch { monitor.Dispose(); throw; }
    }

    private sealed class Scope : IDisposable
    {
        private readonly PersonalYouTubeStorage storage;
        private readonly IDisposable monitor;
        internal Scope(PersonalYouTubeStorage storage, IDisposable monitor)
        {
            this.storage = storage;
            this.monitor = monitor;
        }
        public void Dispose()
        {
            if (--storage._depth == 0 && !storage._attached)
            {
                storage._writer?.Dispose();
                storage._writer = null;
            }
            monitor.Dispose();
        }
    }

    internal void Attach()
    {
        using var scope = Enter();
        if (_attached) return;
        RestrictTree(_root);
        _attached = true;
    }

    // Only after the server and all its jobs have stopped.
    internal void Detach()
    {
        if (!_attached) return;
        using var scope = Enter();
        _attached = false;
    }

    internal static void RestrictTree(string directory)
    {
        Restrict(directory, true);
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo) RestrictTree(entry.FullName);
            else if (entry.Name != ".writer.lock") Restrict(entry.FullName, false);
        }
    }

    internal static void CreateDirectory(string path)
    {
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (Directory.Exists(path)) return;
        var parent = Path.GetDirectoryName(path);
        if (parent != null && !Directory.Exists(parent)) CreateDirectory(parent);
        Directory.CreateDirectory(path);
        Restrict(path, true);
    }

    internal static FileStream Create(string path, int size = 4096, FileOptions options = FileOptions.None)
    {
        PersonalYouTubeSyncLedger.NoLinks(path);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, size, options);
        try { Restrict(path, false); return file; }
        catch { file.Dispose(); File.Delete(path); throw; }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int chmod(string path, uint mode);

    internal static void Restrict(string path, bool directory)
    {
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User ?? throw new IOException("Personal storage account unavailable.");
            FileSystemSecurity security = directory ? new DirectorySecurity() : new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            var inheritance = directory ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inheritance,
                PropagationFlags.None, AccessControlType.Allow));
            if (directory) new DirectoryInfo(path).SetAccessControl((DirectorySecurity)security);
            else new FileInfo(path).SetAccessControl((FileSecurity)security);
        }
        else if (chmod(path, directory ? 0x1c0u : 0x180u) != 0)
            throw new IOException("Cannot restrict personal storage permissions.");
    }
}
