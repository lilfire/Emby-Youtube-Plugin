using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Emby.YouTubePlugin;

// Deletes only journal-owned generations, after the profile has revoked them.
// The journal and binding tombstones survive physical/native cleanup.
internal sealed class PersonalYouTubeLifecycle
{
    private readonly string _directory;
    private readonly ILibraryManager _library;
    private readonly IUserManager? _users;
    internal PersonalYouTubeLifecycle(string directory, ILibraryManager library, IUserManager? users)
    { _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)); _library = library; _users = users; }
    internal PersonalYouTubeInitialRefresh.Result? ReadActive(PersonalYouTubeStore.Prepared snapshot)
        => ReadActiveCancellable(snapshot, CancellationToken.None);
    internal PersonalYouTubeInitialRefresh.Result? ReadActiveCancellable(PersonalYouTubeStore.Prepared snapshot, CancellationToken cancellationToken)
    {
        using var lease = PersonalYouTubeTransferLease.EnterCancellable(_directory, snapshot.OwnerUserId, cancellationToken);
        if(!new PersonalYouTubeStore(_directory).IsCurrent(snapshot)) return null;
        var journal = new PersonalYouTubePublicationJournal(_directory);
        var entry = journal.Entries(snapshot.OwnerUserId).SingleOrDefault(entry => entry.GenerationId == snapshot.GenerationId);
        if(entry == null || entry.State != "Active" || entry.OwnerUserId != snapshot.OwnerUserId || entry.CollectionId != snapshot.CollectionId
            || entry.CreationRevision != snapshot.Revision || !entry.Root.HasValue) return null;
        var root = _library.GetItemById(entry.Root.Value.InternalId);
        if(root is not CollectionFolder || root.Id != entry.Root.Value.ItemId) return null;
        var media = journal.MediaPath(entry);
        var source = _library.GetVirtualFolders().SingleOrDefault(folder => folder.ItemId == root.InternalId.ToString());
        if(source == null || source.Locations.Length != 1 || Path.GetFullPath(source.Locations[0]) != media) return null;
        ValidateDirectory(media, "media");
        var bindings = new PersonalYouTubeNativeBindings(_directory);
        var videos = _library.GetItemList(new InternalItemsQuery { AncestorIds = new[] { root.InternalId }, Recursive = true }).OfType<Video>().ToArray();
        if(videos.Length == 0) return null;
        foreach(var video in videos)
        {
            var binding = bindings.Find(video.InternalId.ToString());
            if(binding == null || binding.ItemId != video.Id || binding.OwnerUserId != snapshot.OwnerUserId || binding.GenerationId != snapshot.GenerationId
                || Path.GetDirectoryName(Path.GetFullPath(video.Path)) != media || !File.Exists(video.Path)
                || (File.GetAttributes(video.Path) & FileAttributes.ReparsePoint) != 0) return null;
        }
        return new(entry.Root.Value, videos.Select(video => new PersonalYouTubeNativeBindings.NativeItem(video.InternalId, video.Id)).ToArray(), snapshot.Revision);
    }
    internal void RepairInterrupted(bool hasServerApiKey = false)
    {
        PersonalYouTubeSyncLedger.NoLinks(_directory);
        var profiles = new PersonalYouTubeStore(_directory);
        var journal = new PersonalYouTubePublicationJournal(_directory);
        journal.MigrateOwners();
        VerifyRestore();
        foreach(var path in Directory.EnumerateFiles(_directory, "*.json"))
        {
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var owner)) continue;
            PersonalYouTubeStore.View view;
            try { view = profiles.Read(owner); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // A damaged profile cannot authorize or repair its generation.
                // Continue with the other owners and leave the file intact.
                continue;
            }
            if(view.State != "Draft" || (!view.HasApiKey && !hasServerApiKey) || view.Channels.Length == 0) continue;
            PersonalYouTubePublicationJournal.Entry? entry;
            try { entry = journal.Entries(owner).SingleOrDefault(entry => entry.GenerationId == view.GenerationId); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            { continue; }
            if(entry == null) continue;
            PersonalYouTubeStore.Prepared snapshot;
            try { snapshot = profiles.Prepare(owner); }
            catch (Exception error) when (error is InvalidDataException or System.Security.Cryptography.CryptographicException)
            { continue; }
            if(entry.State == "Preparing" || ReadActive(snapshot) == null)
                profiles.SaveForRefresh(owner, view.Revision, view.Channels, null, false);
        }
    }
    internal void VerifyRestore()
    {
        var request = Path.Combine(_directory, "restore-media.request");
        if (!File.Exists(request)) return;
        var journal = new PersonalYouTubePublicationJournal(_directory);
        journal.MigrateOwners();
        PersonalYouTubeSyncLedger.NoLinks(request);
        if (new FileInfo(request).Length != 0) throw new InvalidDataException("Invalid restore request.");
        var proofs = new PersonalYouTubeSourceAttestations(_directory);
        var bindings = new PersonalYouTubeNativeBindings(_directory);
        var verified = new List<(PersonalYouTubePublicationJournal.Entry Entry, string Identity)>();
        foreach (var entry in journal.Entries().Where(entry => entry.State == "Active"))
        {
            var media = journal.MediaPath(entry);
            if (!Directory.Exists(media)) continue;
            ValidateDirectory(media, "media");
            var identity = PersonalYouTubeDirectoryIdentity.Read(media);
            var root = entry.Root!.Value;
            var folder = _library.GetVirtualFolders().SingleOrDefault(item => item.ItemId == root.InternalId.ToString());
            var binding = bindings.Find(root.InternalId.ToString());
            if (_library.GetItemById(root.InternalId) is not CollectionFolder native || native.Id != root.ItemId ||
                folder?.Locations.Length != 1 || Path.GetFullPath(folder.Locations[0]) != media ||
                binding == null || binding.ItemId != root.ItemId || binding.OwnerUserId != entry.OwnerUserId ||
                binding.CollectionId != entry.CollectionId || binding.GenerationId != entry.GenerationId)
                throw new InvalidDataException("Restored native root mismatch.");
            var files = Directory.GetFileSystemEntries(media);
            var videos = _library.GetItemList(new InternalItemsQuery { AncestorIds = new[] { root.InternalId }, Recursive = true })
                .OfType<Video>().ToArray();
            if (files.Length == 0 || files.Length != videos.Length)
                throw new InvalidDataException("Incomplete restored media.");
            foreach (var video in videos)
            {
                var proof = proofs.Find(video.InternalId);
                var item = bindings.Find(video.InternalId.ToString());
                if (proof == null || item == null || item.ItemId != video.Id || item.OwnerUserId != entry.OwnerUserId ||
                    item.CollectionId != entry.CollectionId || item.GenerationId != entry.GenerationId ||
                    proof.SourceGuid != video.Id || proof.Owner != entry.OwnerUserId || proof.Collection != entry.CollectionId ||
                    proof.Generation != entry.GenerationId || Path.GetFullPath(video.Path) != proof.Path || !files.Contains(proof.Path))
                    throw new InvalidDataException("Restored video mismatch.");
                PersonalYouTubeSyncLedger.NoLinks(proof.Path);
                using var input = File.OpenRead(proof.Path);
                using var hash = System.Security.Cryptography.SHA256.Create();
                if (input.Length != proof.Length || Convert.ToHexString(hash.ComputeHash(input)) != proof.Sha256)
                    throw new InvalidDataException("Restored video content mismatch.");
            }
            verified.Add((entry, identity));
        }
        foreach (var (entry, identity) in verified) journal.ConfirmRestoredDirectory(entry, identity);
        File.Delete(request);
    }
    internal Task CleanupAsync(Guid owner, CancellationToken token)
    {
        PersonalYouTubeSyncLedger.NoLinks(_directory);
        using var lease = PersonalYouTubeTransferLease.EnterCancellable(_directory, owner, token);
        var profiles = new PersonalYouTubeStore(_directory);
        var profile = profiles.Read(owner);
        var journal = new PersonalYouTubePublicationJournal(_directory);
        var entries = journal.Entries(owner);
        foreach(var entry in entries.Where(entry => entry.OwnerUserId == owner && entry.CollectionId == profile.CollectionId
            && (profile.State == "Deleted" || entry.GenerationId != profile.GenerationId)))
        {
            token.ThrowIfCancellationRequested();
            var root = entry.Root.HasValue ? _library.GetItemById(entry.Root.Value.InternalId)
                : entry.ReservedRootId.HasValue ? _library.GetItemById(entry.ReservedRootId.Value) : null;
            var media = journal.MediaPath(entry);
            ValidateDirectory(media, "media");
            var mediaIdentity = Directory.Exists(media) ? PersonalYouTubeDirectoryIdentity.Read(media) : null;
            if (mediaIdentity != null && entry.MediaIdentity != null && mediaIdentity != entry.MediaIdentity)
                throw new InvalidDataException("Retired media directory differs from the published directory.");
            if(root != null)
            {
                if(root is not CollectionFolder || root.Id != (entry.Root?.ItemId ?? entry.ReservedRootId))
                    throw new InvalidDataException("Retired native identity changed.");
                var source = _library.GetVirtualFolders().Single(folder => folder.ItemId == root.InternalId.ToString());
                var pendingWithoutSource = entry.State == "Preparing" && source.Locations.Length == 0;
                if(!pendingWithoutSource && (source.Locations.Length != 1 || Path.GetFullPath(source.Locations[0]) != media))
                    throw new InvalidDataException("Retired native source changed.");
                _library.RemoveVirtualFolder(root.InternalId, false);
            }
            var rootGuid = entry.Root?.ItemId ?? entry.ReservedRootId;
            var user = _users?.GetUserById(owner.ToString("N"));
            if(user != null && rootGuid.HasValue)
            {
                var policy = _users!.GetUserPolicy(user);
                if(policy.EnabledFolders.Any(id => Guid.TryParse(id, out var parsed) && parsed == rootGuid.Value))
                {
                    var copy = JsonSerializer.Deserialize<MediaBrowser.Model.Users.UserPolicy>(JsonSerializer.Serialize(policy))!;
                    copy.EnabledFolders = copy.EnabledFolders.Where(id => !Guid.TryParse(id, out var parsed) || parsed != rootGuid.Value).ToArray();
                    _users.UpdateUserPolicy(user.InternalId, copy);
                }
            }
            // A native callback can move or replace the original directory.
            // Never delete a replacement under the former generation path.
            if (Directory.Exists(media) && PersonalYouTubeDirectoryIdentity.Read(media) != mediaIdentity)
                throw new InvalidDataException("Retired media directory changed during removal.");
            DeleteMedia(media);
            DeleteStaging(owner, entry.CollectionId, entry.GenerationId);
            // Physical derived image/subtitle cache files attested for this generation.
            new PersonalYouTubeAssetAttestations(_directory).Purge(owner, attested => attested.Generation == entry.GenerationId);
        }
        // A generation can be retired before Begin and the profile recreated
        // before the cleanup job runs. Only the validated profile can identify it.
        foreach (var generation in profiles.RetiredGenerations(owner))
        {
            token.ThrowIfCancellationRequested();
            if (!entries.Any(entry => entry.GenerationId == generation))
                DeleteStaging(owner, profile.CollectionId, generation);
        }
        // A deleted profile owns no derived files at all, whatever their generation.
        if(profile.State == "Deleted")
        {
            // Buffering precedes Begin. The deleted profile still proves the
            // exact staging identity even if no publication was ever started.
            if (!entries.Any(entry => entry.GenerationId == profile.GenerationId))
            {
                token.ThrowIfCancellationRequested();
                DeleteStaging(owner, profile.CollectionId, profile.GenerationId);
            }
            new PersonalYouTubeAssetAttestations(_directory).Purge(owner, _ => true);
        }
        return Task.CompletedTask;
    }
    private void ValidateDirectory(string path, string kind)
    {
        var expectedBase = Path.GetFullPath(Path.Combine(_directory, kind)) + Path.DirectorySeparatorChar;
        if(!Path.GetFullPath(path).StartsWith(expectedBase, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Personal cleanup path escaped storage.");
        PersonalYouTubeSyncLedger.NoLinks(path);
    }
    private void DeleteMedia(string path)
    {
        ValidateDirectory(path, "media");
        if(!Directory.Exists(path)) return;
        var identity = PersonalYouTubeDirectoryIdentity.Read(path);
        var entries = new DirectoryInfo(path).EnumerateFileSystemInfos().ToArray();
        if(entries.Any(file => file is not FileInfo || (file.Attributes & FileAttributes.ReparsePoint) != 0
            || !Regex.IsMatch(file.Name, @"\A[A-Za-z0-9_-]{11}\.mp4\z")))
            throw new InvalidDataException("Unexpected managed media content.");
        foreach(var file in entries)
        {
            PersonalYouTubeSyncLedger.NoLinks(file.FullName);
            RequireIdentity(path, identity);
            File.Delete(file.FullName);
        }
        RequireIdentity(path, identity);
        Directory.Delete(path, false);
    }
    private static void RequireIdentity(string path, string expected)
    {
        if (PersonalYouTubeDirectoryIdentity.Read(path) != expected)
            throw new InvalidDataException("Personal cleanup directory changed.");
    }
    internal void DeleteStaging(Guid owner, Guid collection, Guid generation)
    {
        var path = Path.Combine(_directory, "buffer", owner.ToString("N"), collection.ToString("N"), generation.ToString("N"));
        ValidateDirectory(path, "buffer");
        if(!Directory.Exists(path)) return;
        var identity = PersonalYouTubeDirectoryIdentity.Read(path);
        var tasks = new DirectoryInfo(path).EnumerateFileSystemInfos().ToArray();
        foreach(var task in tasks)
        {
            if(task is not DirectoryInfo directory || !Guid.TryParseExact(task.Name, "N", out _) || (task.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unexpected managed staging directory.");
            var taskIdentity = PersonalYouTubeDirectoryIdentity.Read(directory.FullName);
            var files = directory.EnumerateFileSystemInfos().ToArray();
            if(files.Any(file => file is not FileInfo || (file.Attributes & FileAttributes.ReparsePoint) != 0
                || !Regex.IsMatch(file.Name, @"\A[A-Za-z0-9_-]{11}(?:\.[A-Za-z0-9_-]+)+\z")))
                throw new InvalidDataException("Unexpected managed staging content.");
            foreach(var file in files)
            {
                PersonalYouTubeSyncLedger.NoLinks(file.FullName);
                RequireIdentity(path, identity);
                RequireIdentity(directory.FullName, taskIdentity);
                File.Delete(file.FullName);
            }
            RequireIdentity(directory.FullName, taskIdentity);
            Directory.Delete(directory.FullName, false);
        }
        RequireIdentity(path, identity);
        Directory.Delete(path, false);
    }
}
