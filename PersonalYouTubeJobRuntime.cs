using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;

namespace Emby.YouTubePlugin;

internal static class PersonalYouTubeJobRuntime
{
    // Turning the alpha off stops downloads. Native account removal and
    // recovery of outstanding deletions still have to run.
    internal static PersonalYouTubeJobs StartCleanup(string directory, ILibraryManager library, IUserManager users)
    {
        var lifecycle = new PersonalYouTubeLifecycle(directory, library, users);
        var jobs = new PersonalYouTubeJobs(directory, (_, _, _) => throw new InvalidOperationException("Refresh disabled."),
            lifecycle.CleanupAsync);
        try
        {
            if (File.Exists(Path.Combine(directory, "restore-media.request")) && PersonalYouTubeStorageBudget.VolumeAvailable(directory))
                lifecycle.VerifyRestore();
            PersonalYouTubeToolProcess.KillAbandoned(directory);
            jobs.ObserveAccounts(users, cleanupOnly: true);
            jobs.Recover();
            return jobs;
        }
        catch { jobs.Dispose(); throw; }
    }
    // Production profiles only publish in-memory channel metadata. Keep
    // retirement of old native libraries separate from the new catalog.
    internal static PersonalYouTubeJobs Start(string directory, ILibraryManager library,
        PluginConfiguration configuration, IUserManager users, HttpClient? catalogClient = null)
    {
        var lifecycle = new PersonalYouTubeLifecycle(directory, library, users);
        var store = new PersonalYouTubeStore(directory);
        var catalog = new PersonalYouTubeCatalog(store, catalogClient) { ServerApiKey = () => configuration.ApiKey };
        var remote = new PersonalYouTubeRemote(store, catalog, configuration, users) {
            ImageClient = catalogClient, Tv = PersonalYouTubeTv.Create(directory, configuration, catalogClient)
        };
        var jobs = new PersonalYouTubeJobs(directory, (_, _, _) => throw new InvalidOperationException(),
            lifecycle.CleanupAsync, (_, _) => false) { Catalog = catalog, Remote = remote };
        PersonalYouTubeJobs.Current = jobs;
        try
        {
            PersonalYouTubeToolProcess.KillAbandoned(directory);
            jobs.ObserveAccounts(users);
            jobs.Recover();
            return jobs;
        }
        catch { jobs.Dispose(); throw; }
    }

