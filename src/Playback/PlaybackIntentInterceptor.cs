using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using static Emby.YouTubePlugin.PlaybackProperties;

namespace Emby.YouTubePlugin
{
    // What the client asked Emby to do immediately before playback starts.
    // StartTimeTicks == 0 means "play from beginning"; a larger value means resume.
    internal sealed record PlaybackIntent(
        string ItemId,
        string UserId,
        string DeviceId,
        long StartTimeTicks,
        DateTime CapturedUtc);

    internal sealed record PlaybackInfoPatchContext(
        string ItemId,
        string Client,
        string DeviceName,
        string UserAgent,
        string IpAddress,
        string MaxStreamingBitrate,
        long StartTimeTicks,
        bool HasStartTimeTicks,
        bool IsPlayback,
        bool IsLikelyIos,
        bool IsLikelyNativeAndroid,
        bool IsLikelyNativeTheater);

    internal sealed record PlaybackInfoNormalizationResult(
        int Changed,
        int NativeDirectPlayDisabled);

    // Captures PlaybackInfo requests server-side. Every normal Emby client goes
    // through this endpoint before playback, so this avoids client JS and log parsing.
    internal static class PlaybackIntentInterceptor
    {
        private const string HarmonyId = "emby.youtubeplugin.playback-intent";
        private static readonly PlaybackIntentStore Intents = new();
        private static readonly object Sync = new();
        private static object? _harmony;
        private static Type? _harmonyType;
        private static int _playbackInfoLogsRemaining = 24;
        private static int _mediaSourceNormalizeLogsRemaining = 24;
        private static int _startStampSuppressLogsRemaining = 12;
        private static int _requestSubtitleSuppressLogsRemaining = 16;

        internal static void Install()
        {
            lock (Sync)
            {
                if (_harmony != null)
                    return;

                try
                {
                    // MediaInfoService is internal to Emby. Looking it up at
                    // runtime lets unsupported Emby versions fall back cleanly.
                    var mediaInfoServiceType = FindLoadedType("Emby.Server.MediaEncoding.Api.MediaInfoService");
                    if (mediaInfoServiceType == null)
                    {
                        PluginLog.Write("[YT] Playback intent interceptor disabled; MediaInfoService not found.");
                        return;
                    }

                    // Harmony is embedded and loaded by reflection so the plugin
                    // still ships as a single DLL and Emby's type scan stays safe.
                    var harmonyAssembly = EmbeddedDependencyLoader.LoadHarmonyAssembly();
                    var harmonyType = harmonyAssembly?.GetType("HarmonyLib.Harmony", throwOnError: false);
                    var harmonyMethodType = harmonyAssembly?.GetType("HarmonyLib.HarmonyMethod", throwOnError: false);
                    if (harmonyType == null || harmonyMethodType == null)
                    {
                        PluginLog.Write("[YT] Playback intent interceptor disabled; Harmony types not available.");
                        return;
                    }

                    var postfixMethod = typeof(PlaybackIntentInterceptor)
                        .GetMethod(nameof(CapturePlaybackInfoPostfix), BindingFlags.NonPublic | BindingFlags.Static);
                    var prefixMethod = typeof(PlaybackIntentInterceptor)
                        .GetMethod(nameof(SanitizePlaybackInfoPrefix), BindingFlags.NonPublic | BindingFlags.Static);
                    if (postfixMethod == null || prefixMethod == null)
                    {
                        PluginLog.Write("[YT] Playback intent interceptor disabled; patch method missing.");
                        return;
                    }

                    var prefix = Activator.CreateInstance(harmonyMethodType, prefixMethod);
                    var postfix = Activator.CreateInstance(harmonyMethodType, postfixMethod);
                    var harmony = Activator.CreateInstance(harmonyType, HarmonyId);
                    if (harmony == null || prefix == null || postfix == null)
                    {
                        PluginLog.Write("[YT] Playback intent interceptor disabled; Harmony instance could not be created.");
                        return;
                    }

                    var patched = 0;

                    // Clients may use GET or POST PlaybackInfo depending on app
                    // and Emby version. Patch both shapes when they exist.
                    if (PatchPublicMethod(harmony, prefix, postfix, mediaInfoServiceType, "Get",
                            "Emby.Server.MediaEncoding.Api.GetPlaybackInfo"))
                    {
                        patched++;
                    }

                    if (PatchPublicMethod(harmony, prefix, postfix, mediaInfoServiceType, "Post",
                            "Emby.Server.MediaEncoding.Api.GetPostedPlaybackInfo"))
                    {
                        patched++;
                    }

                    if (patched == 0)
                    {
                        PluginLog.Write("[YT] Playback intent interceptor disabled; no PlaybackInfo methods matched.");
                        return;
                    }

                    _harmony = harmony;
                    _harmonyType = harmonyType;
                    PluginLog.Write($"[YT] Playback intent interceptor installed ({patched} patches).");
                    InstallAndroidTvItems(harmony, harmonyMethodType);
                }
                catch (Exception ex)
                {
                    PluginLog.Write($"[YT] Playback intent interceptor install failed: {ex.Message}");
                }
            }
        }

