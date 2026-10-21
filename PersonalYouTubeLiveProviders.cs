using System.Globalization;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    private static bool BeforeDynamic(BaseItem __0, ref Task<IEnumerable<MediaSourceInfo>> __result)
    {
        if (!PrivateItem(__0.InternalId)) return true;
        var frame = Current.Value;
        if (frame?.NativeActive == true && frame.Source?.SourceId == __0.InternalId && frame.Allowed()
            && Guid.TryParse(frame.Consumer, out var consumer) && consumer != Guid.Empty) return true;
        __result = Task.FromResult<IEnumerable<MediaSourceInfo>>(Array.Empty<MediaSourceInfo>()); return false;
    }
    private static void AfterDynamic(BaseItem __0, object __1, ref Task<IEnumerable<MediaSourceInfo>> __result)
        => __result = FilterDynamic(__result, __0, __1, Current.Value);
    private static async Task<IEnumerable<MediaSourceInfo>> FilterDynamic(Task<IEnumerable<MediaSourceInfo>> task, BaseItem item, object provider, Frame? frame)
    {
        var sources = await task.ConfigureAwait(false);
        var result = new List<MediaSourceInfo>();
        var privateItem = PrivateItem(item.InternalId);
        foreach (var source in sources)
        {
            if (!privateItem)
            {
                if (!PrivatePath(source.Path)) result.Add(source);
                else if (!string.IsNullOrEmpty(source.OpenToken)) _history!.Remember(PersonalYouTubeLiveHistory.ReferenceKind.Open, source.OpenToken);
                continue;
            }
            if (frame?.NativeActive != true || frame.Source?.SourceId != item.InternalId || !frame.Allowed()
                || source.Protocol != MediaProtocol.File || !SamePath(source.Path, frame.Source.Path)
                || !source.RequiresOpening || string.IsNullOrEmpty(source.OpenToken) || string.IsNullOrEmpty(source.Id)) continue;
            var pair = (Tuple<IMediaSourceProvider, string>)ProviderLookup!.Invoke(_manager, new object[] { source.OpenToken })!;
            if (!ReferenceEquals(pair.Item1, provider)) throw Missing();
            _history!.Remember(PersonalYouTubeLiveHistory.ReferenceKind.Open, source.OpenToken);
            var offer = new Offer(Opaque(OpenPrefix), frame.Credential, frame.Source, frame.Consumer, provider,
                source.OpenToken, pair.Item2, source.Id, DateTimeOffset.UtcNow.AddMinutes(2));
            if (!Offers.TryAdd(offer.Token, offer)) throw Missing();
            var copy = Copy(source); copy.OpenToken = offer.Token; copy.LiveStreamId = null;
            result.Add(copy); Interlocked.Increment(ref _discovered);
        }
        return result;
    }
    private static void AfterPlayback(BaseItem __0, User __1, DeviceProfile __3, CancellationToken __4, string __5,
        ref Task<PlaybackInfoResponse> __result)
    {
        var frame = Current.Value;
        if (frame?.NativeActive == true && frame.Source?.SourceId == __0.InternalId)
            __result = AddDynamic(__result, __0, __1, __3, __4, __5, frame);
    }
    private static async Task<PlaybackInfoResponse> AddDynamic(Task<PlaybackInfoResponse> task, BaseItem item, User user,
        DeviceProfile profile, CancellationToken token, string consumer, Frame frame)
    {
        var response = await task.ConfigureAwait(false);
        // The native eight-argument method generates this ID inside its async
        // body when the caller passes null. Bind to the returned native ID.
        if (string.IsNullOrEmpty(consumer)) consumer = response.PlaySessionId;
        if (!Guid.TryParse(consumer, out var parsed) || parsed == Guid.Empty || user.Id != frame.Credential.UserId || !frame.Allowed()) throw Missing();
        frame.Consumer = parsed.ToString("N");
        var dynamicTask = (Task<IEnumerable<MediaSourceInfo>>)DynamicSources!.Invoke(_manager, new object?[] { item, user, profile, false, token })!;
        var dynamic = (await dynamicTask.ConfigureAwait(false)).ToArray();
        if (!frame.Allowed()) throw Missing();
        response.MediaSources = response.MediaSources.Concat(dynamic)
            .Where(source => source.Protocol == MediaProtocol.File && SamePath(source.Path, frame.Source!.Path)
                && (!source.RequiresOpening || source.OpenToken?.StartsWith(OpenPrefix, StringComparison.Ordinal) == true))
            .GroupBy(source => (source.Id, source.OpenToken)).Select(group => group.First()).ToArray();
        return response;
    }
    private static bool BeforeNativeOpen(LiveStreamRequest __0, string __1, CancellationToken __2, ref Task<ILiveStream> __result)
    {
        if (Internal.Value > 0) return true;
        try
        {
            var frame = Current.Value;
            if (PrivateItem(__0.ItemId) || _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Open, __0.OpenToken))
            {
                if (frame?.NativeActive != true || frame.Mode != "Open" || frame.Lease == null || frame.Offered == null
                    || frame.Source?.SourceId != __0.ItemId || frame.Consumer != __1 || frame.Offered.NativeToken != __0.OpenToken
                    || !frame.Allowed()) throw Missing();
            }
            else if (frame?.NativeActive != true || frame.Mode != "Open")
            {
                __result = OpenNativePublic(__0, __1, __2); return false;
            }
            return true;
        }
        catch { Interlocked.Increment(ref _denied); __result = Task.FromException<ILiveStream>(Missing()); return false; }
    }
    private static async Task<ILiveStream> OpenNativePublic(LiveStreamRequest request, string consumer, CancellationToken cancel)
    {
        if (request.ItemId <= 0 || PrivateItem(request.ItemId)) throw Missing();
        var item = _library!.GetItemById(request.ItemId) ?? throw Missing();
        var sources = await ((Task<IEnumerable<MediaSourceInfo>>)DynamicSources!.Invoke(_manager,
            new object?[] { item, null, request.DeviceProfile, false, cancel })!).ConfigureAwait(false);
        if (PrivateItem(request.ItemId) || !sources.Any(source => source.OpenToken == request.OpenToken && !PrivatePath(source.Path))) throw Missing();
        Internal.Value++;
        try { return await ((Task<ILiveStream>)NativeOpen!.Invoke(_manager, new object[] { request, consumer, cancel })!).ConfigureAwait(false); }
        finally { Internal.Value--; }
    }
    private static MethodInfo? RedirectLive(MethodInfo method) => method.DeclaringType?.FullName == "MediaBrowser.Controller.Library.IMediaSourceProvider"
        && method.Name == "OpenMediaSource" && method.GetParameters().Length == 4 ? typeof(PersonalYouTubeLiveGate).GetMethod(nameof(OpenProvider), All) : null;
    private static async Task<ILiveStream> OpenProvider(object provider, string token, string consumer, List<ILiveStream> currentStreams, CancellationToken cancel)
    {
        var frame = Current.Value;
        var lease = frame?.NativeActive == true ? frame.Lease : null;
        if (lease != null && (frame!.Offered == null || !ReferenceEquals(frame.Offered.Provider, provider)
            || frame.Offered.ProviderToken != token || lease.Consumer != consumer || !frame.Allowed())) throw Missing();
        var contract = provider.GetType().GetInterfaces().Single(type => type.FullName == "MediaBrowser.Controller.Library.IMediaSourceProvider");
        var method = contract.GetMethods().Single(m => m.Name == "OpenMediaSource" && m.GetParameters().Length == 4);
        using var linked = lease == null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancel, lease.Cancellation.Token);
        var opened = await ((Task<ILiveStream>)method.Invoke(provider, new object[] { token, consumer,
            lease == null ? currentStreams : new List<ILiveStream>(), linked?.Token ?? cancel })!).ConfigureAwait(false);
        // A provider can ignore the empty sharing list. Never close or adopt
        // a stream already owned by another consumer, even on rejection.
        var existing = currentStreams.Any(stream => ReferenceEquals(stream, opened))
            || Leases.Values.Any(other => !ReferenceEquals(other, lease) && ReferenceEquals(other.ProviderStream, opened));
        if (existing)
        {
            if (lease != null || PrivatePath(opened.MediaSource.Path)) throw Missing();
            return opened;
        }
        if (lease == null)
        {
            if (!PrivatePath(opened.MediaSource.Path)) return opened;
            await opened.Close().ConfigureAwait(false); throw Missing();
        }
        try
        {
            var media = opened.MediaSource;
            if (!frame!.Allowed() || media.Protocol != MediaProtocol.File || !SamePath(media.Path, lease.Source.Path)
                || media.Id != frame.Offered!.SourceId || lease.Input == null) throw Missing();
            var copy = Copy(media); copy.Path = lease.Input.NativePath;
            lease.Media = copy; lease.ProviderStream = opened;
            var wrapped = DispatchProxy.Create<ILiveStream, LiveProviderStream>();
            ((LiveProviderStream)(object)wrapped).Lease = lease;
            lease.NativeStream = wrapped; return wrapped;
        }
        catch { if (lease.ProviderStream == null) await opened.Close().ConfigureAwait(false); throw; }
    }
    public class LiveProviderStream : DispatchProxy
    {
        internal LiveLease Lease = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            switch (method?.Name)
            {
                case "get_MediaSource": return Lease.Media;
                case "set_MediaSource":
                    var source = (MediaSourceInfo)arguments![0]!;
                    if (Lease.Input == null || source.Protocol != MediaProtocol.File || !SamePath(source.Path, Lease.Input.NativePath)) throw Missing();
                    Lease.Media = source; return null;
                case "get_EnableStreamSharing": case "get_SupportsCopyTo": return false;
                case "CopyToAsync": throw Missing();
                case "Close": return CloseProvider(Lease);
                default:
                    try { return method!.Invoke(Lease.ProviderStream, arguments); }
                    catch (TargetInvocationException error) when (error.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
            }
        }
    }
    private static readonly object Registration = new();
    private sealed class RegistrationScope
    {
        private int _released;
        internal void Release() { if (Interlocked.Exchange(ref _released, 1) == 0) Monitor.Exit(Registration); }
    }
    private static void BeforeRegister(object __instance, string __0, ILiveStream __1, out object? __state)
    {
        __state = null; Monitor.Enter(Registration); var scope = new RegistrationScope();
        try
        {
            var frame = Current.Value; var lease = frame?.NativeActive == true ? frame.Lease : null;
            var known = _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, __0);
            if (lease == null)
            { if (known || PrivatePath(__1.MediaSource.Path)) throw Missing(); }
            else
            {
                var streams = (System.Collections.Generic.IDictionary<string, ILiveStream>)__instance.GetType().GetField("_openStreams", All)!.GetValue(__instance)!;
                if (known || _history.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, __1.UniqueId)
                    || streams.ContainsKey(__0) || !ReferenceEquals(__1, lease.NativeStream) || !frame!.Allowed() || !string.IsNullOrEmpty(lease.RawId)) throw Missing();
                _history.Remember(PersonalYouTubeLiveHistory.ReferenceKind.Live, __0);
                _history.Remember(PersonalYouTubeLiveHistory.ReferenceKind.Live, __1.UniqueId);
                if (!RawLeases.TryAdd(__0, lease)) throw Missing();
                lease.RawId = __0;
            }
            __state = scope;
        }
        catch { scope.Release(); throw Missing(); }
    }
    private static void AfterRegister(object? __state) { (__state as RegistrationScope)?.Release(); }
    private static Exception? RegisterFailed(Exception? __exception, object? __state)
    { (__state as RegistrationScope)?.Release(); return __exception; }
    private static void BeforeNativeInfo(string __0)
    {
        if (Internal.Value > 0) return;
        if (__0.StartsWith(LivePrefix, StringComparison.Ordinal)) throw Missing();
        if (!_history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, __0)) return;
        var frame = Current.Value;
        if (frame?.NativeActive != true || frame.Lease?.RawId != __0 || !frame.Allowed()) throw Missing();
    }
    private static bool OwnStreamReference(Frame? frame, string id)
    {
        var lease = frame?.Lease;
        return frame?.NativeActive == true && lease != null && frame.Allowed()
            && (lease.RawId == id || lease.ProviderStream?.UniqueId == id || lease.Media?.LiveStreamId == id);
    }
    private static void BeforeStreamLookup(string __0)
    {
        if (Internal.Value > 0) return;
        if (__0.StartsWith(LivePrefix, StringComparison.Ordinal)
            || _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, __0) && !OwnStreamReference(Current.Value, __0)) throw Missing();
    }
    private static void AfterStreamLookup(ILiveStream? __result)
    {
        if (Internal.Value > 0 || __result == null) return;
        var owner = Leases.Values.FirstOrDefault(lease => ReferenceEquals(lease.NativeStream, __result) || ReferenceEquals(lease.ProviderStream, __result));
        if (owner == null && !PrivatePath(__result.MediaSource.Path)) return;
        var frame = Current.Value;
        if (owner == null || frame?.NativeActive != true || !ReferenceEquals(frame.Lease, owner) || !frame.Allowed()) throw Missing();
    }
    private static bool BeforeNativeClose(string __0, string __1, ref Task __result)
    {
        if (Internal.Value > 0) return true;
        try
        {
            if (__0.StartsWith(LivePrefix, StringComparison.Ordinal)) throw Missing();
            if (!_history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, __0)) return true;
            var frame = Current.Value;
            if (frame?.NativeActive != true || frame.Mode != "Close" || frame.Lease?.RawId != __0
                || frame.Lease.Consumer != __1 || !frame.Allowed()) throw Missing();
            frame.Lease.Closed = true;
            return true;
        }
        catch { __result = Task.FromException(Missing()); return false; }
    }
}
