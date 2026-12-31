using MediaBrowser.Controller.Library;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeJobRuntime
{
    // Disabling personal channels stops metadata refresh. Native account removal and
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
    internal static PersonalYouTubeJobs Start(string directory, ILibraryManager library,
        PluginConfiguration configuration, IUserManager users, HttpClient? catalogClient = null)
    {
        var lifecycle = new PersonalYouTubeLifecycle(directory, library, users);
        var store = new PersonalYouTubeStore(directory);
        var catalog = new PersonalYouTubeCatalog(store, catalogClient) {
            ServerApiKey = () => configuration.ApiKey,
            History = catalogClient == null ? YouTubeHistory.Create(store, users) : null
        };
        var remote = new PersonalYouTubeRemote(store, catalog, configuration, users) {
            ImageClient = catalogClient, Tv = PersonalYouTubeTv.Create(directory, configuration, catalogClient)
        };
        var jobs = new PersonalYouTubeJobs(directory, (_, _, _) => throw new InvalidOperationException(),
            lifecycle.CleanupAsync) { Catalog = catalog, Remote = remote };
        PersonalYouTubeJobs.Current = jobs;
        try
        {
            PersonalYouTubeToolProcess.KillAbandoned(directory);
            jobs.ObserveAccounts(users);
            jobs.Recover();
            jobs.StartHistory();
            return jobs;
        }
        catch { jobs.Dispose(); throw; }
    }
}