    // Legacy local-library verification fixtures only.
    internal static PersonalYouTubeJobs StartLocalFixture(string directory, ILibraryManager library, IFileSystem files,
        PluginConfiguration configuration, HttpClient? catalogClient = null, IUserManager? users = null)
    {
        var lifecycle = new PersonalYouTubeLifecycle(directory, library, users);
        var catalog = new PersonalYouTubeCatalog(new(directory), catalogClient) {
            ServerApiKey = () => configuration.ApiKey
        };
        string? toolVersions = null;
        var jobs = new PersonalYouTubeJobs(directory, async (snapshot, progress, token) => {
            var owner = users?.GetUserById(snapshot.OwnerUserId.ToString("N"));
            if(users != null && (owner == null || owner.Policy.IsDisabled))
                throw new InvalidOperationException("Personal account unavailable.");
            if(!PersonalYouTubeNativeCreationHook.Snapshot().Installed || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed
                || !PersonalYouTubeItemListGate.Snapshot().Installed)
                throw new InvalidOperationException("Personal server controls unavailable.");
            if(!PersonalYouTubeStorageBudget.VolumeAvailable(directory)) throw new PersonalYouTubeJobFailure("StorageUnavailable");
            PersonalYouTubeInitialRefresh.Result? result;
            using(await PersonalYouTubeStorageBudget.EnterAsync(directory, token).ConfigureAwait(false))
            {
                progress("Cleaning", 0, 0);
                await lifecycle.CleanupAsync(snapshot.OwnerUserId, token).ConfigureAwait(false);
                lifecycle.DeleteStaging(snapshot.OwnerUserId, snapshot.CollectionId, snapshot.GenerationId);
                result = lifecycle.ReadActiveCancellable(snapshot, token);
            }
            if(result == null)
            {
                var versions = await PersonalYouTubeToolProcess.ProbeAsync(directory, configuration.PersonalYouTubeDownloaderPath,
                    configuration.PersonalYouTubeFfmpegPath, configuration.PersonalYouTubeNodePath, token).ConfigureAwait(false);
                var previous = Interlocked.CompareExchange(ref toolVersions, versions, null);
                if (previous != null && previous != versions) throw new PersonalYouTubeJobFailure("MediaToolsUnavailable");
                if(configuration.PersonalYouTubeMaxVideos is < 1 or > 10000 || configuration.PersonalYouTubeMaxVideoBytes is < 1024 or > 4294967296
                    || configuration.PersonalYouTubeMaxCollectionBytes < configuration.PersonalYouTubeMaxVideoBytes)
                    throw new PersonalYouTubeJobFailure("InvalidServerSettings");
                var refresh = new PersonalYouTubeInitialRefresh(directory, catalog,
                    new PersonalYouTubeVideoBuffer(directory, configuration.PersonalYouTubeDownloaderPath, configuration.PersonalYouTubeFfmpegPath, configuration.PersonalYouTubeNodePath),
                    new PersonalYouTubeNativePublisher(directory, library), files) {
                        Progress = progress,
                        Reserve = cancellation => PersonalYouTubeStorageBudget.ReserveAsync(directory, snapshot.OwnerUserId,
                            configuration.PersonalYouTubeMaxStorageBytes, configuration.PersonalYouTubeMaxCollectionBytes, cancellation),
                        Turn = async cancellation => await PersonalYouTubeStorageBudget.EnterAsync(directory, cancellation).ConfigureAwait(false)
                    };
                result = await refresh.RunPreparedAsync(snapshot, configuration.PersonalYouTubeMaxVideos, configuration.PersonalYouTubeMaxVideoBytes,
                    configuration.PersonalYouTubeMaxCollectionBytes, null, token).ConfigureAwait(false);
            }
            if(users != null)
            {
                using var lease = PersonalYouTubeTransferLease.EnterCancellable(directory, snapshot.OwnerUserId, token);
                if(!new PersonalYouTubeStore(directory).IsCurrent(snapshot)) throw new OperationCanceledException();
                owner = users.GetUserById(snapshot.OwnerUserId.ToString("N"));
                if(owner == null || owner.Policy.IsDisabled) throw new OperationCanceledException();
                var policy = users.GetUserPolicy(owner);
                if(!policy.EnableAllFolders && !policy.EnabledFolders.Contains(result.Root.ItemId.ToString("N"), StringComparer.OrdinalIgnoreCase))
                {
                    // Keep the existing folder policy and grant only this
                    // account access to its newly published native root.
                    var copy = System.Text.Json.JsonSerializer.Deserialize<MediaBrowser.Model.Users.UserPolicy>(System.Text.Json.JsonSerializer.Serialize(policy))!;
                    copy.EnabledFolders = copy.EnabledFolders.Append(result.Root.ItemId.ToString("N")).ToArray();
                    users.UpdateUserPolicy(owner.InternalId, copy);
                }
            }
            return result;
        }, lifecycle.CleanupAsync, (owner, status) => {
            var active = lifecycle.ReadActive(new PersonalYouTubeStore(directory).Prepare(owner));
            return active != null && active.Root.InternalId == status.LibraryId && active.Videos.Length == status.TotalVideos;
        }) { Catalog = catalog };
        PersonalYouTubeJobs.Current = jobs;
        try
        {
            if (users != null) jobs.ObserveAccounts(users);
            PersonalYouTubeToolProcess.KillAbandoned(directory);
            // A temporarily absent volume must not retire intact collections.
            if(PersonalYouTubeStorageBudget.VolumeAvailable(directory)) { lifecycle.RepairInterrupted(catalog.HasServerApiKey); SweepStaging(directory, lifecycle); }
            jobs.Recover();
        }
        catch { jobs.Dispose(); throw; }
        return jobs;
    }
    // Ready collections start no job, so staging left by a locked file or a
    // killed server is removed here. One owner's failure affects only them.
    private static void SweepStaging(string directory, PersonalYouTubeLifecycle lifecycle)
    {
        if(!Directory.Exists(directory)) return;
        var profiles = new PersonalYouTubeStore(directory);
        foreach(var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var owner)) continue;
            try { var view = profiles.Read(owner); lifecycle.DeleteStaging(owner, view.CollectionId, view.GenerationId); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
    }
}
