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
        private readonly MethodInfo? _moveHomeSections;
        private readonly SemaphoreSlim _syncGate = new(1, 1);
        private int _unsupportedLogged;

        private sealed record AggregateFolderContext(
            HashSet<string> AllViewIds,
            HashSet<string> YouTubeRootIds,
            string YouTubeViewId);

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
            _moveHomeSections = FindMoveHomeSections();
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
                    YouTubeChannel.LogPublic(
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
                        YouTubeChannel.LogPublic(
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
            // complete saved layout and make the legacy defaults disappear.
            if (current == null || current.Length == 0)
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Home row sync skipped for user {user.Name}: HomeSections are still implicit/empty.");
                return;
            }

            IReadOnlyList<Folder>? roots = Array.Empty<Folder>();
            AggregateFolderContext? aggregateContext = null;
            if (perChannel || combined)
            {
                roots = GetSavedChannelRoots(
                    user,
                    perChannel,
                    out aggregateContext);
                if (roots == null)
                {
                    // A configured channel can temporarily be absent while Emby
                    // is refreshing the dynamic channel tree. Preserve existing
                    // managed rows until the post-refresh sync has authoritative
                    // roots instead of deleting them during that gap.
                    YouTubeChannel.LogPublic(
                        $"[YT] Home row sync deferred for user {user.Name}: saved channel roots are not materialized yet.");
                    return;
                }
            }

            var desired = roots
                .Select(BuildSection)
                .GroupBy(section => section.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToDictionary(section => section.Id, StringComparer.OrdinalIgnoreCase);
            if (combined && aggregateContext != null)
                desired.Add(CombinedId, BuildCombinedSection(aggregateContext.YouTubeViewId));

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

            var aggregateSuppressed = 0;
            var aggregateRestored = 0;
            var latestMediaBlockFiltered = 0;
            var latestMediaBlockRestored = 0;
            if (desired.Count > 0 && aggregateContext != null)
            {
                aggregateSuppressed = await SuppressLegacyAggregateAsync(
                        user,
                        aggregateContext,
                        desired,
                        cancellationToken)
                    .ConfigureAwait(false);
                latestMediaBlockFiltered = await FilterLatestMediaBlocksAsync(
                        user,
                        aggregateContext,
                        desired,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (!perChannel && !combined)
            {
                aggregateRestored = await RestoreLegacyAggregateAsync(
                        user,
                        cancellationToken)
                    .ConfigureAwait(false);
                latestMediaBlockRestored = await RestoreLatestMediaBlockAsync(
                        user,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (added > 0
                || updated > 0
                || removed > 0
                || aggregateSuppressed > 0
                || aggregateRestored > 0
                || latestMediaBlockFiltered > 0
                || latestMediaBlockRestored > 0)
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Home rows synchronized for user {user.Name}: "
                    + $"added={added}, updated={updated}, removed={removed}, "
                    + $"aggregateSuppressed={aggregateSuppressed}, "
                    + $"aggregateRestored={aggregateRestored}, "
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
            out AggregateFolderContext? aggregateContext)
        {
            aggregateContext = null;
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

            // The legacy aggregate was created from the REST /Views surface,
            // whose UserViewQuery includes Live TV by default. Build its exact
            // comparison domain separately; excluding Live TV here makes an
            // otherwise exact ExcludedFolders set fail the strict matcher.
            var aggregateViews = GetUserViews(
                user.InternalId,
                allowDynamicChildren: true,
                includeLiveTvView: true);
            var allViewIds = aggregateViews
                .Select(view => view.GetClientId())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var youtubeRootIds = aggregateViews
                .Where(view => view.ParentId == youtubeView.InternalId || view.InternalId == youtubeView.InternalId)
                .Select(view => view.GetClientId())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            aggregateContext = new AggregateFolderContext(
                allViewIds,
                youtubeRootIds,
                youtubeView.GetClientId());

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
            bool allowDynamicChildren,
            bool includeLiveTvView = false) =>
            _userViewManager.GetUserViews(new UserViewQuery
            {
                UserId = userId,
                IncludeExternalContent = true,
                AllowDynamicChildren = allowDynamicChildren,
                IncludeLiveTVView = includeLiveTvView,
                IncludeHidden = false
            }) ?? Array.Empty<Folder>();

        private async Task<int> SuppressLegacyAggregateAsync(
            User user,
            AggregateFolderContext context,
            IReadOnlyDictionary<string, ContentSection> desired,
            CancellationToken cancellationToken)
        {
            // Re-read after all managed creates/updates. A section that was
            // renamed or otherwise changed concurrently must not be deleted
            // based on the stale snapshot taken at the start of this sync.
            var current = GetCurrentSections(user, cancellationToken);
            if (!AreDesiredRowsReady(current, desired))
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Legacy aggregate row left unchanged for user {user.Name}: "
                    + "not all managed rows are present in the HomeSections readback.");
                return 0;
            }

            var matches = current
                .Select((section, index) => (Section: section, Index: index))
                .Where(match => IsStrictLegacyAggregate(match.Section, context))
                .ToArray();
            if (matches.Length == 0)
            {
                LogLegacyAggregateNoMatch(user, current, context);
                return 0;
            }
            if (matches.Length > 1)
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Legacy aggregate row left unchanged for user {user.Name}: "
                    + $"{matches.Length} strict matches are ambiguous.");
                return 0;
            }

            var candidate = matches[0];
            var duplicateIdCount = current.Count(section => string.Equals(
                section.Id,
                candidate.Section.Id,
                StringComparison.OrdinalIgnoreCase));
            if (duplicateIdCount != 1)
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Legacy aggregate row left unchanged for user {user.Name}: "
                    + $"id {candidate.Section.Id} occurs {duplicateIdCount} times.");
                return 0;
            }

            if (!TryLoadAggregateBackup(user, out var existingBackup, out _))
                return 0;
            if (existingBackup != null)
            {
                if (!string.Equals(
                        existingBackup.SectionId,
                        candidate.Section.Id,
                        StringComparison.OrdinalIgnoreCase))
                {
                    YouTubeChannel.LogPublic(
                        $"[YT] Legacy aggregate row left unchanged for user {user.Name}: "
                        + "a different aggregate id is already backed up.");
                    return 0;
                }
                if (!MatchesAggregateSnapshot(candidate.Section, existingBackup))
                {
                    YouTubeChannel.LogPublic(
                        $"[YT] Legacy aggregate row left unchanged for user {user.Name}: "
                        + "the live section differs from its existing backup.");
                    return 0;
                }
            }
            else if (!TryStoreAggregateBackup(user, candidate.Section, candidate.Index))
            {
                // Never delete a row unless its complete runtime ContentSection
                // was durably saved first.
                return 0;
            }

            await InvokeMutationAsync(
                    _deleteHomeSections!,
                    user.InternalId,
                    new[] { candidate.Section.Id },
                    cancellationToken)
                .ConfigureAwait(false);

            if (GetCurrentSections(user, cancellationToken).Any(section => string.Equals(
                    section.Id,
                    candidate.Section.Id,
                    StringComparison.OrdinalIgnoreCase)))
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Legacy aggregate row remained present for user {user.Name}; "
                    + "the durable backup was retained and no suppression was reported.");
                return 0;
            }

            YouTubeChannel.LogPublic(
                $"[YT] Suppressed legacy aggregate latest row for user {user.Name}: "
                + $"{candidate.Section.Id} (original index {candidate.Index}).");
            return 1;
        }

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

        private async Task<int> RestoreLegacyAggregateAsync(
            User user,
            CancellationToken cancellationToken)
        {
            if (!TryLoadAggregateBackup(user, out var backup, out var section)
                || backup == null
                || section == null)
                return 0;

            var current = GetCurrentSections(user, cancellationToken);
            var sameId = current.Where(section => string.Equals(
                    section.Id,
                    backup.SectionId,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (sameId.Length == 1)
            {
                // The delete may have failed after the durable backup, or the
                // user may have reused/edited that id. In either case the live
                // row wins and must never be overwritten.
                TryRemoveAggregateBackup(user);
                return 0;
            }
            if (sameId.Length > 1)
            {
                YouTubeChannel.LogPublic(
                    $"[YT] Aggregate restore deferred for user {user.Name}: "
                    + $"original id {backup.SectionId} occurs {sameId.Length} times.");
                return 0;
            }

            if (current.Any(HasLegacyAggregateShape))
            {
                // Another tool or the user already restored an equivalent
                // aggregate under a new id. Avoid creating a duplicate, but
                // retain our original snapshot instead of discarding it based
                // on a row we do not own.
                YouTubeChannel.LogPublic(
                    $"[YT] Aggregate restore deferred for user {user.Name}: "
                    + "a similar row with another id already exists.");
                return 0;
            }

            await InvokeMutationAsync(
                    _addHomeSection!,
                    user.InternalId,
                    section,
                    cancellationToken)
                .ConfigureAwait(false);

            var restoredSections = GetCurrentSections(user, cancellationToken);
            var restored = restoredSections
                .Select((candidate, index) => (Section: candidate, Index: index))
                .Where(candidate => string.Equals(
                    candidate.Section.Id,
                    backup.SectionId,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (restored.Length != 1 || !MatchesAggregateSnapshot(restored[0].Section, backup))
            {
                throw new InvalidOperationException(
                    "Emby did not retain exactly one unchanged aggregate HomeSection after restore.");
            }

            var restoredIndex = restored[0].Index;
            var targetIndex = Math.Min(backup.OriginalIndex, restoredSections.Length - 1);
            if (_moveHomeSections != null && restoredIndex != targetIndex)
            {
                await InvokeMoveAsync(
                        user.InternalId,
                        backup.SectionId,
                        targetIndex,
                        cancellationToken)
                    .ConfigureAwait(false);
                var moved = GetCurrentSections(user, cancellationToken)
                    .Select((candidate, index) => (Section: candidate, Index: index))
                    .Where(candidate => string.Equals(
                        candidate.Section.Id,
                        backup.SectionId,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (moved.Length != 1
                    || moved[0].Index != targetIndex
                    || !MatchesAggregateSnapshot(moved[0].Section, backup))
                {
                    throw new InvalidOperationException(
                        "Emby did not retain the aggregate section at its restored position.");
                }
                restoredIndex = moved[0].Index;
            }

            TryRemoveAggregateBackup(user);
            YouTubeChannel.LogPublic(
                $"[YT] Restored legacy aggregate latest row for user {user.Name}: "
                + $"{backup.SectionId} (original index {backup.OriginalIndex}, restored index {restoredIndex}).");
            return 1;
        }

        private async Task<int> FilterLatestMediaBlocksAsync(
            User user,
            AggregateFolderContext context,
            IReadOnlyDictionary<string, ContentSection> desired,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(context.YouTubeViewId)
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
                YouTubeChannel.LogPublic(
                    $"[YT] Automatic mixed YouTube latest row left unchanged for user {user.Name}: "
                    + "not all managed rows are present in the HomeSections readback.");
                return 0;
            }

            var withoutId = current.Count(section =>
                IsLatestMediaBlock(section) && string.IsNullOrWhiteSpace(section.Id));
            if (withoutId > 0)
            {
                YouTubeChannel.LogPublic(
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
                    YouTubeChannel.LogPublic(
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
                    context.YouTubeViewId);
                var providerOwnedByPlugin = entry != null
                    && ContainsFolderId(
                        entry.AddedExcludedFolderIds,
                        context.YouTubeViewId);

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
                    entry.AddedExcludedFolderIds.Add(context.YouTubeViewId);
                    stateChanged = true;
                }

                // Journal ownership before UpdateHomeSection. A crash between
                // these operations is convergent: the next sync re-applies the
                // missing id, while disabling can remove only journalled ids.
                if (stateChanged && !TrySaveLatestMediaBlockFilterState(user, state))
                    return filtered;

                var updatedExcluded = AppendFolderId(excluded, context.YouTubeViewId);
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
                        context.YouTubeViewId))
                {
                    throw new InvalidOperationException(
                        "Emby did not retain the YouTube exclusion on exactly one latest-media block.");
                }

                YouTubeChannel.LogPublic(
                    $"[YT] Filtered automatic mixed YouTube latest row for user {user.Name}: "
                    + $"block={section.Id}, provider={context.YouTubeViewId}.");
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
                    YouTubeChannel.LogPublic(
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

                YouTubeChannel.LogPublic(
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

        private static bool IsStrictLegacyAggregate(
            ContentSection section,
            AggregateFolderContext context)
        {
            if (!HasLegacyAggregateShape(section)
                || context.AllViewIds.Count == 0
                || context.YouTubeRootIds.Count == 0)
            {
                return false;
            }

            var excluded = GetRuntimeStringArray(section, "ExcludedFolders");
            if (excluded == null || excluded.Length == 0)
                return false;

            var excludedSet = excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (excludedSet.Overlaps(context.YouTubeRootIds))
                return false;

            var nonYouTubeViewIds = context.AllViewIds
                .Where(id => !context.YouTubeRootIds.Contains(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Extra ids can be stale, hidden, or no longer materialized. They
            // only narrow the row and are safe to tolerate. Every current
            // non-YouTube view must still be excluded, and the overlap guard
            // above still rejects every current YouTube channel root.
            return nonYouTubeViewIds.Count > 0
                   && nonYouTubeViewIds.IsSubsetOf(excludedSet);
        }

        private static void LogLegacyAggregateNoMatch(
            User user,
            IEnumerable<ContentSection> sections,
            AggregateFolderContext context)
        {
            var candidates = sections
                .Where(section =>
                    string.Equals(section.Name, LegacyAggregateName, StringComparison.Ordinal)
                    || string.Equals(
                        GetRuntimeString(section, "CustomName"),
                        LegacyAggregateName,
                        StringComparison.Ordinal))
                .ToArray();
            if (candidates.Length == 0)
                return;

            var expectedExcluded = context.AllViewIds
                .Where(id => !context.YouTubeRootIds.Contains(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates)
            {
                var excluded = (GetRuntimeStringArray(candidate, "ExcludedFolders")
                        ?? Array.Empty<string>())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var customName = GetRuntimeString(candidate, "CustomName");
                var customNameState = string.IsNullOrWhiteSpace(customName)
                    ? "missing"
                    : string.Equals(customName, LegacyAggregateName, StringComparison.Ordinal)
                        ? "match"
                        : "different";

                YouTubeChannel.LogPublic(
                    $"[YT] Legacy aggregate candidate did not match for user {user.Name}: "
                    + $"id={candidate.Id}, shapeMatch={HasLegacyAggregateShape(candidate)}, "
                    + $"customName={customNameState}, excluded={excluded.Count}, "
                    + $"expectedExcluded={expectedExcluded.Count}, "
                    + $"missingExpected={expectedExcluded.Except(excluded).Count()}, "
                    + $"unexpectedExcluded={excluded.Except(expectedExcluded).Count()}, "
                    + $"excludedYouTubeRoots={excluded.Intersect(context.YouTubeRootIds).Count()}.");
            }
        }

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

        private static MethodInfo? FindMoveHomeSections() =>
            typeof(IUserManager).GetMethod(
                "MoveHomeSections",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: new[]
                {
                    typeof(long),
                    typeof(string[]),
                    typeof(int),
                    typeof(CancellationToken)
                },
                modifiers: null);

        private async Task InvokeMoveAsync(
            long userId,
            string sectionId,
            int newIndex,
            CancellationToken cancellationToken)
        {
            object? result;
            try
            {
                result = _moveHomeSections!.Invoke(
                    _userManager,
                    new object[] { userId, new[] { sectionId }, newIndex, cancellationToken });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw new InvalidOperationException(
                    $"Emby MoveHomeSections failed: {ex.InnerException.Message}",
                    ex.InnerException);
            }

            if (result is Task task)
                await task.ConfigureAwait(false);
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
