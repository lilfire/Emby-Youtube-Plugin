namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeSyncGate
{
    private static bool PrivateExportJob(object job)
    {
        if (JobReferences(job).Any(Private)) return true;
        var id = Number(Get(job, "Id"));
        return id > 0 && RawJobItems(id).Any(item => Private(Number(Get(item, "ItemId"))
            .ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
    private static void BeforeServerExport(object __0, string __1, string __3)
    {
        // This boundary also catches pre-existing Ready jobs and forged native
        // rows. Never let a provider re-open a private pathname or invoke a
        // direct-copy overload after the authenticated app writer was bypassed.
        if (!Installed() || PrivateExportJob(__0) || PrivateExportPath(__1) || PrivateExportPath(__3)) throw Missing();
    }
    private static bool PrivateExportPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri)) return uri.IsFile && PrivatePath(uri.LocalPath);
        return PrivatePath(path);
    }
    private static void BeforeServerExportDelete(object[] __args)
    {
        if (!Installed()) throw Missing();
        var job = __args.Single(value => value?.GetType().FullName == "MediaBrowser.Model.Sync.SyncJob");
        if (PrivateExportJob(job)) throw Missing();
    }
}