        internal static void Uninstall()
        {
            lock (Sync)
            {
                try
                {
                    // Remove only our patch id; other Harmony users in the
                    // process must be left alone.
                    var unpatchAll = _harmonyType?.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "UnpatchAll"
                                             && m.GetParameters().Length == 1
                                             && m.GetParameters()[0].ParameterType == typeof(string));
                    unpatchAll?.Invoke(_harmony, new object?[] { HarmonyId });
                    _harmony = null;
                    _harmonyType = null;
                    Intents.Clear();
                }
                catch (Exception ex)
                {
                    PluginLog.Write($"[YT] Playback intent interceptor uninstall failed: {ex.Message}");
                }
            }
        }

        internal static bool TryConsume(string? userId, long itemId, string? deviceId, out PlaybackIntent intent)
            => Intents.TryConsume(userId, itemId, deviceId, out intent, out _);

        internal static bool TryConsumeForResume(
            string? userId,
            long itemId,
            string? deviceId,
            out PlaybackIntent intent,
            out bool ambiguous)
            => Intents.TryConsume(userId, itemId, deviceId, out intent, out ambiguous);

        private static bool PatchPublicMethod(
            object harmony,
            object prefix,
            object postfix,
            Type serviceType,
            string methodName,
            string requestTypeName)
        {
            var requestType = serviceType.Assembly.GetType(requestTypeName, throwOnError: false);
            if (requestType == null)
            {
                // Expected on Emby builds without the requested API.
                PluginLog.Write($"[YT] Playback intent patch target missing: {requestTypeName}");
                return false;
            }

            var method = serviceType.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: new[] { requestType },
                modifiers: null);

            if (method == null)
            {
                PluginLog.Write($"[YT] Playback intent patch method missing: {serviceType.FullName}.{methodName}({requestType.Name})");
                return false;
            }

