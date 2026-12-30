using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Querying;
using MediaBrowser.Controller.Channels;
using System.Security.Cryptography;
using System.Text;
using System.Reflection;

namespace Emby.YouTubePlugin;

internal static class HomeSectionLayout
{
    // AddHomeSection preserves a non-empty caller-provided id. The plugin id
    // in this prefix makes ownership unambiguous, so we never have to infer
    // ownership from a user-editable row name or ParentId.
    private const string ManagedIdPrefix =
        "emby-youtube-b2c3d4e5f6a74b5c9d0e1f2a3b4c5d6e-latest-";
    internal const string CombinedId = ManagedIdPrefix + "combined";
    internal const string LegacyAggregateName = "Neueste YouTube-Videos";
    private const string LatestMediaBlockSectionType = "latestmediablock";
    internal static bool IsLatestMediaBlock(ContentSection section) =>
        string.Equals(
            section.SectionType,
            LatestMediaBlockSectionType,
            StringComparison.OrdinalIgnoreCase);

    internal static bool ContainsFolderId(
        IEnumerable<string> folderIds,
        string folderId) =>
        folderIds.Contains(folderId, StringComparer.OrdinalIgnoreCase);

    internal static string[] AppendFolderId(
        IEnumerable<string> folderIds,
        string folderId)
    {
        var values = folderIds.ToArray();
        return ContainsFolderId(values, folderId)
            ? values
            : values.Append(folderId).ToArray();
    }

