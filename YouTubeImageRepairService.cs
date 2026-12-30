using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using System.Collections.Concurrent;

namespace Emby.YouTubePlugin
{
    internal sealed class YouTubeImageRepairService : IDisposable
    {
        private readonly YouTubeSortNameRepairer _sortNameRepairer = new();
        private readonly ConcurrentDictionary<long, byte> _imageRepairsInFlight = new();

        private readonly ILibraryManager? _libraryManager;
        private readonly CancellationToken _lifetime;

        internal YouTubeImageRepairService(ILibraryManager? libraryManager, CancellationToken lifetime)
        {
            _libraryManager = libraryManager;
            _lifetime = lifetime;
        }

        internal void Start()
        {
            _sortNameRepairer.Start();
            AttachImageRepairHook();
            QueueExistingSortNameRepair("startup");
        }

        public void Dispose()
        {
            if (_libraryManager != null)
                _libraryManager.ItemUpdated -= OnItemUpdated;
            _sortNameRepairer.Dispose();
        }

        private void AttachImageRepairHook()
        {
            try
            {
                if (_libraryManager == null)
                {
                    YouTubeChannel.LogPublic("[YTIMG] LibraryManager not available; post-refresh image repair disabled.");
                    return;
                }

                _libraryManager.ItemUpdated += OnItemUpdated;
                YouTubeChannel.LogPublic("[YTIMG] Post-refresh image repair hook attached.");
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YTIMG] Failed to attach image repair hook: {ex.Message}");
            }
        }

        private void OnItemUpdated(object? sender, ItemChangeEventArgs e)
        {
            var item = e.Item;
            if (item == null)
                return;

            if (string.IsNullOrEmpty(YouTubeImageProvider.TryGetVideoId(item)))
                return;

            _sortNameRepairer.Enqueue(item);

            var itemId = item.InternalId;
            if (!_imageRepairsInFlight.TryAdd(itemId, 0))
                return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), _lifetime).ConfigureAwait(false);

                    if (item.HasImage(ImageType.Primary))
                        return;

                    if (!YouTubeImageProvider.EnsurePrimaryImage(item, "item updated"))
                        return;

                    // Don't write to library.db while a channel refresh is
                    // persisting items; concurrent writers make SQLite fail with
                    // "Busy: database is locked" on macOS Emby.
                    while (ChannelRefreshInvoker.IsRefreshInProgress)
                        await Task.Delay(TimeSpan.FromMilliseconds(500), _lifetime).ConfigureAwait(false);

                    _lifetime.ThrowIfCancellationRequested();
                    item.UpdateToRepository(ItemUpdateType.ImageUpdate);
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    YouTubeChannel.LogPublic($"[YTIMG] Post-refresh image repair failed for item {itemId}: {ex.Message}");
                }
                finally
                {
                    _imageRepairsInFlight.TryRemove(itemId, out _);
                }
            });
        }

        private void QueueExistingSortNameRepair(string reason)
        {
            var libraryManager = _libraryManager;
            if (libraryManager == null)
            {
                YouTubeChannel.LogPublic($"[YT] SortName repair library scan skipped ({reason}); LibraryManager not available.");
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), _lifetime).ConfigureAwait(false);

                    var items = libraryManager.GetItemList(new InternalItemsQuery());
                    var queued = _sortNameRepairer.Enqueue(items);
                    YouTubeChannel.LogPublic($"[YT] SortName repair queued {queued} existing YouTube items ({reason}).");
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    YouTubeChannel.LogPublic($"[YT] SortName repair library scan failed ({reason}): {ex.Message}");
                }
            });
        }
    }
}
