using MediaBrowser.Model.IO;
using NativeItem = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;

namespace Emby.YouTubePlugin;

// First publication orchestration. Scheduling, replacement of an active
// collection and crash recovery remain separate lifecycle work.
internal sealed class PersonalYouTubeInitialRefresh
{
    internal sealed record Result(NativeItem Root, NativeItem[] Videos, long ProfileRevision);
    private sealed class Gate { internal readonly SemaphoreSlim Semaphore = new(1, 1); internal int Users; }
    private static readonly Dictionary<string, Gate> Jobs = new(StringComparer.Ordinal);
    internal sealed record Selected(PersonalYouTubeCatalog.Page Page, PersonalYouTubeCatalog.Video Video);
    private readonly string _directory;
    private readonly PersonalYouTubeCatalog _catalog;
    private readonly PersonalYouTubeVideoBuffer _buffer;
    private readonly PersonalYouTubeNativePublisher _publisher;
    private readonly IFileSystem _files;
    internal Action<string, int, int>? Progress { get; set; }
    // The runtime supplies both. Fetching holds no server-wide turn.
    internal Func<CancellationToken, Task<PersonalYouTubeStorageBudget.Reservation>>? Reserve { get; set; }
    internal Func<CancellationToken, Task<IDisposable>>? Turn { get; set; }
    internal TimeSpan CatalogLimit { get; set; } = TimeSpan.FromMinutes(15);
    internal TimeSpan PublicationLimit { get; set; } = TimeSpan.FromMinutes(30);
    internal const int IdlePageLimit = 5;
    internal PersonalYouTubeInitialRefresh(string directory, PersonalYouTubeCatalog catalog,
        PersonalYouTubeVideoBuffer buffer, PersonalYouTubeNativePublisher publisher, IFileSystem files)
    { _directory = Path.GetFullPath(directory); _catalog = catalog; _buffer = buffer; _publisher = publisher; _files = files; }

