using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

internal sealed partial class PersonalYouTubeStore
{
    private const int MaxListingBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan ListingLifetime = TimeSpan.FromDays(7);
    internal static bool FreshListing(DateTimeOffset fetchedAt)
    {
        var now = DateTimeOffset.UtcNow;
        return fetchedAt <= now && now - fetchedAt < ListingLifetime;
    }
    private string ListingDirectory(Guid owner) => Path.Combine(_root, "listings", owner.ToString("N"));
    private static string ListingFile(Guid generation, string channel) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{generation:N}/{channel}"))) + ".bin";

    // Bind cache format and membership independently of the plugin version
    // and profile revision. Reordering channels or changing keys keeps data.
    private static byte[] ListingContext(Prepared snapshot, string channel) => Encoding.UTF8.GetBytes(
        $"youtube-listing/v1/{snapshot.OwnerUserId:N}/{snapshot.CollectionId:N}/{snapshot.GenerationId:N}/{channel}");

    private static bool CacheFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or CryptographicException or JsonException;

    internal void WriteListing(Prepared snapshot, string channel, PersonalYouTubeRemote.CachedListing data,
        CancellationToken token)
    {
        try
        {
            var plain = JsonSerializer.SerializeToUtf8Bytes(data);
            if (plain.Length > MaxListingBytes || !FreshListing(data.FetchedAt)) return;
            using var scope = _storage.Enter(token);
            if (CurrentDocument(snapshot)?.Current.Channels.Contains(channel) != true) return;
            var directory = ListingDirectory(snapshot.OwnerUserId);
            PersonalYouTubeStorage.CreateDirectory(directory);
            var path = Path.Combine(directory, ListingFile(snapshot.GenerationId, channel));
            PersonalYouTubeSyncLedger.NoLinks(path);
            var key = Key(false);
            try
            {
                var bytes = new byte[plain.Length + 28];
                RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
                using var aes = new AesGcm(key);
                aes.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16),
                    ListingContext(snapshot, channel));
                token.ThrowIfCancellationRequested();
                Replace(path, bytes);
                File.SetLastWriteTimeUtc(path, data.FetchedAt.UtcDateTime);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        catch (Exception error) when (CacheFailure(error))
        {
            PluginLog.Write("[YT] Personal listing cache write failed. Keeping the in-memory list.");
        }
    }

    internal PersonalYouTubeRemote.CachedListing? ReadListing(Prepared snapshot, string channel, CancellationToken token)
    {
        try
        {
            byte[] plain;
            using (_storage.Enter(token))
            {
                var path = Path.Combine(ListingDirectory(snapshot.OwnerUserId), ListingFile(snapshot.GenerationId, channel));
                PersonalYouTubeSyncLedger.NoLinks(path);
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is <= 28 or > MaxListingBytes + 28) return null;
                var bytes = File.ReadAllBytes(path);
                plain = new byte[bytes.Length - 28];
                var key = Key(false);
                try
                {
                    using var aes = new AesGcm(key);
                    aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain,
                        ListingContext(snapshot, channel));
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            var data = JsonSerializer.Deserialize<PersonalYouTubeRemote.CachedListing>(plain);
            if (data == null || !FreshListing(data.FetchedAt)
                || data.Limit != YouTubeChannel.ClampVideos(data.Limit) || data.Videos == null
                || data.AllCount < 0 || data.AllCount > data.Limit || data.AllCount > data.Videos.Length
                || data.Videos.Length > 2 * data.Limit || data.Regular?.Length > data.Limit
                || data.Regular?.Any(i => i < 0 || i >= data.Videos.Length) == true
                || data.Videos.Any(v => v == null || v.Details?.Channel != channel)
                || data.Videos.Select(v => v.VideoId).Distinct().Count() != data.Videos.Length)
                return null;
            return data;
        }
        catch (Exception error) when (CacheFailure(error)) { return null; }
    }

    // Called under the same lock as profile commits and listing writes.
    // Recovery also removes interrupted writes and retries failed deletions.
    private void PruneListings(Document doc)
    {
        try
        {
            var directory = ListingDirectory(doc.OwnerUserId);
            PersonalYouTubeSyncLedger.NoLinks(directory);
            if (!Directory.Exists(directory)) return;
            var keep = doc.Current.Channels.Select(c => ListingFile(doc.Current.GenerationId, c)).ToHashSet();
            var cutoff = DateTime.UtcNow - ListingLifetime;
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                PersonalYouTubeSyncLedger.NoLinks(path);
                if (!keep.Contains(Path.GetFileName(path)) || File.GetLastWriteTimeUtc(path) <= cutoff)
                    File.Delete(path);
            }
            if (keep.Count == 0) Directory.Delete(directory);
        }
        catch (Exception error) when (CacheFailure(error))
        {
            PluginLog.Write("[YT] Personal listing cleanup incomplete. Will retry on recovery.");
        }
    }
}
