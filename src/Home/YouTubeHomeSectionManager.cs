using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Querying;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using static Emby.YouTubePlugin.HomeSectionStore;
using static Emby.YouTubePlugin.HomeSectionLayout;

namespace Emby.YouTubePlugin
{
    /// <summary>
    /// Manages the combined Latest YouTube row and optional per-channel rows. Emby 4.9 can
    /// read home sections but cannot write them; the write surface was added in
    /// 4.10, so every mutation is discovered and invoked at runtime.
    /// </summary>
    internal sealed class YouTubeHomeSectionManager
    {
        private readonly IUserManager _userManager;
        private readonly IUserViewManager _userViewManager;
        private readonly IChannelManager _channelManager;
        private readonly MethodInfo? _addHomeSection;
        private readonly MethodInfo? _updateHomeSection;
        private readonly MethodInfo? _deleteHomeSections;
        private readonly SemaphoreSlim _syncGate = new(1, 1);
        private int _unsupportedLogged;

        public YouTubeHomeSectionManager(
            IUserManager userManager,
            IUserViewManager userViewManager,
            IChannelManager channelManager)
        {
            _userManager = userManager;
            _userViewManager = userViewManager;
            _channelManager = channelManager;
            _addHomeSection = FindSectionMutation("AddHomeSection", typeof(ContentSection));
            _updateHomeSection = FindSectionMutation("UpdateHomeSection", typeof(ContentSection));
            _deleteHomeSections = FindSectionMutation("DeleteHomeSections", typeof(string[]));
        }

        private bool SupportsHomeSectionWrites =>
            _addHomeSection != null
            && _updateHomeSection != null
            && _deleteHomeSections != null;