    internal static bool HasLegacyAggregateShape(ContentSection section)
    {
        if (string.IsNullOrWhiteSpace(section.Id)
            || IsManaged(section)
            || !string.Equals(
                section.Name,
                LegacyAggregateName,
                StringComparison.Ordinal)
            || !string.Equals(section.SectionType, "items", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var itemTypes = GetRuntimeStringArray(section, "ItemTypes");
        var customName = GetRuntimeString(section, "CustomName");
        return itemTypes?.Length == 1
               && string.Equals(itemTypes[0], "Episode", StringComparison.OrdinalIgnoreCase)
               && (string.IsNullOrWhiteSpace(customName)
                   || string.Equals(
                       customName,
                       LegacyAggregateName,
                       StringComparison.Ordinal))
               && string.IsNullOrWhiteSpace(GetRuntimeString(section, "ParentId"))
               && string.Equals(GetRuntimeString(section, "SortBy"), "DateCreated", StringComparison.OrdinalIgnoreCase)
               && string.Equals(GetRuntimeString(section, "SortOrder"), "Descending", StringComparison.OrdinalIgnoreCase);
    }

    private static object? GetRuntimeProperty(ContentSection section, string propertyName) =>
        section.GetType()
            .GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)
            ?.GetValue(section);

    internal static string? GetRuntimeString(ContentSection section, string propertyName) =>
        GetRuntimeProperty(section, propertyName) as string;

    internal static string[]? GetRuntimeStringArray(ContentSection section, string propertyName) =>
        GetRuntimeProperty(section, propertyName) is IEnumerable<string> values
            ? values.ToArray()
            : null;

    // Unsaved layouts are implicit. Reuse the authorized automatic row
    // without materializing defaults or overriding an explicit playstate.
    // These sections are request-local copies from AfterHomeSources.
    internal static void UseAutomaticRow(List<Tuple<ContentSection, BaseItem>> sections, IChannelManager channels)
    {
        var combined = sections.Any(pair => string.Equals(pair.Item1.Id, CombinedId, StringComparison.OrdinalIgnoreCase));
        for (var i = 0; i < sections.Count; i++)
        {
            var (section, item) = sections[i];
            if (string.Equals(section.Id, CombinedId, StringComparison.OrdinalIgnoreCase))
            {
                // Older saved layouts have no playstate on the combined row.
                DefaultToUnplayed(section);
                continue;
            }
            if (item is not Channel provider || section.SectionType != "latestmedia"
                || section.Id != "latestmedia_" + provider.GetClientId()
                || !YouTubeFolderWatchStateSynchronizer.OwnsChannel(channels, provider)) continue;
            if (combined)
            {
                sections.RemoveAt(i--);
                continue;
            }
            section.Id = CombinedId;
            section.Name = CombinedTitle;
            SetRuntimeProperty(section, "CustomName", CombinedTitle);
            DefaultToUnplayed(section);
            combined = true;
        }
    }

    private const string CombinedTitle = "Latest YouTube";

    internal static ContentSection BuildCombinedSection(string providerId)
    {
        var section = BuildLatestSection(CombinedId, CombinedTitle, providerId);
        DefaultToUnplayed(section);
        return section;
    }

    // Query is a 4.10 runtime property. Emby filters shared items and
    // PersonalLatestPage.Bind reads the same value before merging pages.
    private static void DefaultToUnplayed(ContentSection section)
    {
        var property = section.GetType().GetProperty("Query");
        if (property == null) return;
        var query = property.GetValue(section);
        if (query == null)
        {
            query = Activator.CreateInstance(property.PropertyType);
            property.SetValue(section, query);
        }
        var played = property.PropertyType.GetProperty("IsPlayed");
        if (played?.CanWrite == true && played.GetValue(query) == null)
            played.SetValue(query, false);
    }

    internal static ContentSection BuildSection(Folder root)
    {
        var name = string.IsNullOrWhiteSpace(root.Name)
            ? "YouTube channel"
            : root.Name.Trim();
        return BuildLatestSection(BuildManagedId(root.ExternalId), name, root.GetClientId());
    }

    private static ContentSection BuildLatestSection(string id, string name, string parentId)
    {
        var section = new ContentSection
        {
            Id = id,
            Name = name,
            Subtitle = string.Empty,
            SectionType = "latestmedia",
            Monitor = new[] { "markplayed", "videoplayback" },
            CardSizeOffset = 0,
            ScrollDirection = ScrollDirection.Horizontal
        };

        SetRequiredRuntimeProperty(section, "CustomName", name);
        if (string.IsNullOrWhiteSpace(parentId))
            throw new InvalidOperationException($"YouTube section {id} has no parent id.");
        SetRequiredRuntimeProperty(section, "ParentId", parentId);
        SetRuntimeProperty(section, "ImageType", "Primary");
        // YouTube channel videos are persisted as Episode items. An empty
        // filter lets Emby's latestmedia implementation include them;
        // forcing ItemTypes=Video would make a valid channel row empty.
        SetRuntimeProperty(section, "ItemTypes", Array.Empty<string>());
        return section;
    }

    internal static bool NeedsUpdate(ContentSection current, ContentSection desired) =>
        !string.Equals(current.Name, desired.Name, StringComparison.Ordinal)
        || !string.Equals(current.SectionType, desired.SectionType, StringComparison.Ordinal)
        || current.ScrollDirection != desired.ScrollDirection
        || !(current.Monitor ?? Array.Empty<string>())
            .SequenceEqual(desired.Monitor ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase)
        || !RuntimePropertyEquals(current, desired, "CustomName")
        || !RuntimePropertyEquals(current, desired, "ParentId")
        || !RuntimePropertyEquals(current, desired, "ImageType")
        || !RuntimePropertyEquals(current, desired, "ItemTypes");

    internal static ContentSection ApplyManagedValues(
        ContentSection current,
        ContentSection desired)
    {
        // UpdateHomeSection replaces the submitted section. Mutating the
        // current instance preserves Query, DisplayMode and any fields a
        // newer Emby version may add instead of resetting the full row to
        // the 4.9 compile-time shape.
        current.Name = desired.Name;
        current.SectionType = desired.SectionType;
        current.Monitor = desired.Monitor?.ToArray() ?? Array.Empty<string>();
        current.ScrollDirection = desired.ScrollDirection;
        CopyRuntimeProperty(desired, current, "CustomName");
        CopyRuntimeProperty(desired, current, "ParentId");
        CopyRuntimeProperty(desired, current, "ImageType");
        CopyRuntimeProperty(desired, current, "ItemTypes");
        return current;
    }

    internal static bool IsManaged(ContentSection section) =>
        !string.IsNullOrEmpty(section.Id)
        && section.Id.StartsWith(ManagedIdPrefix, StringComparison.OrdinalIgnoreCase);

    private static string BuildManagedId(string externalId)
    {
        using var sha = SHA256.Create();
        var digest = Convert.ToHexString(
                sha.ComputeHash(Encoding.UTF8.GetBytes(externalId ?? string.Empty)))
            .ToLowerInvariant();
        return ManagedIdPrefix + digest.Substring(0, 24);
    }

    internal static void SetRequiredRuntimeProperty(
        ContentSection section,
        string propertyName,
        object value)
    {
        if (!SetRuntimeProperty(section, propertyName, value))
        {
            throw new MissingMemberException(
                section.GetType().FullName,
                propertyName);
        }
    }

    private static bool SetRuntimeProperty(
        ContentSection section,
        string propertyName,
        object value)
    {
        var property = section.GetType().GetProperty(
            propertyName,
            BindingFlags.Public | BindingFlags.Instance);
        if (property?.CanWrite != true || !property.PropertyType.IsInstanceOfType(value))
            return false;

        property.SetValue(section, value);
        return true;
    }

    private static void CopyRuntimeProperty(
        ContentSection source,
        ContentSection target,
        string propertyName)
    {
        var property = source.GetType().GetProperty(
            propertyName,
            BindingFlags.Public | BindingFlags.Instance);
        if (property?.CanRead != true || property.CanWrite != true)
            throw new MissingMemberException(source.GetType().FullName, propertyName);

        property.SetValue(target, property.GetValue(source));
    }

    private static bool RuntimePropertyEquals(
        ContentSection current,
        ContentSection desired,
        string propertyName)
    {
        var property = current.GetType().GetProperty(
            propertyName,
            BindingFlags.Public | BindingFlags.Instance);
        if (property?.CanRead != true)
            return false;

        var currentValue = property.GetValue(current);
        var desiredValue = property.GetValue(desired);
        if (currentValue == null && desiredValue is Array emptyDesired && emptyDesired.Length == 0)
            return true;
        if (desiredValue == null && currentValue is Array emptyCurrent && emptyCurrent.Length == 0)
            return true;
        if (currentValue is Array currentArray && desiredValue is Array desiredArray)
        {
            var currentStrings = currentArray.Cast<object?>().OfType<string>().ToArray();
            var desiredStrings = desiredArray.Cast<object?>().OfType<string>().ToArray();
            if (currentStrings.Length == currentArray.Length
                && desiredStrings.Length == desiredArray.Length)
            {
                return currentStrings.SequenceEqual(
                    desiredStrings,
                    StringComparer.OrdinalIgnoreCase);
            }

            return currentArray.Cast<object?>().SequenceEqual(desiredArray.Cast<object?>());
        }

        return Equals(currentValue, desiredValue);
    }
}
