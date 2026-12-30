using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using System.Globalization;
using System.Text.Json;

namespace Emby.YouTubePlugin;

[Route("/YouTubePlugin/Details/{Id}", "GET")]
[Authenticated]
public sealed class GetYouTubeDetails
{
    public string Id { get; set; } = "";
}

public sealed partial class PersonalYouTubeService
{
    // Only metadata for one verified item. Siblings are browsed through the
    // normal user-scoped Items route, including its per-account Shorts filter.
    public object Get(GetYouTubeDetails input)
    {
        static ResourceNotFoundException Missing() => new("Item not found.");
        var auth = _authorization.GetAuthorizationInfo(Request);
        var user = auth.User;
        if (user == null || user.Policy.IsDisabled || !user.Policy.EnableMediaPlayback
            || string.IsNullOrEmpty(auth.Token) || !long.TryParse(input.Id, NumberStyles.None,
                CultureInfo.InvariantCulture, out var id) || id.ToString(CultureInfo.InvariantCulture) != input.Id)
            throw Missing();

        object Result(object payload) => _results.GetResult(Request, JsonSerializer.SerializeToUtf8Bytes(payload),
            "application/json", new Dictionary<string, string> { ["Cache-Control"] = "private, no-store" });

        if (PersonalYouTubeRemote.Virtual(input.Id))
        {
            var remote = PersonalYouTubeJobs.Current?.Remote;
            if (remote?.Root is not { } root || remote.For(user.Id) is not { } tree
                || !tree.Items.TryGetValue(input.Id, out var node) || node.Video == null) throw Missing();
            bool Allowed() => PersonalYouTubeItemListGate.UserTokenActive(auth.Token, user.InternalId)
                && ReferenceEquals(remote.For(user.Id), tree) && remote.Allowed(tree, user, root);
            if (!Allowed()) throw Missing();
            var writer = Result(new {
                Video = node.Video.ProviderIds["YouTube"], Channel = node.ChannelId,
                Author = node.Brand?.Name ?? node.Details?.Author, Subscribers = node.Brand?.Subscribers,
                Parent = node.Parent, AvatarItem = node.Brand?.Avatar == null ? null : node.Parent,
                Language = node.Details?.Language, Category = node.Details?.Category, Stats = node.Details?.Stats
            });
            PersonalYouTubeItemListGate.RegisterWriter(writer, user.Id, Allowed);
            return writer;
        }

        var library = Plugin.ResolveService<ILibraryManager>();
        if (library?.GetItemById(id) is not Video item || YouTubeImageProvider.TryGetVideoId(item) is not { } video
            || item.FindParent<Channel>() is not { } provider || Plugin.ResolveService<IChannelManager>() is not { } channels
            || !YouTubeFolderWatchStateSynchronizer.OwnsChannel(channels, provider)
            || !provider.IsVisible(user) || !item.IsVisible(user)
            || !user.Policy.EnableAllChannels && !user.Policy.EnabledChannels.Any(value => Guid.TryParse(value, out var key) && key == provider.Id)
            || user.Policy.BlockUnratedItems.Contains(MediaBrowser.Model.Configuration.UnratedItem.ChannelContent))
            throw Missing();

        var parent = library.GetItemById(item.ParentId);
        if (PersonalYouTubeItemListGate.HidesShorts(user) && (item.ExternalId.StartsWith("REEL_", StringComparison.Ordinal)
            || parent?.ExternalId?.StartsWith("channelshorts_x_", StringComparison.Ordinal) == true)) throw Missing();

        var details = YouTubeChannel.SharedDetails(item.ExternalId);
        var folder = parent != null && YouTubeFolderWatchStateSynchronizer.IsManagedFolder(parent) && parent.IsVisible(user)
            ? parent : null;
        var folderChannel = folder?.ExternalId.Split("_x_", 2).Last();
        var channel = details?.Channel ?? folderChannel;
        // A search, playlist or Trending folder can contain unrelated channels.
        // Use only an accessible saved uploads folder for the exact uploader.
        if (channel != null && folderChannel != channel)
        {
            var saved = library.GetItemList(new InternalItemsQuery(user)
            {
                AncestorIds = new[] { provider.InternalId }, Recursive = true, IsFolder = true,
                EnforceShareLevel = true, EnforceContentRestriction = true
            }, Request.CancellationToken).Where(YouTubeFolderWatchStateSynchronizer.IsManagedFolder).ToArray();
            folder = saved.FirstOrDefault(f => f.ExternalId == "channelvideos_x_" + channel)
                ?? saved.FirstOrDefault(f => f.ExternalId == "channel_x_" + channel);
        }
        var brand = YouTubeChannel.SharedBrand(channel);
        var authorFolder = folder != null && !YouTubeChannel.IsSavedChannelRootExternalId(folder.ExternalId)
            ? library.GetItemById(folder.ParentId) : folder;
        return Result(new {
            Video = video, Channel = channel, Author = brand?.Name ?? details?.Author ?? authorFolder?.Name,
            Subscribers = brand?.Subscribers, Banner = brand?.Banner, Avatar = brand?.Avatar,
            LargeImage = details?.LargeImage, Language = details?.Language, Category = details?.Category,
            Stats = details?.Stats, Parent = folder?.InternalId.ToString(CultureInfo.InvariantCulture)
        });
    }
}
