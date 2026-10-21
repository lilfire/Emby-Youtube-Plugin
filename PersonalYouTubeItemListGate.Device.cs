using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeItemListGate
{
    private static readonly AsyncLocal<DeviceRead?> DeviceCurrent = new();
    internal static string DeviceFailure = "";
    // DLNA's configured user is not an authenticated caller. Resolve every
    // source as anonymous while keeping native user visibility for public media.
    internal sealed class DeviceRead : IDisposable
    {
        internal readonly HashSet<long> Denied;
        private readonly Func<bool, bool> _current;
        private readonly DeviceRead? _previous;
        private bool _active = true;
        internal DeviceRead(HashSet<long> denied, Func<bool, bool> current)
        { Denied = denied; _current = current; _previous = DeviceCurrent.Value; DeviceCurrent.Value = this; }
        internal void RequireCurrent(bool complete = false)
        {
            if (!_active) { Volatile.Write(ref DeviceFailure, "Inactive"); throw new ResourceNotFoundException("Items not found."); }
            if (!Snapshot().Installed) { Volatile.Write(ref DeviceFailure, "PatchLost"); throw new ResourceNotFoundException("Items not found."); }
            // Source validation reads the unfiltered native inventory, just
            // like the HTTP list gate. Comparing our own filtered folders
            // against that inventory would reject every private exclusion.
            if (!NativeRead(() => _current(complete))) throw new ResourceNotFoundException("Items not found.");
        }
        public void Dispose()
        { if (ReferenceEquals(DeviceCurrent.Value, this)) DeviceCurrent.Value = _previous; _active = false; }
    }
    internal static DeviceRead EnterDeviceScope(CancellationToken cancellationToken)
    {
        if (!Snapshot().Installed) throw new ResourceNotFoundException("Items not found.");
        InternalScan.Value++;
        try
        {
            var inventory = _access!.ReadSourceInventory(cancellationToken)
                ?? throw new ResourceNotFoundException("Items not found.");
            var context = _access.CreateListContext(null, inventory);
            var denied = context.DeniedSourceIds();
            denied.UnionWith(context.DeniedMetadata(inventory.Metadata, cancellationToken));
            denied.UnionWith(_access.DeniedRegisteredIds(null));
            // Intermediate native queries can already hold a data context.
            // Only the outer result boundary reads virtual folders again.
            bool Current(bool complete)
            {
                if (!inventory.EpochCurrent(_access!, false)) { Volatile.Write(ref DeviceFailure, "SourceEpoch"); return false; }
                if (!context.AuthorityCurrent()) { Volatile.Write(ref DeviceFailure, "Authority"); return false; }
                if (complete && !inventory.Current(_access!, true)) { Volatile.Write(ref DeviceFailure, "SourceObjects:" + inventory.ChangedFields()); return false; }
                return true;
            }
            if (!Current(true)) throw new ResourceNotFoundException("Items not found.");
            return new DeviceRead(denied, Current);
        }
        finally { InternalScan.Value--; }
    }
    internal static bool DeviceItemDenied(BaseItem item)
    {
        var scope = DeviceCurrent.Value ?? throw new ResourceNotFoundException("Items not found.");
        scope.RequireCurrent(); return scope.Denied.Contains(item.InternalId);
    }
}
