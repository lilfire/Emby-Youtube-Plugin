using System.Reflection;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace FollowUpCFixture;

// Isolated-server-only fixture for chapter C. It drives actual native chains
// (owner lease, image path, imagecache copy, image enhancer) on synthetic items.
public sealed class FixturePlugin : BasePlugin<BasePluginConfiguration>
{
    internal static string DataPath = "";
    public FixturePlugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer) => DataPath = paths.DataPath;
    public override string Name => "Follow-up C Fixture";
    public override Guid Id => Guid.Parse("8f3c7d1e-2b6a-4c59-9e04-6a1d2c3b4e5f");
}

[Route("/FollowUpC/LeaseTimeout", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class LeaseTimeoutRequest : IReturn<object> { public double Seconds { get; set; } }

[Route("/FollowUpC/HoldLease", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class HoldLeaseRequest : IReturn<object> { public string OwnerUserId { get; set; } = ""; public double Seconds { get; set; } }

[Route("/FollowUpC/ImagePath", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class ImagePathRequest : IReturn<object> { public long ItemId { get; set; } public string Path { get; set; } = ""; }

[Route("/FollowUpC/Enhancer", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class EnhancerRequest : IReturn<object> { public string TargetName { get; set; } = ""; public string ReplacementFile { get; set; } = ""; }

public sealed class FixtureService : IService
{
    private static Task? _hold;
    private static DateTimeOffset _heldSince;
    private readonly ILibraryManager _library;
    public FixtureService(ILibraryManager library) => _library = library;
    private static Type Type(string name) => AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.YouTubePlugin")
        .GetType("Emby.YouTubePlugin." + name, true)!;
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static string Personal => Path.Combine(FixturePlugin.DataPath, "youtube-personal");

    public object Post(LeaseTimeoutRequest request)
    {
        var field = Type("PersonalYouTubeServiceReferenceGate").GetField("LeaseTimeout", Any)!;
        if (request.Seconds is < 1 or > 120) throw new ArgumentException("Timeout range.");
        field.SetValue(null, TimeSpan.FromSeconds(request.Seconds));
        return new { Seconds = ((TimeSpan)field.GetValue(null)!).TotalSeconds };
    }
    // Holds the production owner gate like a long native producer would.
    public object Post(HoldLeaseRequest request)
    {
        if (_hold is { IsCompleted: false }) throw new InvalidOperationException("Lease already held.");
        if (request.Seconds is < 1 or > 120) throw new ArgumentException("Hold range.");
        var owner = Guid.Parse(request.OwnerUserId);
        var enter = Type("PersonalYouTubeTransferLease").GetMethod("Enter", Any)!;
        var ready = new TaskCompletionSource();
        _hold = Task.Run(async () => {
            using var lease = (IDisposable)enter.Invoke(null, new object[] { Personal, owner })!;
            _heldSince = DateTimeOffset.UtcNow; ready.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(request.Seconds)).ConfigureAwait(false);
        });
        ready.Task.Wait(TimeSpan.FromSeconds(10));
        return Get(request);
    }
    public object Get(HoldLeaseRequest request) => new { Held = _hold is { IsCompleted: false }, Since = _heldSince };
    // Points an item's Primary image at a file outside the data/metadata paths,
    // which makes the native ProcessImage consult GetCachedImage (imagecache).
    public object Post(ImagePathRequest request)
    {
        var item = _library.GetItemById(request.ItemId) ?? throw new ArgumentException("Unknown item.");
        if (!item.Name.StartsWith("PrivateNativeVideo_")) throw new ArgumentException("Synthetic item only.");
        var image = item.GetImageInfo(ImageType.Primary, 0) ?? throw new InvalidOperationException("No primary image.");
        var previous = image.Path;
        image.Path = request.Path;
        if (File.Exists(request.Path)) image.DateModified = File.GetLastWriteTimeUtc(request.Path);
        item.UpdateToRepository(ItemUpdateType.ImageUpdate);
        return new { Previous = previous, Current = item.GetImageInfo(ImageType.Primary, 0)!.Path, InternalMetadata = item.GetInternalMetadataPath() };
    }
    public object Get(ImagePathRequest request)
    {
        var item = _library.GetItemById(request.ItemId) ?? throw new ArgumentException("Unknown item.");
        return new { Primary = item.GetImageInfo(ImageType.Primary, 0)?.Path, InternalMetadata = item.GetInternalMetadataPath() };
    }
    public object Post(EnhancerRequest request)
    {
        ForeignEnhancer.TargetName = request.TargetName; ForeignEnhancer.ReplacementFile = request.ReplacementFile;
        return new { Enabled = request.TargetName.Length > 0, Calls = ForeignEnhancer.Calls };
    }
}

// Test enhancer: when armed for one synthetic item it writes another file's
// bytes as the enhanced intermediate image (foreign enhancer output).
public sealed class ForeignEnhancer : IImageEnhancer
{
    internal static volatile string TargetName = "", ReplacementFile = "";
    internal static int Calls;
    public MetadataProviderPriority Priority => MetadataProviderPriority.First;
    public bool Supports(BaseItem item, ImageType imageType) => TargetName.Length > 0 && item.Name == TargetName && imageType == ImageType.Primary;
    public string GetConfigurationCacheKey(BaseItem item, ImageType imageType) => "followup-c-" + TargetName + "-" + ReplacementFile.GetHashCode();
    public ImageSize GetEnhancedImageSize(BaseItem item, ImageType imageType, int imageIndex, ImageSize originalImageSize) => originalImageSize;
    public EnhancedImageInfo GetEnhancedImageInfo(BaseItem item, string inputFile, ImageType imageType, int imageIndex) => new() { RequiresTransparency = true };
    public Task EnhanceImageAsync(BaseItem item, string inputFile, string outputFile, ImageType imageType, int imageIndex)
    {
        Interlocked.Increment(ref Calls);
        File.Copy(ReplacementFile, outputFile, true);
        return Task.CompletedTask;
    }
}