        public async Task SyncAsync(CancellationToken cancellationToken)
        {
            if (!SupportsHomeSectionWrites)
            {
                if (Interlocked.Exchange(ref _unsupportedLogged, 1) == 0)
                {
                    PluginLog.Write(
                        "[YT] YouTube Home rows are unavailable because this Emby runtime "
                        + "does not expose the 4.10 HomeSections write API. Top-level root-folder "
                        + "display remains available.");
                }
                return;
            }

            await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var config = Plugin.Instance?.Options;
                if (config == null)
                    return;

                var hasConfiguredChannels = YouTubeChannel.HasConfiguredSavedChannels(config.SavedItems);
                var perChannel = config.ShowRootFoldersAtTopLevel && hasConfiguredChannels;
                var users = _userManager.GetUserList(new UserQuery()) ?? Array.Empty<User>();

                foreach (var user in users)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var userEnabled = !_userManager.GetUserPolicy(user).IsDisabled;
                        // Profiles survive a restart while their in-memory videos reload.
                        // Only the generic provider ID is saved in the user's layout.
                        var combined = userEnabled && config.ShowLatestYouTubeOnHome
                            && (hasConfiguredChannels || PersonalYouTubeJobs.Current?.HasPersonalChannels(user.Id) == true);
                        await SyncUserAsync(
                                user,
                                perChannel && userEnabled,
                                combined,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Write(
                            $"[YT] Home row sync failed for user {user.Name}: {ex.Message}");
                    }
                }
            }
            finally
            {
                _syncGate.Release();
            }
        }

        private async Task SyncUserAsync(
            User user,
            bool perChannel,
            bool combined,
            CancellationToken cancellationToken)
        {
            var homeSections = _userManager.GetHomeSections(user.InternalId, cancellationToken);
            var current = homeSections?.Sections;

            // On 4.10 the REST save path first materializes Emby's implicit
            // default sections. Calling AddHomeSection directly while this list
            // is empty would instead turn the first plugin row into the user's
            // complete saved layout and make the implicit defaults disappear.
            if (current == null || current.Length == 0)
            {
                PluginLog.Write(
                    $"[YT] Home row sync skipped for user {user.Name}: HomeSections are still implicit/empty.");
                return;
            }

            IReadOnlyList<Folder>? roots = Array.Empty<Folder>();
            string? youtubeViewId = null;
            if (perChannel || combined)
            {
                roots = GetSavedChannelRoots(
                    user,
                    perChannel,
                    out youtubeViewId);
                if (roots == null)
                {
                    // A configured channel can temporarily be absent while Emby
                    // is refreshing the dynamic channel tree. Preserve existing
                    // managed rows until the post-refresh sync has authoritative
                    // roots instead of deleting them during that gap.
                    PluginLog.Write(
                        $"[YT] Home row sync deferred for user {user.Name}: saved channel roots are not materialized yet.");
                    return;
                }
            }

            var desired = roots
                .Select(BuildSection)
                .GroupBy(section => section.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToDictionary(section => section.Id, StringComparer.OrdinalIgnoreCase);
            if (combined && youtubeViewId != null)
                desired.Add(CombinedId, BuildCombinedSection(youtubeViewId));

            var managedGroups = current
                .Where(IsManaged)
                .GroupBy(section => section.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var duplicateDesiredGroups = managedGroups
                .Where(group => group.Count() > 1 && desired.ContainsKey(group.Key))
                .ToArray();

            // Emby treats section ids case-insensitively. If a damaged layout
            // already contains duplicate plugin-owned ids, Update cannot target
            // one copy. Remove those owned duplicates and recreate exactly one
            // desired row rather than silently hiding them in a dictionary.
            foreach (var group in duplicateDesiredGroups)
            {
                await InvokeMutationAsync(
                        _deleteHomeSections!,
                        user.InternalId,
                        new[] { group.Key },
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var duplicateDesiredIds = duplicateDesiredGroups
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var managed = managedGroups
                .Where(group => !duplicateDesiredIds.Contains(group.Key))
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.OrdinalIgnoreCase);

            var added = 0;
            var updated = 0;
            var removed = duplicateDesiredGroups.Sum(group => group.Count());
            foreach (var pair in desired.OrderBy(pair => pair.Value.Name, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!managed.TryGetValue(pair.Key, out var existing))
                {
                    await InvokeMutationAsync(
                            _addHomeSection!,
                            user.InternalId,
                            pair.Value,
                            cancellationToken)
                        .ConfigureAwait(false);
                    added++;
                }
                else if (NeedsUpdate(existing, pair.Value))
                {
                    var update = ApplyManagedValues(existing, pair.Value);
                    await InvokeMutationAsync(
                            _updateHomeSection!,
                            user.InternalId,
                            update,
                            cancellationToken)
                        .ConfigureAwait(false);
                    updated++;
                }
            }

            // Delete only ids carrying the plugin ownership prefix, and only
            // after every desired create/update succeeded. Manual rows remain
            // untouched even when they use the same ParentId or display name.
            var staleIds = managed.Keys
                .Where(id => !desired.ContainsKey(id))
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (staleIds.Length > 0)
            {
                await InvokeMutationAsync(
                        _deleteHomeSections!,
                        user.InternalId,
                        staleIds,
                        cancellationToken)
                    .ConfigureAwait(false);

                removed += managedGroups
                    .Where(group => staleIds.Contains(group.Key, StringComparer.OrdinalIgnoreCase))
                    .Sum(group => group.Count());
            }

            var latestMediaBlockFiltered = 0;
            var latestMediaBlockRestored = 0;
            if (desired.Count > 0 && youtubeViewId != null)
            {
                latestMediaBlockFiltered = await FilterLatestMediaBlocksAsync(
                        user,
                        youtubeViewId,
                        desired,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (!perChannel && !combined)
            {
                latestMediaBlockRestored = await RestoreLatestMediaBlockAsync(
                        user,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (added > 0
                || updated > 0
                || removed > 0
                || latestMediaBlockFiltered > 0
                || latestMediaBlockRestored > 0)
            {
                PluginLog.Write(
                    $"[YT] Home rows synchronized for user {user.Name}: "
                    + $"added={added}, updated={updated}, removed={removed}, "
                    + $"latestMediaBlockFiltered={latestMediaBlockFiltered}, "
                    + $"latestMediaBlockRestored={latestMediaBlockRestored}.");
            }
        }

        /// <summary>
        /// Returns null when saved channel inputs exist but their dynamic root
        /// items have not been materialized yet. An empty list is authoritative
        /// when the user has no YouTube view/access or no channels are configured.
        /// </summary>
        private IReadOnlyList<Folder>? GetSavedChannelRoots(
            User user,
            bool perChannel,
            out string? youtubeViewId)
        {
            youtubeViewId = null;
            // With dynamic children disabled Emby returns the YouTube Channel
            // object itself. With them enabled, it replaces that Channel with
            // its root folders. We need both calls: the first gives us the
            // authoritative provider id, the second gives us its children.
            var topLevelViews = GetUserViews(user.InternalId, allowDynamicChildren: false);
            var youtubeCandidates = topLevelViews
                .OfType<Channel>()
                .Where(view => YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channelManager, view))
                .ToArray();

            // No provider view means this user does not currently have access;
            // stale managed rows should therefore be removed.
            if (youtubeCandidates.Length == 0)
                return Array.Empty<Folder>();

            var dynamicViews = GetUserViews(user.InternalId, allowDynamicChildren: true);
            var youtubeView = youtubeCandidates.FirstOrDefault(candidate =>
                    dynamicViews.Any(view =>
                        view.ParentId == candidate.InternalId
                        && YouTubeChannel.IsSavedChannelRootExternalId(view.ExternalId)))
                ?? youtubeCandidates[0];

            youtubeViewId = youtubeView.GetClientId();

            // With only Latest enabled, the provider is the My Media tile.
            // Its channel folders are not top-level views in this mode.
            if (!perChannel)
                return Array.Empty<Folder>();

            var roots = dynamicViews
                .Where(view =>
                    view.ParentId == youtubeView.InternalId
                    && YouTubeChannel.IsSavedChannelRootExternalId(view.ExternalId))
                .GroupBy(view => view.ExternalId, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(view => view.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(view => view.ExternalId, StringComparer.Ordinal)
                .ToArray();

            if (roots.Length == 0)
                return null;

            return roots;
        }

        internal Channel? DefaultLatestRoot(User user, CancellationToken token)
        {
            if (_userManager.GetHomeSections(user.InternalId, token)?.Sections is { Length: > 0 })
                return null;
            return GetUserViews(user.InternalId, allowDynamicChildren: false).OfType<Channel>()
                .FirstOrDefault(view => YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channelManager, view));
        }

        private Folder[] GetUserViews(
            long userId,
            bool allowDynamicChildren) =>
            _userViewManager.GetUserViews(new UserViewQuery
            {
                UserId = userId,
                IncludeExternalContent = true,
                AllowDynamicChildren = allowDynamicChildren,
                IncludeLiveTVView = false,
                IncludeHidden = false
            }) ?? Array.Empty<Folder>();

        private static bool AreDesiredRowsReady(
            IEnumerable<ContentSection> current,
            IReadOnlyDictionary<string, ContentSection> desired)
        {
            var sections = current.ToArray();
            return desired.All(pair =>
            {
                var live = sections
                    .Where(section => string.Equals(
                        section.Id,
                        pair.Key,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                return live.Length == 1 && !NeedsUpdate(live[0], pair.Value);
            });
        }

        private async Task<int> FilterLatestMediaBlocksAsync(
            User user,
            string youtubeViewId,
            IReadOnlyDictionary<string, ContentSection> desired,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(youtubeViewId)
                || !TryLoadLatestMediaBlockFilterState(user, out var state))
            {
                return 0;
            }

            // latestmediablock expands one row per top-level user view. Adding
            // only the provider id to ExcludedFolders removes Emby's mixed
            // "Latest YouTube" expansion while preserving its movie/TV rows.
            var current = GetCurrentSections(user, cancellationToken);
            if (!AreDesiredRowsReady(current, desired))
            {
                PluginLog.Write(
                    $"[YT] Automatic mixed YouTube latest row left unchanged for user {user.Name}: "
                    + "not all managed rows are present in the HomeSections readback.");
                return 0;
            }

            var withoutId = current.Count(section =>
                IsLatestMediaBlock(section) && string.IsNullOrWhiteSpace(section.Id));
            if (withoutId > 0)
            {
                PluginLog.Write(
                    $"[YT] Automatic latest-media filtering skipped {withoutId} block(s) "
                    + $"without an id for user {user.Name}.");
            }

            var filtered = 0;
            var groups = current
                .Where(section =>
                    IsLatestMediaBlock(section) && !string.IsNullOrWhiteSpace(section.Id))
                .GroupBy(section => section.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Count() != 1)
                {
                    PluginLog.Write(
                        $"[YT] Automatic latest-media block left unchanged for user {user.Name}: "
                        + $"id {group.Key} occurs {group.Count()} times.");
                    continue;
                }

                var section = group.First();
                var entry = state.Entries.FirstOrDefault(candidate => string.Equals(
                    candidate.SectionId,
                    section.Id,
                    StringComparison.OrdinalIgnoreCase));
                var excluded = GetRuntimeStringArray(section, "ExcludedFolders")
                    ?? Array.Empty<string>();
                var providerAlreadyExcluded = ContainsFolderId(
                    excluded,
                    youtubeViewId);
                var providerOwnedByPlugin = entry != null
                    && ContainsFolderId(
                        entry.AddedExcludedFolderIds,
                        youtubeViewId);

                // A pre-existing exclusion belongs to the user or another
                // layout tool. Do not journal it and therefore never undo it.
                if (providerAlreadyExcluded)
                    continue;

                var stateChanged = false;
                if (entry == null)
                {
                    entry = new LatestMediaBlockFilterEntry
                    {
                        SectionId = section.Id,
                        SavedAtUtc = DateTime.UtcNow
                    };
                    state.Entries.Add(entry);
                    stateChanged = true;
                }
                if (!providerOwnedByPlugin)
                {
                    entry.AddedExcludedFolderIds.Add(youtubeViewId);
                    stateChanged = true;
                }

                // Journal ownership before UpdateHomeSection. A crash between
                // these operations is convergent: the next sync re-applies the
                // missing id, while disabling can remove only journalled ids.
                if (stateChanged && !TrySaveLatestMediaBlockFilterState(user, state))
                    return filtered;

                var updatedExcluded = AppendFolderId(excluded, youtubeViewId);
                SetRequiredRuntimeProperty(section, "ExcludedFolders", updatedExcluded);
                await InvokeMutationAsync(
                        _updateHomeSection!,
                        user.InternalId,
                        section,
                        cancellationToken)
                    .ConfigureAwait(false);

                var readback = GetCurrentSections(user, cancellationToken)
                    .Where(candidate => string.Equals(
                        candidate.Id,
                        section.Id,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (readback.Length != 1
                    || !IsLatestMediaBlock(readback[0])
                    || !ContainsFolderId(
                        GetRuntimeStringArray(readback[0], "ExcludedFolders")
                            ?? Array.Empty<string>(),
                        youtubeViewId))
                {
                    throw new InvalidOperationException(
                        "Emby did not retain the YouTube exclusion on exactly one latest-media block.");
                }

                PluginLog.Write(
                    $"[YT] Filtered automatic mixed YouTube latest row for user {user.Name}: "
                    + $"block={section.Id}, provider={youtubeViewId}.");
                filtered++;
            }

            return filtered;
        }

        private async Task<int> RestoreLatestMediaBlockAsync(
            User user,
            CancellationToken cancellationToken)
        {
            if (!TryLoadLatestMediaBlockFilterState(user, out var state)
                || state.Entries.Count == 0)
            {
                return 0;
            }

            var restored = 0;
            foreach (var entry in state.Entries.ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sameId = GetCurrentSections(user, cancellationToken)
                    .Where(section => string.Equals(
                        section.Id,
                        entry.SectionId,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (sameId.Length == 0)
                {
                    // The user removed the mutation target. Dropping only our
                    // obsolete journal entry must not recreate that section.
                    state.Entries.Remove(entry);
                    if (!TrySaveLatestMediaBlockFilterState(user, state))
                        return restored;
                    continue;
                }
                if (sameId.Length != 1 || !IsLatestMediaBlock(sameId[0]))
                {
                    PluginLog.Write(
                        $"[YT] Automatic latest-media restore deferred for user {user.Name}: "
                        + $"id {entry.SectionId} is duplicated or has changed type.");
                    continue;
                }

                var section = sameId[0];
                var currentExcluded = GetRuntimeStringArray(section, "ExcludedFolders")
                    ?? Array.Empty<string>();
                var ownedIds = entry.AddedExcludedFolderIds
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var restoredExcluded = currentExcluded
                    .Where(id => !ownedIds.Contains(id))
                    .ToArray();

                // A crash after Update but before journal cleanup lands here.
                // Nothing remains to mutate, so only clear the stale marker.
                if (restoredExcluded.Length == currentExcluded.Length)
                {
                    state.Entries.Remove(entry);
                    if (!TrySaveLatestMediaBlockFilterState(user, state))
                        return restored;
                    continue;
                }

                SetRequiredRuntimeProperty(section, "ExcludedFolders", restoredExcluded);
                await InvokeMutationAsync(
                        _updateHomeSection!,
                        user.InternalId,
                        section,
                        cancellationToken)
                    .ConfigureAwait(false);

                var readback = GetCurrentSections(user, cancellationToken)
                    .Where(candidate => string.Equals(
                        candidate.Id,
                        entry.SectionId,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var readbackExcluded = readback.Length == 1
                    ? GetRuntimeStringArray(readback[0], "ExcludedFolders")
                        ?? Array.Empty<string>()
                    : Array.Empty<string>();
                if (readback.Length != 1
                    || !IsLatestMediaBlock(readback[0])
                    || readbackExcluded.Any(ownedIds.Contains)
                    || !readbackExcluded.SequenceEqual(
                        restoredExcluded,
                        StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "Emby did not remove only the plugin-owned latest-media exclusions.");
                }

                state.Entries.Remove(entry);
                if (!TrySaveLatestMediaBlockFilterState(user, state))
                    return restored + 1;

                PluginLog.Write(
                    $"[YT] Restored automatic mixed YouTube latest row for user {user.Name}: "
                    + $"block={entry.SectionId}, removedExclusions={ownedIds.Count}.");
                restored++;
            }

            return restored;
        }

        private ContentSection[] GetCurrentSections(
            User user,
            CancellationToken cancellationToken) =>
            _userManager.GetHomeSections(user.InternalId, cancellationToken)?.Sections
            ?? Array.Empty<ContentSection>();

        private static MethodInfo? FindSectionMutation(string name, Type payloadType)
        {
            return typeof(IUserManager)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(method =>
                {
                    if (!string.Equals(method.Name, name, StringComparison.Ordinal))
                        return false;

                    var parameters = method.GetParameters();
                    return parameters.Length == 3
                           && parameters[0].ParameterType == typeof(long)
                           && parameters[1].ParameterType == payloadType
                           && parameters[2].ParameterType == typeof(CancellationToken);
                });
        }

        private async Task InvokeMutationAsync(
            MethodInfo method,
            long userId,
            object payload,
            CancellationToken cancellationToken)
        {
            object? result;
            try
            {
                result = method.Invoke(
                    _userManager,
                    new[] { (object)userId, payload, cancellationToken });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw new InvalidOperationException(
                    $"Emby {method.Name} failed: {ex.InnerException.Message}",
                    ex.InnerException);
            }

            if (result is Task task)
                await task.ConfigureAwait(false);
        }

    }
}
