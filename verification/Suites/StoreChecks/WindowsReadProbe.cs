using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

[SupportedOSPlatform("windows")]
internal static class WindowsReadProbe
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        internal IntPtr Sid;
        internal uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CreateRestrictedToken(SafeAccessTokenHandle source, uint flags,
        uint disabledCount, IntPtr disabled, uint deletedCount, IntPtr deleted,
        uint restrictedCount, ref SidAndAttributes restricted, out SafeAccessTokenHandle token);

    internal static bool Denied(string path)
    {
        using var current = WindowsIdentity.GetCurrent();
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var bytes = new byte[everyone.BinaryLength];
        everyone.GetBinaryForm(bytes, 0);
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var restriction = new SidAndAttributes { Sid = handle.AddrOfPinnedObject() };
            if (!CreateRestrictedToken(current.AccessToken, 1, 0, IntPtr.Zero, 0, IntPtr.Zero, 1, ref restriction, out var token))
                throw new System.ComponentModel.Win32Exception();
            using (token)
                return WindowsIdentity.RunImpersonated(token, () =>
                {
                    try { using var file = File.OpenRead(path); return false; }
                    catch (UnauthorizedAccessException) { return true; }
                });
        }
        finally { handle.Free(); }
    }
}
