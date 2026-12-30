using System.Globalization;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    internal static bool IsTarget(object dto, IRequest request)
    {
        if (HlsTransport(dto) && !string.IsNullOrEmpty(request.QueryString[HlsReferenceParameter])) return true;
        if (FileTransport(dto) || HlsTransport(dto))
        {
            try { return _access == null || _access.DecideReference(Get(dto, "Id") as string ?? "", null) != Access.Unknown; }
            catch { return true; }
        }
        // A missing/lost contract cannot fall through to an unguarded native
        // Open using a private provider token paired with a forged public ID.
        if (!Snapshot().Installed)
            return dto.GetType().FullName is "Emby.Server.MediaEncoding.Api.OpenMediaSource"
                or "Emby.Server.MediaEncoding.Api.GetLiveStreamMediaInfo" or "Emby.Server.MediaEncoding.Api.CloseMediaSource"
                || dto.GetType().FullName == "Emby.Server.MediaEncoding.Api.Progressive.GetVideoStream"
                    && !string.IsNullOrEmpty(Get(dto, "LiveStreamId") as string);
        try { return dto.GetType().FullName switch {
            "Emby.Server.MediaEncoding.Api.OpenMediaSource" => PrivateItem(Number(Get(dto, "ItemId")))
                || (Get(dto, "OpenToken") as string ?? "").StartsWith(OpenPrefix, StringComparison.OrdinalIgnoreCase)
                || _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Open, Get(dto, "OpenToken") as string ?? ""),
            "Emby.Server.MediaEncoding.Api.GetLiveStreamMediaInfo" or "Emby.Server.MediaEncoding.Api.CloseMediaSource"
                => PrivateLiveReference(Get(dto, "LiveStreamId") as string ?? ""),
            "Emby.Server.MediaEncoding.Api.GetPlaybackInfo" or "Emby.Server.MediaEncoding.Api.GetPostedPlaybackInfo"
                => _access!.DecideReference(Get(dto, "Id") as string ?? "", null) != Access.Unknown,
            "Emby.Server.MediaEncoding.Api.Progressive.GetVideoStream" => !string.IsNullOrEmpty(Get(dto, "LiveStreamId") as string)
                && PrivateLiveReference(Get(dto, "LiveStreamId") as string ?? ""),
            _ => false
        }; }
        catch { return true; }
    }
    private static bool PrivateLiveReference(string value) => value.StartsWith(LivePrefix, StringComparison.OrdinalIgnoreCase)
        || _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, value);
    private static string Consumer(object dto, IRequest request)
    {
        var value = Get(dto, "PlaySessionId") as string ?? request.QueryString["PlaySessionId"] ?? "";
        if (string.IsNullOrEmpty(value)) return "";
        if (!Guid.TryParse(value, out var guid) || guid == Guid.Empty) throw Missing();
        return guid.ToString("N");
    }
    private static void BindClaims(object dto, Credential credential, string consumer)
    {
        foreach (var name in new[] { "UserId", "DeviceId", "ConsumerId" })
        {
            var property = dto.GetType().GetProperty(name);
            if (property?.PropertyType != typeof(string)) continue;
            var claim = property.GetValue(dto) as string;
            var expected = name == "UserId" ? credential.UserId.ToString("N") : name == "DeviceId" ? credential.DeviceId : consumer;
            if (!string.IsNullOrEmpty(claim) && (name is "UserId" or "ConsumerId"
                ? !Guid.TryParse(claim, out var parsed) || parsed.ToString("N") != expected : claim != expected)) throw Missing();
            if (property.CanWrite) property.SetValue(dto, expected);
        }
        var play = dto.GetType().GetProperty("PlaySessionId");
        if (play?.PropertyType == typeof(string) && play.CanWrite && !string.IsNullOrEmpty(consumer)) play.SetValue(dto, consumer);
    }
    private static async Task ValidatePublicOpen(Frame frame, string openToken)
    {
        if (frame.ItemId <= 0 || PrivateItem(frame.ItemId) || openToken.StartsWith(OpenPrefix, StringComparison.Ordinal)
            || _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Open, openToken)) throw Missing();
        var item = _library!.GetItemById(frame.ItemId) ?? throw Missing();
        var task = (Task<IEnumerable<MediaSourceInfo>>)DynamicSources!.Invoke(_manager,
            new object?[] { item, frame.Credential.User(), Get(frame.Dto, "DeviceProfile"), false, frame.Request.CancellationToken })!;
        var sources = await task.WaitAsync(PersonalYouTubeTransferLease.MaximumWait, frame.Request.CancellationToken).ConfigureAwait(false);
        if (!frame.Allowed() || !sources.Any(source => source.OpenToken == openToken && !PrivatePath(source.Path))) throw Missing();
    }
    internal static bool BeforeExecute(object dto, IRequest request, ref Task<object> result, out object? state)
    {
        state = null; LiveLease? created = null; Frame? prepared = null;
        try
        {
            if (!Snapshot().Installed || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed) throw Missing();
            var auth = _authorization!.GetAuthorizationInfo(request);
            var user = auth.User ?? throw Missing();
            if (!PersonalYouTubeItemListGate.RequestMatchesPrincipal(request, user.Id, user.InternalId, auth.Token))
                throw Missing();
            var session = _sessionContext!.GetSession(request);
            var credential = new Credential(user, auth.Token, session);
            if (!credential.Current()) throw Missing();
            var name = dto.GetType().Name;
            var mode = name is "GetPlaybackInfo" or "GetPostedPlaybackInfo" ? "Discovery"
                : name == "OpenMediaSource" ? "Open" : name == "CloseMediaSource" ? "Close"
                : name == "GetLiveStreamMediaInfo" ? "Info" : HlsLive(dto) ? "HlsLive" : HlsCachedSegment(dto) ? "HlsCachedBytes"
                : HlsManifest(dto) ? "HlsManifest" : HlsSegment(dto) ? "HlsBytes"
                : FileTransport(dto) ? "FileBytes" : "Bytes";
            var itemId = mode is "Discovery" or "Bytes" or "FileBytes" or "HlsManifest" or "HlsBytes" or "HlsLive" or "HlsCachedBytes" ? _access!.ResolveInternalId(Get(dto, "Id") as string ?? "") : Number(Get(dto, "ItemId"));
            var consumer = Consumer(dto, request);
            if (mode is "FileBytes" or "HlsManifest" or "HlsBytes" or "HlsLive" or "HlsCachedBytes" && string.IsNullOrEmpty(consumer)) consumer = Guid.NewGuid().ToString("N");
            if (request.QueryString["ConsumerId"] is string claim
                && (!Guid.TryParse(claim, out var suppliedConsumer) || suppliedConsumer.ToString("N") != consumer)) throw Missing();
            BindClaims(dto, credential, consumer);
            var frame = new Frame(request, dto, credential, mode, itemId, consumer); prepared = frame;
            if (mode == "Discovery")
            {
                frame.Source = _originals!.Find(itemId) ?? throw Missing();
                if (!SourceCurrent(frame.Source, credential)) throw Missing();
            }
            else if (mode is "FileBytes" or "HlsManifest" or "HlsBytes" or "HlsLive" or "HlsCachedBytes")
            {
                frame.Source = _originals!.Find(itemId) ?? throw Missing();
                if (!SourceCurrent(frame.Source, credential)
                    || _access!.DecideStaticVideoSource(itemId.ToString(System.Globalization.CultureInfo.InvariantCulture), user, true,
                        Get(dto, "MediaSourceId") as string ?? "", "") != Access.Allowed) throw Missing();
                if (mode is "HlsManifest" or "HlsBytes" or "HlsLive" or "HlsCachedBytes") ValidateHlsReference(frame);
                if (mode != "HlsManifest" && frame.CaptionIndex == null)
                {
                    if (mode is "HlsBytes" or "HlsLive" or "HlsCachedBytes")
                    {
                        frame.HlsSession ??= new(credential, frame.Source);
                        frame.Lease = HlsLease(frame);
                    }
                    else { created = CreateFileLease(frame.Source, credential, consumer, request.CancellationToken); frame.Lease = created; }
                    if (mode == "HlsCachedBytes") PrepareCachedHls(frame);
                    else if (frame.Fragments == null || frame.FragmentLeader) PrepareLiveReader(frame);
                }
            }
            else if (mode == "Open")
            {
                var token = Get(dto, "OpenToken") as string ?? "";
                if (token.StartsWith(OpenPrefix, StringComparison.Ordinal))
                {
                    if (!Offers.TryGetValue(token, out var offer) || offer.Expires <= DateTimeOffset.UtcNow || !offer.Credential.Same(credential)
                        || offer.Consumer != consumer || offer.Source.SourceId != itemId || !SourceCurrent(offer.Source, credential)) throw Missing();
                    if (!Offers.TryRemove(token, out var consumed) || !ReferenceEquals(consumed, offer)) throw Missing();
                    created = CreateLease(offer, request.CancellationToken); frame.Lease = created; frame.Source = offer.Source; frame.Offered = offer;
                    Set(dto, "OpenToken", offer.NativeToken);
                }
                else
                {
                    // Resolve membership before a real provider can open a raw
                    // public token. A forged public ItemId cannot authorize a
                    // predictable private provider token.
                    ValidatePublicOpen(frame, token).GetAwaiter().GetResult();
                }
            }
            else
            {
                var id = Get(dto, "LiveStreamId") as string ?? "";
                if (id.StartsWith(LivePrefix, StringComparison.Ordinal))
                {
                    if (!Leases.TryGetValue(id, out var lease) || !lease.Credential.Same(credential) || lease.Consumer != consumer
                        || !lease.Current(true, true) || mode == "Bytes" && lease.Source.SourceId != itemId) throw Missing();
                    frame.Lease = lease; frame.Source = lease.Source;
                    Set(dto, "LiveStreamId", lease.RawId);
                    if (mode == "Bytes") PrepareLiveReader(frame);
                }
                else if (_history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, id)) throw Missing();
            }
            if (!frame.Allowed()) throw Missing();
            if ((mode is "HlsManifest" or "HlsLive" || frame.CaptionIndex.HasValue)
                && request.Headers.Get("Accept-Encoding") is { Length: > 0 } encoding)
            {
                // The native writer can compress the manifest before returning
                // it. Rewrite only plain UTF-8, and avoid compressing a private
                // response that contains protected references.
                frame.PlaylistEncoding = encoding;
                request.Headers.Set("Accept-Encoding", "identity");
                if (request.Headers.Get("Accept-Encoding") != "identity") throw Missing();
            }
            Current.Value = frame; state = frame;
            if (mode == "HlsManifest" && SubtitleManifest(frame)) { result = SubtitlePlaylist(frame); return false; }
            if (frame.CaptionIndex.HasValue) { result = CaptionResult(frame); return false; }
            if (frame.Fragments != null && !frame.FragmentLeader) { result = FragmentResult(frame); return false; }
            if (mode == "HlsCachedBytes") { result = CachedHlsResult(frame); return false; }
            return true;
        }
        catch (Exception error)
        {
            if (prepared != null) Abort(prepared);
            if (created != null) { created.NativeEnded.TrySetResult(true); _ = BeginCloseLease(created); }
            Volatile.Write(ref _lastFailure, "Before:" + error.GetBaseException().GetType().Name);
            Interlocked.Increment(ref _denied); result = Task.FromException<object>(Missing()); return false;
        }
    }
    internal static void Restore(Frame frame) { if (ReferenceEquals(Current.Value, frame)) Current.Value = frame.Previous; }
    private static void RestorePlaylistEncoding(Frame frame)
    {
        var encoding = Interlocked.Exchange(ref frame.PlaylistEncoding, null);
        if (encoding != null) frame.Request.Headers.Set("Accept-Encoding", encoding);
    }
    internal static void Abort(Frame frame)
    {
        if (frame.FragmentLeader) frame.Fragments?.Completed.TrySetResult(null);
        RestorePlaylistEncoding(frame);
        Restore(frame); frame.NativeActive = false; PersonalYouTubeStaticSourceGate.Abort(frame.FileScope);
        PersonalYouTubeStaticSourceGate.End(frame.FileScope);
        if (frame.OwnsConversion && frame.Converted is { } converted)
        {
            try
            {
                converted.Cancellation.Cancel();
                _ledger!.Revoke(identity => identity == converted.Identity);
            }
            catch (Exception error) { Volatile.Write(ref _lastFailure, "Abort:" + error.GetType().Name); }
            finally { converted.Produced.TrySetResult(true); }
        }
        if (frame.Mode is "Open" or "FileBytes" or "HlsBytes" or "HlsLive" or "HlsCachedBytes" && frame.Lease != null) { frame.Lease.NativeEnded.TrySetResult(true); _ = BeginCloseLease(frame.Lease); }
    }
    internal static Task<object> AfterExecute(Task<object> task, Frame frame)
    {
        Restore(frame);
        if (frame.Mode == "Open" && frame.Lease != null) _ = SignalNativeEnd(task, frame.Lease);
        return WaitForHttp(CompleteHttp(task, frame), frame);
    }
    private static async Task<object> WaitForHttp(Task<object> completion, Frame frame)
    {
        var limit = frame.Converted == null ? PersonalYouTubeTransferLease.MaximumWait : TimeSpan.FromMinutes(2);
        try
        {
            return await completion.WaitAsync(limit, frame.Request.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            // The native task retains its own handles until it actually
            // leaves CompleteHttp. Never signal Produced just for a timeout.
            frame.Abandoned = true;
            _ = DrainLateResult(completion);
            if (frame.Lease != null && (frame.Mode is "Open" or "FileBytes" or "HlsLive"
                || frame.FragmentLeader || frame.Converted is { Ready: false }))
                _ = BeginCloseLease(frame.Lease);
            RestorePlaylistEncoding(frame);
            PersonalYouTubeItemListGate.DiscardPrivateResult(null, frame.Request.Response);
            throw Missing();
        }
    }
    private static async Task DrainLateResult(Task<object> completion)
    {
        try { PersonalYouTubeItemListGate.DiscardPrivateResult(await completion.ConfigureAwait(false), null); }
        catch (Exception) { /* CompleteHttp records native failures and owns cleanup. */ }
    }
    private static async Task SignalNativeEnd(Task task, LiveLease lease)
    {
        try { await task.ConfigureAwait(false); }
        catch { }
        finally { lease.NativeEnded.TrySetResult(true); }
    }
    private static MediaSourceInfo PublicSource(MediaSourceInfo source, LiveLease? lease)
    {
        var copy = Copy(source);
        if (lease == null)
        {
            if (PrivatePath(copy.Path) || !string.IsNullOrEmpty(copy.LiveStreamId)
                && _history!.Contains(PersonalYouTubeLiveHistory.ReferenceKind.Live, copy.LiveStreamId)) throw Missing();
            return copy;
        }
        if (lease.Input == null || !SamePath(copy.Path, lease.Input.NativePath)) throw Missing();
        copy.Path = lease.Source.Path; copy.LiveStreamId = lease.OpaqueId; copy.OpenToken = null;
        copy.DirectStreamUrl = RewriteLiveUrl(copy.DirectStreamUrl, lease);
        copy.TranscodingUrl = RewriteLiveUrl(copy.TranscodingUrl, lease);
        return copy;
    }
    private static string? RewriteLiveUrl(string? value, LiveLease lease)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Replace(Uri.EscapeDataString(lease.RawId), Uri.EscapeDataString(lease.OpaqueId), StringComparison.Ordinal)
            .Replace(lease.RawId, lease.OpaqueId, StringComparison.Ordinal);
    }
    private static async Task<object> CompleteHttp(Task<object> task, Frame frame)
    {
        object? result = null;
        var stage = "NativeResult";
        try
        {
            result = await task.ConfigureAwait(false);
            if (!frame.Allowed()) throw Missing();
            if (frame.Mode is "Bytes" or "FileBytes" && frame.Converted != null)
                result = await CompleteConversion(frame, result).ConfigureAwait(false);
            if (frame.Mode == "HlsManifest") result = CompleteHlsManifest(frame, result);
            if (frame.Mode == "HlsBytes" && frame.CaptionIndex == null && (frame.Fragments == null || frame.FragmentLeader))
                result = await CompleteHlsSegment(frame, result).ConfigureAwait(false);
            if (frame.Mode == "HlsLive") result = await CompleteLiveHls(frame, result).ConfigureAwait(false);
            if (frame.Mode == "Open" && frame.Lease is { } lease)
            {
                stage = "OpenedSource";
                if (result is not LiveStreamResponse response || string.IsNullOrEmpty(lease.RawId)
                    || response.MediaSource.LiveStreamId != lease.RawId || response.MediaSource.Id != lease.Media?.Id
                    || lease.Input == null || !SamePath(response.MediaSource.Path, lease.Input.NativePath) || !NativeRegistrationCurrent(lease)) throw Missing();
                var outputs = new List<(string Path, bool Original)> { (lease.Source.Path, true) };
                stage = "Attestation";
                if (OperatingSystem.IsWindows()) outputs.Add((lease.Input!.NativePath, false));
                _ledger!.Attest(lease.Identity.JobItemId, outputs, frame.Request.CancellationToken); lease.Ready = true;
                if (!lease.Current()) throw Missing();
                result = new LiveStreamResponse { MediaSource = PublicSource(response.MediaSource, lease) };
                Interlocked.Increment(ref _opened);
            }
            else if (frame.Mode == "Info" && result is MediaSourceInfo source) result = PublicSource(source, frame.Lease);
            else if (frame.Mode == "Close" && frame.Lease != null) await CloseLease(frame.Lease).ConfigureAwait(false);
            var native = result?.GetType().FullName is "Emby.Server.Implementations.HttpServer.StreamWriter"
                or "Emby.Server.Implementations.HttpServer.FileWriter" or "Emby.Server.Implementations.Services.EmptyHttpResult";
            if (!native)
            {
                stage = "Snapshot";
                if (result != null) result = _json!.DeserializeFromString(_json.SerializeToString(result), result.GetType());
                result = result == null ? _results!.GetResult(frame.Request, Array.Empty<byte>(), "application/json", new Dictionary<string, string>())
                    : _results!.GetResult(frame.Request, result, new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
            }
            if (result is IHasHeaders headers) headers.Headers["Cache-Control"] = "no-store, private";
            frame.OutputEpoch = PersonalYouTubeNativeSourceBarrier.Snapshot().Version;
            stage = "Writer";
            frame.OutputAuthority = PersonalYouTubeSourceAuthorityStamp.Read(_directory!, frame.Credential.UserId);
            if (!frame.Allowed()) throw Missing();
            var fileAllowed = frame.FileScope == null ? null : PersonalYouTubeStaticSourceGate.ProtectResult(frame.FileScope, result!);
            PersonalYouTubeItemListGate.RegisterWriter(result!, frame.Credential.UserId,
                () => frame.Allowed() && (fileAllowed?.Invoke() ?? true), frame.FileScope != null || frame.HlsBodyReader != null);
            return result!;
        }
        catch (Exception error)
        {
            var failure = error.GetBaseException();
            Volatile.Write(ref _lastFailure, "Complete:" + frame.Mode + ":" + stage + ":" + frame.Boundary + ":" + failure.GetType().Name
                + ":" + failure.TargetSite?.DeclaringType?.FullName + "." + failure.TargetSite?.Name);
            PersonalYouTubeStaticSourceGate.Abort(frame.FileScope);
            PersonalYouTubeItemListGate.DiscardPrivateResult(result, frame.Abandoned ? null : frame.Request.Response);
            if (frame.Mode == "Open" && frame.Lease != null) await CloseLease(frame.Lease).ConfigureAwait(false);
            if (frame.Mode is "FileBytes" or "HlsLive" || frame.FragmentLeader
                || frame.Mode == "HlsBytes" && frame.Fragments == null && frame.CaptionIndex == null)
                if (frame.Lease != null) _ = BeginCloseLease(frame.Lease);
            throw Missing();
        }
        finally
        {
            if (frame.FragmentLeader) frame.Fragments?.Completed.TrySetResult(null);
            RestorePlaylistEncoding(frame);
            try
            {
                // Cached and parallel segment readers only borrow the
                // conversion. Only its creator can finish native production.
                if (frame.OwnsConversion && frame.Converted is { Ready: false } converted)
                {
                    converted.Cancellation.Cancel();
                    await StopConversion(converted).ConfigureAwait(false);
                    _ledger!.Revoke(identity => identity == converted.Identity);
                    if (converted.Options != null && Interlocked.Exchange(ref converted.CompletedCallback, 1) == 0)
                        (Get(converted.Options, "OnError") as Action)?.Invoke();
                }
            }
            catch
            {
                if (frame.Lease != null) _ = BeginCloseLease(frame.Lease);
                throw;
            }
            finally
            {
                frame.NativeActive = false;
                try { PersonalYouTubeStaticSourceGate.End(frame.FileScope); }
                finally { if (frame.OwnsConversion) frame.Converted?.Produced.TrySetResult(true); }
            }
        }
    }
}
