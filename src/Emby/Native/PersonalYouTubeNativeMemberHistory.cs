using MediaBrowser.Controller.Library;
using NativeItem = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;

namespace Emby.YouTubePlugin;

// Capture transient native aliases before the next inventory refresh. An
// event can only add a permanent classification. It cannot grant access.
internal sealed class PersonalYouTubeNativeMemberHistory
{
    private readonly PersonalYouTubePublicationJournal _journal;
    private readonly PersonalYouTubePrivateScopes _scopes;
    private readonly PersonalYouTubeNativeBindings _bindings;
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal PersonalYouTubeNativeMemberHistory(string directory)
    {
        _journal = new(directory);
        _scopes = new(directory);
        _bindings = new(directory);
    }

    internal void Observe(object? sender, ItemChangeEventArgs change)
    {
        var item = change.Item;
        if (item == null || item.InternalId <= 0 || item.Id == Guid.Empty) return;
        var alias = new NativeItem(item.InternalId, item.Id);
        var roots = change.CollectionFolders?.Select(folder => folder.Id).ToHashSet() ?? new HashSet<Guid>();
        if (change.Parent != null) roots.Add(change.Parent.Id);
        var path = string.IsNullOrEmpty(item.Path) || !Path.IsPathFullyQualified(item.Path) ? null : Path.GetFullPath(item.Path);
        if (roots.Count == 0 && (path == null || !_journal.IsPrivatePath(path))) return;
        // A bound identity already has a durable origin. Reparenting must
        // neither transfer it nor permanently assign it to the new parent.
        // Current ancestry still denies access until the source is restored.
        var binding = _bindings.Find(item.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (binding != null && binding.ItemId == item.Id) return;
        foreach (var entry in _journal.Entries())
        {
            var media = _journal.MediaPath(entry);
            if ((entry.Root is NativeItem root && roots.Contains(root.ItemId))
                || (entry.ReservedRootId is Guid reserved && roots.Contains(reserved))
                || (path != null && (path.Equals(media, Comparison) || path.StartsWith(media + Path.DirectorySeparatorChar, Comparison))))
                _scopes.RememberCacheReference(entry.OwnerUserId, entry.CollectionId, entry.GenerationId, alias);
        }
    }
}