    internal Task<Result> RunAsync(Guid owner, int maxVideos, long maxVideoBytes, long maxTotalBytes,
        PersonalYouTubeNativePublisher.PreparingLibrary? preparing, CancellationToken cancellationToken)
        => RunCoreAsync(owner, maxVideos, maxVideoBytes, maxTotalBytes, preparing, null, cancellationToken);
    internal Task<Result> RunPreparedAsync(PersonalYouTubeStore.Prepared snapshot, int maxVideos, long maxVideoBytes, long maxTotalBytes,
        PersonalYouTubeNativePublisher.PreparingLibrary? preparing, CancellationToken cancellationToken)
        => RunCoreAsync(snapshot.OwnerUserId, maxVideos, maxVideoBytes, maxTotalBytes, preparing, snapshot, cancellationToken);
    private async Task<Result> RunCoreAsync(Guid owner, int maxVideos, long maxVideoBytes, long maxTotalBytes,
        PersonalYouTubeNativePublisher.PreparingLibrary? preparing, PersonalYouTubeStore.Prepared? expected, CancellationToken cancellationToken)
    {
        if (owner == Guid.Empty || maxVideos is < 1 or > 10000 || maxTotalBytes < maxVideoBytes)
            throw new ArgumentException("Invalid personal refresh budget.");
        var name = _directory + "|" + owner.ToString("N");
        Gate? gate;
        lock (Jobs)
        {
            if (!Jobs.TryGetValue(name, out gate)) Jobs[name] = gate = new();
            gate.Users++;
        }
        var buffered = new List<PersonalYouTubeVideoBuffer.BufferedVideo>();
        var entered = false;
        PersonalYouTubeStorageBudget.Reservation? reservation = null;
        try
        {
            await PersonalYouTubeTransferLease.WaitForAdmission(gate.Semaphore, cancellationToken).ConfigureAwait(false);
            entered = true;
            var store = new PersonalYouTubeStore(_directory);
            var snapshot = expected ?? store.Prepare(owner);
            if(!store.IsCurrent(snapshot)) throw new OperationCanceledException("Personal refresh profile changed.");
            if (snapshot.Channels.Length == 0 || (snapshot.ApiKey == null && snapshot.HistoryLink == Guid.Empty && !_catalog.HasServerApiKey))
                throw new InvalidOperationException("Channels and a YouTube API key are required.");
            if(snapshot.Channels.Length > maxVideos) throw new InvalidOperationException("Video budget must allow at least one video per channel.");
            Progress?.Invoke("Fetching", 0, 0);
            var selected = await SelectAsync(snapshot, maxVideos, cancellationToken).ConfigureAwait(false);
            if (Reserve != null)
            {
                Progress?.Invoke("Queued", 0, 0);
                reservation = await Reserve(cancellationToken).ConfigureAwait(false);
                maxTotalBytes = Math.Min(maxTotalBytes, reservation.Allowance);
                if (!store.IsCurrent(snapshot)) throw new OperationCanceledException("Personal refresh profile changed.");
            }
            long total = 0;
            var downloaded = 0;
            foreach (var pair in selected)
            {
                var remaining = Math.Min(maxVideoBytes, maxTotalBytes - total);
                Progress?.Invoke("Buffering", downloaded, selected.Count);
                if (remaining < 1024) throw new PersonalYouTubeJobFailure("StorageBudgetExceeded");
                using var turn = Turn == null ? null : await Turn(cancellationToken).ConfigureAwait(false);
                reservation?.Require(1024);
                PersonalYouTubeVideoBuffer.BufferedVideo video;
                try { video = await _buffer.DownloadAsync(snapshot, pair.Value.Page, pair.Key, remaining, cancellationToken).ConfigureAwait(false); }
                // The collection, not the individual video, was the lower limit.
                catch (PersonalYouTubeJobFailure failure) when (failure.Code == "VideoTooLarge" && remaining < maxVideoBytes)
                { throw new PersonalYouTubeJobFailure("StorageBudgetExceeded"); }
                buffered.Add(video); total = checked(total + video.Bytes);
                downloaded++;
            }
            using var publication = Turn == null ? null : await Turn(cancellationToken).ConfigureAwait(false);
            if (!store.IsCurrent(snapshot)) throw new InvalidOperationException("Personal refresh profile changed.");
            // Every staged byte is copied once more into the native library.
            reservation?.Require(total);
            Progress?.Invoke("Publishing", downloaded, selected.Count);
            _publisher.Metadata = selected.ToDictionary(pair => pair.Key, pair => pair.Value.Video, StringComparer.Ordinal);
            preparing ??= _publisher.CreatePreparingLibraryCancellable(snapshot, "YouTube " + snapshot.GenerationId.ToString("N"), cancellationToken);
            // Native indexing decides when it honours this; the time also
            // allows a slow volume to hash and copy the whole collection.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(PublicationLimit + TimeSpan.FromSeconds(total / (4 * 1024 * 1024)));
            try
            {
                var ids = await _publisher.PublishInitialVideosAsync(snapshot, preparing, buffered.ToArray(), _files, limit.Token).ConfigureAwait(false);
                return new(preparing.Root, ids, snapshot.Revision);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            { throw new PersonalYouTubeJobFailure("PublicationTimeout"); }
        }
        finally
        {
            // One locked file must not keep the others or hide the result of
            // the job. Staging that remains is removed by the next cleanup.
            foreach (var video in buffered)
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    try { _buffer.Release(video); break; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    { if (attempt < 2) await Task.Delay(200, CancellationToken.None).ConfigureAwait(false); }
                }
            reservation?.Dispose();
            if (entered) gate.Semaphore.Release();
            lock (Jobs) if (--gate.Users == 0) Jobs.Remove(name);
        }
    }

    private sealed class Cursor
    {
        internal readonly string Channel;
        internal readonly Queue<Selected> Ready = new();
        internal readonly HashSet<string> Tokens = new(StringComparer.Ordinal);
        internal string? Token; internal bool Finished; internal int IdlePages;
        internal Cursor(string channel) => Channel = channel;
    }
    // Take the newest unused video from each channel in turn. Channels with
    // few videos leave their share to the others, and pages are only read
    // when needed, so a large channel does not fetch its whole history.
    internal async Task<Dictionary<string, Selected>> SelectAsync(PersonalYouTubeStore.Prepared snapshot, int maxVideos, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CatalogLimit);
        try
        {
            var selected = new Dictionary<string, Selected>(StringComparer.Ordinal);
            var cursors = snapshot.Channels.Select(channel => new Cursor(channel)).ToList();
            while (selected.Count < maxVideos && cursors.Count != 0)
            {
                foreach (var cursor in cursors)
                {
                    if (selected.Count >= maxVideos) break;
                    Selected? next;
                    while ((next = Unused(cursor, selected)) == null && !cursor.Finished)
                        await FillAsync(snapshot, cursor, selected, limit.Token).ConfigureAwait(false);
                    if (next != null) selected.Add(next.Video.Id, next);
                }
                cursors.RemoveAll(cursor => cursor.Finished && cursor.Ready.Count == 0);
            }
            if (selected.Count == 0) throw new PersonalYouTubeJobFailure("NoVideosFound");
            return selected;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new PersonalYouTubeJobFailure("YouTubeUnavailable"); }
    }
    private static Selected? Unused(Cursor cursor, Dictionary<string, Selected> selected)
    {
        while (cursor.Ready.TryDequeue(out var next)) if (!selected.ContainsKey(next.Video.Id)) return next;
        return null;
    }
    private async Task FillAsync(PersonalYouTubeStore.Prepared snapshot, Cursor cursor, Dictionary<string, Selected> selected, CancellationToken cancellationToken)
    {
        // Neither a repeated token nor endless new tokens may keep a job alive.
        if (!cursor.Tokens.Add(cursor.Token ?? "") || cursor.IdlePages >= IdlePageLimit)
            throw new PersonalYouTubeJobFailure("YouTubeCatalogIncomplete");
        var page = await _catalog.ReadPageAsync(snapshot, cursor.Channel, cursor.Token, cancellationToken).ConfigureAwait(false);
        foreach (var video in page.Videos) if (!selected.ContainsKey(video.Id)) cursor.Ready.Enqueue(new(page, video));
        cursor.IdlePages = cursor.Ready.Count == 0 ? cursor.IdlePages + 1 : 0;
        cursor.Token = page.NextPageToken;
        cursor.Finished = cursor.Token == null;
    }
}
