// Frozen wire contract for the native 4.10.1.0 SessionInfo projection.
// Computed native getters cannot be restored by deserializing SessionInfo.
namespace Emby.YouTubePlugin.SessionSnapshots;

public sealed class SessionInfo
{
    public MediaBrowser.Model.Session.PlayerStateInfo PlayState { get; set; } = null!;
    public MediaBrowser.Model.Session.SessionUserInfo[] AdditionalUsers { get; set; } = null!;
    // The native JSON converter exposes IPAddress as a string. Keeping that
    // wire value also avoids DataContractSerializer inspecting IPAddress.
    public System.String RemoteEndPoint { get; set; } = null!;
    public System.String Protocol { get; set; } = null!;
    public System.String[] PlayableMediaTypes { get; set; } = null!;
    public System.String PlaylistItemId { get; set; } = null!;
    public System.Int32 PlaylistIndex { get; set; }
    public System.Int32 PlaylistLength { get; set; }
    public System.String Id { get; set; } = null!;
    public System.String ServerId { get; set; } = null!;
    public System.String UserId { get; set; } = null!;
    public System.String PartyId { get; set; } = null!;
    public System.String UserName { get; set; } = null!;
    public System.String UserPrimaryImageTag { get; set; } = null!;
    public System.String Client { get; set; } = null!;
    public System.DateTimeOffset LastActivityDate { get; set; }
    public System.String DeviceName { get; set; } = null!;
    public System.String DeviceType { get; set; } = null!;
    public MediaBrowser.Model.Dto.BaseItemDto NowPlayingItem { get; set; } = null!;
    public System.Int64 InternalDeviceId { get; set; }
    public System.String DeviceId { get; set; } = null!;
    public System.String ApplicationVersion { get; set; } = null!;
    public System.String AppIconUrl { get; set; } = null!;
    public System.String[] SupportedCommands { get; set; } = null!;
    public MediaBrowser.Model.Session.TranscodingInfo TranscodingInfo { get; set; } = null!;
    public System.Boolean SupportsRemoteControl { get; set; }
}
