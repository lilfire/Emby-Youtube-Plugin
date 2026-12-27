using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Emby.YouTubePlugin;

// Persist the directory object identity, not just a copyable marker/path.
// Both formats survive an ordinary rename and a native process restart.
internal static class PersonalYouTubeDirectoryIdentity
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, IntPtr buffer, uint size);
    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int statx(int directory, string path, int flags, uint mask, IntPtr result);
    internal static bool Valid(string? identity) => identity != null &&
        System.Text.RegularExpressions.Regex.IsMatch(identity, @"\A(?:win:[0-9A-F]{16}:[0-9A-F]{32}|linux:[0-9A-F]{8}:[0-9A-F]{8}:[0-9A-F]{16})\z");
    internal static string Read(string path)
    {
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (OperatingSystem.IsWindows())
        {
            var fullPath = Path.GetFullPath(path);
            // Staging includes four GUIDs below the server's data directory.
            // CreateFileW needs the extended path form beyond MAX_PATH.
            if (fullPath.Length >= 260 && !fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
                fullPath = fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                    ? @"\\?\UNC\" + fullPath.Substring(2) : @"\\?\" + fullPath;
            using var handle = CreateFileW(fullPath, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid) throw new IOException("Cannot identify Sync directory.");
            var buffer = Marshal.AllocHGlobal(24);
            try
            {
                if (!GetFileInformationByHandleEx(handle, 9, buffer, 8)) throw new IOException("Cannot inspect Sync directory.");
                var attributes = unchecked((uint)Marshal.ReadInt32(buffer));
                if ((attributes & 0x10) == 0 || (attributes & 0x400) != 0) throw new InvalidDataException("Expected an unlinked directory object.");
                if (!GetFileInformationByHandleEx(handle, 18, buffer, 24)) throw new IOException("Cannot read Sync directory identity.");
                var volume = unchecked((ulong)Marshal.ReadInt64(buffer));
                var id = new byte[16]; Marshal.Copy(IntPtr.Add(buffer, 8), id, 0, id.Length);
                return $"win:{volume:X16}:{Convert.ToHexString(id)}";
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        if (OperatingSystem.IsLinux() && BitConverter.IsLittleEndian && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
        {
            // Linux statx has a fixed 256-byte UAPI structure. Request TYPE
            // and INO; device major/minor accompany the basic result.
            var buffer = Marshal.AllocHGlobal(256);
            try
            {
                if (statx(-100, Path.GetFullPath(path), 0x100, 0x101, buffer) != 0) throw new IOException("Cannot identify Sync directory.");
                var mask = unchecked((uint)Marshal.ReadInt32(buffer));
                var mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
                var inode = unchecked((ulong)Marshal.ReadInt64(buffer, 32));
                if ((mask & 0x101) != 0x101 || (mode & 0xf000) != 0x4000 || inode == 0)
                    throw new InvalidDataException("Expected a durable directory object identity.");
                var major = unchecked((uint)Marshal.ReadInt32(buffer, 136));
                var minor = unchecked((uint)Marshal.ReadInt32(buffer, 140));
                return $"linux:{major:X8}:{minor:X8}:{inode:X16}";
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new PlatformNotSupportedException("No audited directory identity mechanism.");
    }
}