            InvokeHarmonyPatch(harmony, method, prefix, postfix);
            return true;
        }

        private static void InvokeHarmonyPatch(object harmony, MethodInfo original, object? prefix, object postfix)
        {
            var patchMethod = harmony.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m =>
                {
                    if (m.Name != "Patch")
                        return false;

                    var parameters = m.GetParameters();
                    return parameters.Length >= 3
                           && typeof(MethodBase).IsAssignableFrom(parameters[0].ParameterType)
                           && parameters.Any(p => string.Equals(p.Name, "prefix", StringComparison.OrdinalIgnoreCase))
                           && parameters.Any(p => string.Equals(p.Name, "postfix", StringComparison.OrdinalIgnoreCase));
                });

            if (patchMethod == null)
                throw new MissingMethodException(harmony.GetType().FullName, "Patch");

            var patchParameters = patchMethod.GetParameters();
            var args = new object?[patchParameters.Length];
            args[0] = original;
            for (var i = 1; i < patchParameters.Length; i++)
            {
                if (string.Equals(patchParameters[i].Name, "prefix", StringComparison.OrdinalIgnoreCase))
                    args[i] = prefix;
                else if (string.Equals(patchParameters[i].Name, "postfix", StringComparison.OrdinalIgnoreCase))
                    args[i] = postfix;
                else
                    args[i] = null;
            }

            patchMethod.Invoke(harmony, args);
        }

        // AndroidTv opens YTPlayerActivity with the item's Path. Strip web
        // player options from any shared row before delivery.
        private static void InstallAndroidTvItems(object harmony, Type harmonyMethod)
        {
            object Hook(string name) => Activator.CreateInstance(harmonyMethod,
                typeof(PlaybackIntentInterceptor).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!)!;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const string api = "Emby.Api.UserLibrary.";
            var list = FindLoadedType(api + "ItemsService")?.GetMethod("GetItems", flags, null,
                new[] { FindLoadedType(api + "GetItems")! }, null);
            if (list?.ReturnType == typeof(QueryResult<BaseItemDto>))
                InvokeHarmonyPatch(harmony, list, null, Hook(nameof(AndroidTvList)));

            // GetItem serializes its DTO before returning. Carry the requested
            // ID and TV client across its refresh await, and adapt the DTO before
            // Emby serializes it. No client state is stored on library items.
            var detail = FindLoadedType(api + "UserLibraryService")?.GetMethod("Get", flags, null,
                new[] { FindLoadedType(api + "GetItem")! }, null);
            var build = FindLoadedType("Emby.Server.Implementations.Dto.DtoService")?.GetMethod("GetBaseItemDto",
                flags, null, new[] { typeof(BaseItem), typeof(DtoOptions), typeof(User), typeof(CancellationToken) }, null);
            if (detail?.ReturnType != typeof(Task<object>) || build?.ReturnType != typeof(BaseItemDto)) return;
            InvokeHarmonyPatch(harmony, build, null, Hook(nameof(AndroidTvDetail)));
            InvokeHarmonyPatch(harmony, detail, Hook(nameof(BeginDetail)), Hook(nameof(EndDetail)));
        }

        private static string? TvClient(object service)
        {
            var request = GetServiceRequest(service);
            if (request == null) return null;
            var client = GetRequestValue(request, "X-Emby-Client")
                ?? Plugin.ResolveService<IAuthorizationContext>()?.GetAuthorizationInfo(request)?.Client;
            return PersonalYouTubeTv.SupportsClient(client) ? client : null;
        }

        private static void AndroidTvList(object __instance, object __0, QueryResult<BaseItemDto> __result)
        {
            if (__result?.Items == null) return;
            if (TvClient(__instance) is { } client)
                foreach (var item in __result.Items) NormalizeSharedItem(item, client);
            if (PersonalYouTubeJobs.Current?.Remote is not { History: { } history } remote
                || __0 is not BaseItemsRequest query || GetServiceRequest(__instance) is not { } request) return;
            try
            {
                var auth = Plugin.ResolveService<IAuthorizationContext>()?.GetAuthorizationInfo(request);
                if (auth?.User is not { } user || !history.Tracked(user.Id)
                    || (query.UserId != Guid.Empty && query.UserId != user.Id)
                    || !PersonalYouTubeItemListGate.RequestMatchesPrincipal(request, user.Id, user.InternalId, auth.Token)) return;
                foreach (var item in __result.Items)
                {
                    if (item.Type != "Video" || item.UserData == null || item.RunTimeTicks is not > 0
                        || (string.IsNullOrEmpty(item.ChannelId) && item.ProviderIds?.ContainsKey("YouTube") != true)
                        || TryResolveYouTubeVideoId(item.Id) is not { Length: 11 } video
                        || !remote.SharedAllowed(item.Id, video, user)) continue;
                    history.SharedView(user.Id, video, item, item.RunTimeTicks.Value, false);
                }
            }
            catch (Exception) { /* History must not break native lists. */ }
        }

        private sealed record TvDetail(string? Id, string? Client, IRequest? Request);
        private static readonly AsyncLocal<TvDetail?> Detail = new();

        private static void BeginDetail(object __instance, object __0, out TvDetail? __state)
        {
            __state = Detail.Value;
            var client = TvClient(__instance);
            var request = PersonalYouTubeJobs.Current?.Remote?.History == null ? null : GetServiceRequest(__instance);
            Detail.Value = client != null || request != null ? new(GetStringProperty(__0, "Id"), client, request) : null;
        }

        private static void EndDetail(TvDetail? __state) => Detail.Value = __state;

        private static void AndroidTvDetail(BaseItem __0, User? __2, BaseItemDto __result)
        {
            if (Detail.Value is not { Id: not null } detail || __result?.Id != detail.Id) return;
            if (detail.Client != null) NormalizeSharedItem(__result, detail.Client);
            if (detail.Request is not { } request || __2 == null || __result.UserData == null
                || PersonalYouTubeJobs.Current?.Remote is not { History: { } history } remote
                || YouTubeImageProvider.TryGetVideoId(__0) is not { } video) return;
            try
            {
                var auth = Plugin.ResolveService<IAuthorizationContext>()?.GetAuthorizationInfo(request);
                if (auth?.User?.Id != __2.Id || !PersonalYouTubeItemListGate.RequestMatchesPrincipal(
                    request, __2.Id, __2.InternalId, auth.Token)) return;
                bool Allowed() => PersonalYouTubeItemListGate.UserTokenActive(auth.Token, __2.InternalId)
                    && remote.SharedAllowed(detail.Id, video, __2);
                var duration = __0.RunTimeTicks.GetValueOrDefault();
                if (Allowed()) history.SharedView(__2.Id, video, __result, duration, true);
            }
            catch (Exception) { /* Leave native resume data intact. */ }
        }

        internal static UserItemDataDto CloneData(UserItemDataDto data) => (UserItemDataDto)CopySource.Invoke(data, null)!;

        private static readonly MethodInfo CopySource = typeof(object).GetMethod("MemberwiseClone",
            BindingFlags.NonPublic | BindingFlags.Instance)!;

        internal static void NormalizeSharedItem(BaseItemDto item, string client)
        {
            const string prefix = "https://www.youtube.com/watch?v=";
            static bool Watch(string? path) => path?.StartsWith(prefix, StringComparison.Ordinal) == true;
            var tv = PersonalYouTubeJobs.Current?.Remote?.Tv;
            if (!Watch(item.Path) && item.MediaSources?.Any(s => Watch(s.Path)) != true
                && (tv == null || item.Type != "Video"
                    || (string.IsNullOrEmpty(item.ChannelId) && item.ProviderIds?.ContainsKey("YouTube") != true))) return;
            // Resolve the native provider and external ID. A YouTube URL alone
            // could belong to an unrelated library trailer.
            if (TryResolveYouTubeVideoId(item.Id) is not { Length: 11 } video) return;
            if (tv != null && PersonalYouTubeItemListGate.SharedVideo(item.Id, video) is { } shared)
            {
                var source = PersonalYouTubeTv.Source(item.Id, item.MediaSources?.FirstOrDefault()?.Id ?? video,
                    shared.Item.Name, shared.Item.RunTimeTicks);
                item.Path = source.Path;
                item.MediaSources = new[] { source };
                return;
            }
            if (!YouTubeChannel.IsAndroidTvClient(client)) return;
            var clean = YouTubeChannel.GetYouTubeWatchUrl(video);
            bool Matches(string? path) => path == clean || path?.StartsWith(clean + "&", StringComparison.Ordinal) == true;
            if (Matches(item.Path)) item.Path = clean;
            // Media sources may be reused across clients. Only change copies
            // in the returned DTO, retaining Emby's original source identifier.
            if (item.MediaSources == null) return;
            item.MediaSources = item.MediaSources.Select(source =>
            {
                if (!Matches(source.Path)) return source;
                var copy = (MediaSourceInfo)CopySource.Invoke(source, null)!;
                copy.Path = clean;
                copy.IsRemote = false;
                return copy;
            }).ToArray();
        }

        private static Type? FindLoadedType(string fullName)
        {
            // MediaInfoService lives in Emby's assemblies, not in this plugin.
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? type = null;
                try
                {
                    type = assembly.GetType(fullName, throwOnError: false);
                }
                catch
                {
                    // Ignore assemblies that cannot be inspected.
                }

                if (type != null)
                    return type;
            }

            return Type.GetType(fullName, throwOnError: false);
        }

        private static void SanitizePlaybackInfoPrefix(object __instance, object __0)
        {
            try
            {
                SanitizeYouTubePlaybackInfoRequest(__instance, __0);
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackInfo request sanitize failed: {ex.Message}");
            }
        }

        private static void SanitizeYouTubePlaybackInfoRequest(object service, object requestDto)
        {
            var serviceRequest = GetServiceRequest(service);
            var itemId = PlaybackIntentStore.Normalize(GetStringProperty(requestDto, "Id"));
            if (string.IsNullOrEmpty(itemId))
                return;

            var videoId = TryResolveYouTubeVideoId(itemId);
            if (string.IsNullOrEmpty(videoId))
                return;

            // Emby may carry an old resume position on a persisted live item.
            // Clear the request value before its normal playback pipeline sees
            // it; the postfix already avoids adding our own URL start stamp.
            if (IsYouTubeLiveItem(itemId))
            {
                SetNullableLongProperty(requestDto, "StartTimeTicks", 0);
                TrySetRequestCollectionValue(serviceRequest?.QueryString, "StartTimeTicks", "0");
            }

            // A YouTube watch URL exposes neither Emby-managed audio tracks nor
            // subtitle tracks. Remove a client-supplied audio index before Emby
            // builds its response so stale native state cannot select a fake or
            // previously remembered track. Subtitle off remains explicit -1;
            // null is interpreted as automatic selection by some clients.
            var previousAudioDtoValue = TryReadIntProperty(requestDto, "AudioStreamIndex");
            var previousAudioQueryValue = serviceRequest?.QueryString["AudioStreamIndex"];
            var audioDtoChanged = SetNullableIntProperty(requestDto, "AudioStreamIndex", null);
            var audioQueryChanged = TryRemoveRequestCollectionValue(
                serviceRequest?.QueryString,
                "AudioStreamIndex");

            var currentDtoValue = TryReadIntProperty(requestDto, "SubtitleStreamIndex");
            var currentQueryValue = serviceRequest?.QueryString["SubtitleStreamIndex"];
            var dtoChanged = SetNullableIntProperty(requestDto, "SubtitleStreamIndex", -1);
            var queryChanged = TrySetRequestCollectionValue(serviceRequest?.QueryString, "SubtitleStreamIndex", "-1");

            var isNativeAndroidTablet = IsLikelyNativeAndroidTabletRequest(serviceRequest);

            if (audioDtoChanged
                || audioQueryChanged
                || previousAudioDtoValue.HasValue
                || !string.IsNullOrEmpty(previousAudioQueryValue)
                || dtoChanged
                || queryChanged
                || currentDtoValue != -1
                || !string.Equals(currentQueryValue, "-1", StringComparison.Ordinal))
            {
                LogPlaybackInfoSubtitleSuppressed(
                    serviceRequest,
                    itemId,
                    videoId,
                    currentDtoValue,
                    currentQueryValue,
                    dtoChanged,
                    queryChanged,
                    previousAudioDtoValue,
                    previousAudioQueryValue,
                    audioDtoChanged,
                    audioQueryChanged,
                    isNativeAndroidTablet);
            }
        }

        private static void LogPlaybackInfoSubtitleSuppressed(
            IRequest? request,
            string itemId,
            string videoId,
            int? previousDtoValue,
            string? previousQueryValue,
            bool dtoChanged,
            bool queryChanged,
            int? previousAudioDtoValue,
            string? previousAudioQueryValue,
            bool audioDtoChanged,
            bool audioQueryChanged,
            bool isNativeAndroidTablet)
        {
            if (_requestSubtitleSuppressLogsRemaining <= 0)
                return;

            _requestSubtitleSuppressLogsRemaining--;
            var client = GetRequestValue(request, "X-Emby-Client") ?? "unknown";
            var deviceName = GetRequestValue(request, "X-Emby-Device-Name") ?? "unknown";
            var userAgent = request?.UserAgent ?? request?.Headers["User-Agent"] ?? "unknown";
            var previousDtoText = previousDtoValue.HasValue
                ? previousDtoValue.Value.ToString(CultureInfo.InvariantCulture)
                : "null";
            var previousAudioDtoText = previousAudioDtoValue.HasValue
                ? previousAudioDtoValue.Value.ToString(CultureInfo.InvariantCulture)
                : "null";
            var clientKind = isNativeAndroidTablet ? "native Android tablet" : "YouTube client";
            PluginLog.Write(
                $"[YT] PlaybackInfo sanitized stream selection for {clientKind}. Video={videoId}, Item={itemId}, PreviousAudioDto={previousAudioDtoText}, PreviousAudioQuery={previousAudioQueryValue ?? "null"}, AudioDtoChanged={audioDtoChanged}, AudioQueryChanged={audioQueryChanged}, PreviousSubtitleDto={previousDtoText}, PreviousSubtitleQuery={previousQueryValue ?? "null"}, SubtitleDtoChanged={dtoChanged}, SubtitleQueryChanged={queryChanged}, Client={client}, Device={deviceName}, UA={Shorten(userAgent, 160)}.");
        }

        private static string ResolveRequestUserId(IRequest? request, object requestDto)
        {
            var userId = PlaybackIntentStore.Normalize(GetStringProperty(requestDto, "UserId"));
            if (string.IsNullOrEmpty(userId))
                userId = PlaybackIntentStore.Normalize(GetRequestValue(request, "UserId"));
            if (string.IsNullOrEmpty(userId))
                userId = PlaybackIntentStore.Normalize(GetRequestValue(request, "X-Emby-User-Id"));
            if (string.IsNullOrEmpty(userId))
                userId = PlaybackIntentStore.Normalize(GetRequestValue(request, "X-MediaBrowser-UserId"));
            if (!string.IsNullOrEmpty(userId))
                return userId;

            // Some native clients authenticate PlaybackInfo but omit UserId
            // from both the DTO and query. Their already registered Emby
            // session still carries the user. Only accept an unambiguous device
            // match so a shared/reused device id can never attach the playback
            // intent to the wrong user.
            var deviceId = PlaybackIntentStore.Normalize(GetDeviceId(request));
            if (string.IsNullOrEmpty(deviceId))
                return string.Empty;

            var sessionManager = Plugin.ResolveService<ISessionManager>();
            var candidates = sessionManager?.Sessions
                .Where(session => session.UserInternalId > 0
                                  && string.Equals(
                                      PlaybackIntentStore.Normalize(session.DeviceId),
                                      deviceId,
                                      StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (candidates?.Length != 1)
                return string.Empty;

            return !string.IsNullOrEmpty(candidates[0].UserId)
                ? candidates[0].UserId
                : candidates[0].UserInternalId.ToString(CultureInfo.InvariantCulture);
        }

        private static void CapturePlaybackInfoPostfix(object __instance, object __0, ref Task<object> __result)
        {
            try
            {
                var context = CapturePlaybackInfo(__instance, __0);
                if (context != null && __result != null)
                    __result = PatchYouTubePlaybackInfoAsync(__result, context, GetServiceRequest(__instance));
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Playback intent capture failed: {ex.Message}");
            }
        }

        private static PlaybackInfoPatchContext? CapturePlaybackInfo(object service, object requestDto)
        {
            // In Emby 4.9 GET keeps StartTimeTicks in the query string, while
            // POST can carry it directly on the request DTO. Read both.
            var serviceRequest = GetServiceRequest(service);
            var itemId = PlaybackIntentStore.Normalize(GetStringProperty(requestDto, "Id"));
            var userId = ResolveRequestUserId(serviceRequest, requestDto);
            if (string.IsNullOrEmpty(userId) && serviceRequest != null)
                userId = Plugin.ResolveService<IAuthorizationContext>()?.GetAuthorizationInfo(serviceRequest)?.User?.Id.ToString("N") ?? "";
            if (string.IsNullOrEmpty(itemId) || string.IsNullOrEmpty(userId))
                return null;

            var isPlayback = TryReadBoolProperty(requestDto, "IsPlayback")
                ?? TryReadBool(serviceRequest?.QueryString["IsPlayback"])
                ?? true;

            var startTimeTicks = TryReadLongProperty(requestDto, "StartTimeTicks")
                ?? TryReadLong(serviceRequest?.QueryString["StartTimeTicks"]);
            var hasStartTimeTicks = startTimeTicks.HasValue;
            var effectiveStartTimeTicks = startTimeTicks ?? 0;

            if (isPlayback && hasStartTimeTicks)
            {
                LogPlaybackInfoCapture(serviceRequest, itemId, effectiveStartTimeTicks);
                var deviceId = PlaybackIntentStore.Normalize(GetDeviceId(serviceRequest));
                var intent = new PlaybackIntent(itemId, userId, deviceId, effectiveStartTimeTicks, DateTime.UtcNow);
                Intents.Capture(intent);
            }

            var client = GetRequestValue(serviceRequest, "X-Emby-Client")
                ?? (serviceRequest == null ? null : Plugin.ResolveService<IAuthorizationContext>()?.GetAuthorizationInfo(serviceRequest)?.Client)
                ?? "unknown";
            var deviceName = GetRequestValue(serviceRequest, "X-Emby-Device-Name") ?? "unknown";
            var userAgent = serviceRequest?.UserAgent ?? serviceRequest?.Headers["User-Agent"] ?? "unknown";
            var ipAddress = serviceRequest?.XRealIp
                            ?? serviceRequest?.XForwardedFor
                            ?? serviceRequest?.RemoteIp?.ToString()
                            ?? "unknown";
            var maxBitrate = GetRequestValue(serviceRequest, "MaxStreamingBitrate") ?? "unknown";
            return new PlaybackInfoPatchContext(
                itemId,
                client,
                deviceName,
                userAgent,
                ipAddress,
                maxBitrate,
                effectiveStartTimeTicks,
                hasStartTimeTicks,
                isPlayback,
                IsLikelyIosClient(serviceRequest),
                IsLikelyNativeAndroidClient(serviceRequest),
                IsLikelyNativeTheaterClient(serviceRequest));
        }

        private static void LogPlaybackInfoCapture(IRequest? request, string itemId, long startTimeTicks)
        {
            if (_playbackInfoLogsRemaining <= 0)
                return;

            var isLikelyIos = IsLikelyIosClient(request);
            var isLikelyNativeAndroid = IsLikelyNativeAndroidClient(request);
            var isLikelyNativeTheater = IsLikelyNativeTheaterClient(request);
            if (!isLikelyIos && !isLikelyNativeAndroid && !isLikelyNativeTheater)
                return;

            _playbackInfoLogsRemaining--;
            var client = GetRequestValue(request, "X-Emby-Client");
            var deviceName = GetRequestValue(request, "X-Emby-Device-Name");
            var maxBitrate = GetRequestValue(request, "MaxStreamingBitrate") ?? "unknown";
            var clientKind = isLikelyNativeTheater
                ? "native Theater/Xbox client"
                : isLikelyNativeAndroid
                    ? "native Android client"
                    : "iOS-like client";
            PluginLog.Write(
                $"[YT] PlaybackInfo captured for {clientKind}. Item={itemId}, StartTimeTicks={startTimeTicks}, MaxStreamingBitrate={maxBitrate}, Client={client ?? "unknown"}, Device={deviceName ?? "unknown"}.");
        }

        private static async Task<object> PatchYouTubePlaybackInfoAsync(Task<object> responseTask, PlaybackInfoPatchContext context, IRequest? request)
        {
            var response = await responseTask.ConfigureAwait(false);
            var youTubeVideoId = TryResolveYouTubeVideoId(context.ItemId);
            // Only adapt a successful native result. A failed access check must
            // never fall through to a watch URL or start a resolver.
            if (youTubeVideoId != null && PersonalYouTubeTv.SupportsClient(context.Client)
                && PersonalYouTubeJobs.Current?.Remote is { Tv: { } tv } remote
                && PersonalYouTubeItemListGate.SharedVideo(context.ItemId, youTubeVideoId) is { } shared)
            {
                if (response is not PlaybackInfoResponse { MediaSources.Length: > 0, ErrorCode: null } info)
                    return response;
                // GET can delegate to the patched POST. Keep its single grant.
                if (info.MediaSources[0].DirectStreamUrl?.StartsWith("/YouTubePlugin/AndroidTv/", StringComparison.Ordinal) == true)
                    return response;
                var auth = request == null ? null : Plugin.ResolveService<IAuthorizationContext>()?.GetAuthorizationInfo(request);
                if (request == null || auth?.User is not { } user || string.IsNullOrEmpty(auth.Token)
                    || !PersonalYouTubeItemListGate.RequestMatchesPrincipal(request, user.Id, user.InternalId, auth.Token)
                    || !PersonalYouTubeItemListGate.UserTokenActive(auth.Token, user.InternalId)
                    || !remote.SharedAllowed(context.ItemId, youTubeVideoId, user))
                    throw new MediaBrowser.Common.Extensions.ResourceNotFoundException("Item not found.");
                // Each issued manifest needs its own revocable session.
                var id = Guid.NewGuid().ToString("N");
                var source = PersonalYouTubeTv.Source(context.ItemId, info.MediaSources[0].Id ?? youTubeVideoId,
                    shared.Item.Name, shared.Item.RunTimeTicks);
                request.Response.AddHeader("Cache-Control", "private, no-store");
                return new PlaybackInfoResponse { PlaySessionId = id, MediaSources = new[] {
                    tv.OpenShared(context.ItemId, youTubeVideoId, source, id, user, auth.Token)
                } };
            }
            try
            {
                // Resolve the YouTube video id from the library item itself. This
                // is authoritative even when Emby rewrote the media source path
                // for a transcode decision, and it lets us normalize the existing
                // library items whose stored media source isn't a clean watch URL.
                var normalized = NormalizeYouTubeMediaSources(response, youTubeVideoId, context);
                if (normalized.Changed > 0)
                    LogPlaybackInfoNormalization(context, normalized);

                if (!IsYouTubeLiveItem(context.ItemId)
                    && context.HasStartTimeTicks
                    && context.StartTimeTicks >= TimeSpan.TicksPerSecond * 5)
                {
                    if (ShouldSuppressYouTubeStartStamp(context))
                        LogYouTubeStartStampSuppressed(context);
                    else
                        PlaybackMediaSources.StampYouTubeStartTime(
                            response,
                            context.StartTimeTicks,
                            includePlayerHints: true);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackInfo YouTube patch failed: {ex.Message}");
            }

            return response;
        }

        private static void LogPlaybackInfoNormalization(PlaybackInfoPatchContext context, PlaybackInfoNormalizationResult result)
        {
            if (_mediaSourceNormalizeLogsRemaining <= 0)
                return;

            _mediaSourceNormalizeLogsRemaining--;
            var clientKind = context.IsLikelyNativeTheater
                ? "native Theater/Xbox client"
                : context.IsLikelyNativeAndroid
                    ? "native Android client"
                : context.IsLikelyIos
                    ? "iOS-like client"
                    : "client";
            var nativePart = result.NativeDirectPlayDisabled > 0
                ? $", NativeDirectPlayDisabled={result.NativeDirectPlayDisabled}"
                : string.Empty;
            PluginLog.Write(
                $"[YT] PlaybackInfo normalized {result.Changed} YouTube media source(s) for {clientKind}{nativePart}. Item={context.ItemId}, IsPlayback={context.IsPlayback}, StartTimeTicks={context.StartTimeTicks}, MaxStreamingBitrate={context.MaxStreamingBitrate}, Client={context.Client}, Device={context.DeviceName}, Ip={context.IpAddress}, UA={Shorten(context.UserAgent, 160)}.");
        }

        private static bool ShouldSuppressYouTubeStartStamp(PlaybackInfoPatchContext context)
            => YouTubeChannel.IsAndroidTvClient(context.Client);

        private static bool IsLikelyNativeAndroidTabletRequest(IRequest? request)
        {
            if (!IsLikelyNativeAndroidClient(request))
                return false;

            var client = GetRequestValue(request, "X-Emby-Client");
            var deviceName = GetRequestValue(request, "X-Emby-Device-Name");
            var userAgent = request?.UserAgent ?? request?.Headers["User-Agent"];
            return DeviceClassifier.IsNativeAndroidTablet(true, client, deviceName, userAgent);
        }

        private static void LogYouTubeStartStampSuppressed(PlaybackInfoPatchContext context)
        {
            if (_startStampSuppressLogsRemaining <= 0)
                return;

            _startStampSuppressLogsRemaining--;
            var seconds = Math.Max(0, context.StartTimeTicks / TimeSpan.TicksPerSecond);
            PluginLog.Write(
                $"[YT] PlaybackInfo YouTube start={seconds}s suppressed for Android TV. Item={context.ItemId}, Client={context.Client}.");
        }

        // Keep the interceptor entry point used by the native compatibility fixture.
        private static PlaybackInfoNormalizationResult NormalizeYouTubeMediaSources(
            object? response, string? youTubeVideoId, PlaybackInfoPatchContext context)
            => PlaybackMediaSources.Normalize(response, youTubeVideoId, context);

        // Resolves the canonical YouTube video id for a library item id using the
        // same strict check (watch path + matching provider id + plugin external
        // id) the rest of the plugin uses, so normal library items are untouched.
        private static string? TryResolveYouTubeVideoId(string? itemId)
        {
            if (string.IsNullOrEmpty(itemId))
                return null;

            try
            {
                var library = Plugin.ResolveService<ILibraryManager>();
                if (library == null)
                    return null;

                var item = ResolveBaseItem(library, itemId);
                return item == null ? null : YouTubeImageProvider.TryGetVideoId(item);
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackInfo YouTube item lookup failed: {ex.Message}");
                return null;
            }
        }

        private static BaseItem? ResolveBaseItem(ILibraryManager library, string itemId)
        {
            // GetItemById overloads vary across Emby builds (long/Guid/string), so
            // pick whichever exists at runtime instead of binding to one shape.
            var methods = library.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "GetItemById" && m.GetParameters().Length == 1)
                .ToArray();

            if (long.TryParse(itemId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericId))
            {
                var longMethod = methods.FirstOrDefault(m => m.GetParameters()[0].ParameterType == typeof(long));
                if (longMethod != null)
                    return longMethod.Invoke(library, new object[] { numericId }) as BaseItem;
            }

            if (Guid.TryParse(itemId, out var guidId))
            {
                var guidMethod = methods.FirstOrDefault(m => m.GetParameters()[0].ParameterType == typeof(Guid));
                if (guidMethod != null)
                    return guidMethod.Invoke(library, new object[] { guidId }) as BaseItem;
            }

            var stringMethod = methods.FirstOrDefault(m => m.GetParameters()[0].ParameterType == typeof(string));
            if (stringMethod != null)
                return stringMethod.Invoke(library, new object[] { itemId }) as BaseItem;

            return null;
        }

        private static bool IsYouTubeLiveItem(string? itemId)
        {
            if (string.IsNullOrEmpty(itemId))
                return false;

            try
            {
                var library = Plugin.ResolveService<ILibraryManager>();
                var item = library == null ? null : ResolveBaseItem(library, itemId);
                return item != null
                       && YouTubeImageProvider.TryGetVideoId(item) != null
                       && !string.IsNullOrEmpty(item.ExternalId)
                       && item.ExternalId.StartsWith("LIVE_", StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackInfo live-item lookup failed: {ex.Message}");
                return false;
            }
        }

        private static IRequest? GetServiceRequest(object service)
        {
            return service.GetType()
                .GetProperty("Request", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(service) as IRequest;
        }

        private static string? GetDeviceId(IRequest? request)
        {
            if (request == null)
                return null;

            // Header/query names vary between Emby clients and MediaBrowser callers.
            return request.QueryString["X-Emby-Device-Id"]
                   ?? request.Headers["X-Emby-Device-Id"]
                   ?? request.QueryString["X-MediaBrowser-DeviceId"]
                   ?? request.Headers["X-MediaBrowser-DeviceId"]
                   ?? request.QueryString["DeviceId"]
                   ?? request.Headers["DeviceId"];
        }

        private static string? GetRequestValue(IRequest? request, string name)
        {
            if (request == null)
                return null;

            return request.QueryString[name] ?? request.Headers[name];
        }

        private static bool TrySetRequestCollectionValue(object? collection, string name, string value)
        {
            if (collection == null)
                return false;

            try
            {
                var collectionType = collection.GetType();
                var indexer = collectionType
                    .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .FirstOrDefault(p =>
                    {
                        var indexParameters = p.GetIndexParameters();
                        return indexParameters.Length == 1
                               && indexParameters[0].ParameterType == typeof(string);
                    });

                if (indexer?.CanRead == true)
                {
                    var current = indexer.GetValue(collection, new object[] { name }) as string;
                    if (string.Equals(current, value, StringComparison.Ordinal))
                        return false;
                }

                if (indexer?.CanWrite == true)
                {
                    indexer.SetValue(collection, value, new object[] { name });
                    return true;
                }

                var setMethod = collectionType
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .FirstOrDefault(m =>
                    {
                        if (m.Name != "Set")
                            return false;

                        var parameters = m.GetParameters();
                        return parameters.Length == 2
                               && parameters[0].ParameterType == typeof(string)
                               && parameters[1].ParameterType == typeof(string);
                    });
                if (setMethod != null)
                {
                    setMethod.Invoke(collection, new object[] { name, value });
                    return true;
                }
            }
            catch
            {
                // Query collection mutation is best-effort; the request DTO is
                // the primary path and unsupported collection shapes are fine.
            }

            return false;
        }

        private static bool TryRemoveRequestCollectionValue(object? collection, string name)
        {
            if (collection == null)
                return false;

            try
            {
                if (collection is IDictionary dictionary)
                {
                    if (!dictionary.Contains(name))
                        return false;

                    dictionary.Remove(name);
                    return true;
                }

                var collectionType = collection.GetType();
                var indexer = collectionType
                    .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .FirstOrDefault(p =>
                    {
                        var indexParameters = p.GetIndexParameters();
                        return p.CanRead
                               && indexParameters.Length == 1
                               && indexParameters[0].ParameterType == typeof(string);
                    });
                var current = indexer?.GetValue(collection, new object[] { name });
                if (current == null)
                    return false;

                var removeMethod = collectionType
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .FirstOrDefault(m =>
                    {
                        if (m.Name != "Remove")
                            return false;

                        var parameters = m.GetParameters();
                        return parameters.Length == 1
                               && parameters[0].ParameterType == typeof(string);
                    });
                if (removeMethod == null)
                    return false;

                removeMethod.Invoke(collection, new object[] { name });
                return true;
            }
            catch
            {
                // Request collection shapes differ between Emby releases. The
                // request DTO and response normalization remain the fallback.
                return false;
            }
        }

        private static bool IsLikelyIosClient(IRequest? request)
        {
            var deviceName = GetRequestValue(request, "X-Emby-Device-Name");
            var userAgent = request?.UserAgent ?? request?.Headers["User-Agent"];
            return ContainsIgnoreCase(deviceName, "iOS")
                   || ContainsIgnoreCase(deviceName, "iPad")
                   || ContainsIgnoreCase(userAgent, "iPad")
                   || ContainsIgnoreCase(userAgent, "iPhone")
                   || ContainsIgnoreCase(userAgent, "Mobile/")
                   || ContainsIgnoreCase(userAgent, "VivaiOS");
        }

        private static bool IsLikelyNativeAndroidClient(IRequest? request)
        {
            var client = GetRequestValue(request, "X-Emby-Client");
            return ContainsIgnoreCase(client, "Emby for Android");
        }

        private static bool IsLikelyNativeTheaterClient(IRequest? request)
        {
            var client = GetRequestValue(request, "X-Emby-Client");
            var deviceName = GetRequestValue(request, "X-Emby-Device-Name");
            var userAgent = request?.UserAgent ?? request?.Headers["User-Agent"];

            if (ContainsIgnoreCase(client, "Emby Web")
                || IsLikelyBrowserEngineClient(userAgent))
            {
                return false;
            }

            return ContainsIgnoreCase(client, "Emby Xbox")
                   || ContainsIgnoreCase(client, "Emby Theater")
                   || ContainsIgnoreCase(client, "Emby Theatre")
                   || ContainsIgnoreCase(client, "Emby Windows")
                   || ContainsIgnoreCase(deviceName, "XBOX")
                   || ContainsIgnoreCase(deviceName, "Xbox")
                   || ContainsIgnoreCase(userAgent, "Xbox");
        }

        private static bool IsLikelyBrowserEngineClient(string? userAgent) =>
            ContainsIgnoreCase(userAgent, "Chrome/")
            || ContainsIgnoreCase(userAgent, "Chromium/")
            || ContainsIgnoreCase(userAgent, "Edg/")
            || ContainsIgnoreCase(userAgent, "AppleWebKit/")
            || ContainsIgnoreCase(userAgent, "Safari/")
            || ContainsIgnoreCase(userAgent, "Firefox/")
            || ContainsIgnoreCase(userAgent, "CriOS/")
            || ContainsIgnoreCase(userAgent, "FxiOS/");

        private static bool ContainsIgnoreCase(string? value, string needle) =>
            !string.IsNullOrEmpty(value)
            && value.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
