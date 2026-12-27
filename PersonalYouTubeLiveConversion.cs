using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    // Finite private conversions finish and freeze before any response bytes.
    // Emby's actual progressive pipeline owns codec selection and FFmpeg.
    internal sealed class Conversion
    {
        internal readonly PersonalYouTubeSyncLedger.Identity Identity;
        internal readonly LiveLease Lease;
        internal readonly string Path, Directory;
        internal string ContentType;
        internal readonly CancellationTokenSource Cancellation;
        private readonly CancellationTokenRegistration _requestAbort;
        internal readonly TaskCompletionSource<bool> Produced = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal object? NativeState;
        internal volatile object? NativeJob;
        internal readonly object StopGate = new();
        internal Task? Stopping;
        internal bool RestoreSegmentMode;
        internal object? Options;
        internal PersonalYouTubeSyncInput? Input;
        internal long Length;
        internal string? FragmentPlaylist;
        internal int CompletedCallback;
        internal volatile bool Ready;
        internal Conversion(PersonalYouTubeSyncLedger.Entry entry, LiveLease lease, CancellationToken cancel, string container, string contentType)
        {
            Identity = entry.Identity; Lease = lease; Directory = entry.Directory; Path = System.IO.Path.Combine(Directory, "output." + container);
            ContentType = contentType;
            Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lease.Cancellation.Token);
            _requestAbort = cancel.Register(static source => ((CancellationTokenSource)source!).Cancel(), Cancellation);
        }
        internal void EndRequestOwnership() => _requestAbort.Dispose();
        internal bool Current(bool ready = true) => Lease.Current() && OutputCurrent(Lease, ready);
        internal bool OutputCurrent(LiveLease? checkedLease, bool ready = true)
            => ReferenceEquals(checkedLease, Lease) && !Lease.Closed && !Cancellation.IsCancellationRequested
            && _ledger!.Find(Identity.JobItemId) is { } entry && entry.Identity == Identity
            && entry.State == (Ready ? "Ready" : "Preparing") && (!ready || Ready);
    }
    private static object? _encodingManager;
    private static MethodInfo? _killConversion;
    private static Conversion BeginConversion(Frame frame)
    {
        var lease = frame.Lease ?? throw Missing();
        var id = Interlocked.Increment(ref _sequence); if (id <= 0) throw Missing();
        var identity = lease.Identity with { JobId = id, JobItemId = id, Profile = "NativeLiveProgressive|" + lease.Consumer + "|" + id };
        var container = frame.Mode is "HlsBytes" or "HlsLive" ? "m3u8" : frame.Mode == "FileBytes" ? (Get(frame.Dto, "Container") as string ?? "mp4").ToLowerInvariant() : "mp4";
        if (!System.Text.RegularExpressions.Regex.IsMatch(container, "\\A[a-z0-9]{1,12}\\z")) throw Missing();
        var audio = frame.Dto.GetType().Name.Contains("Audio", StringComparison.Ordinal);
        var contentType = container switch { "mp3" => "audio/mpeg", "aac" => "audio/aac", "flac" => "audio/flac",
            "wav" => "audio/wav", "ogg" or "opus" => "audio/ogg", "webm" => audio ? "audio/webm" : "video/webm",
            _ => audio ? "audio/mp4" : "video/mp4" };
        var cancel = frame.Request.CancellationToken;
        var entry = _ledger!.Begin(identity, cancel);
        try
        {
            using var admission = PersonalYouTubeTransferLease.EnterMonitor(lease.Gate, cancel);
            if (lease.Closed) throw Missing();
            var conversion = new Conversion(entry, lease, cancel, container, contentType);
            if (lease.Conversions.TryAdd(id, conversion)) return conversion;
            conversion.EndRequestOwnership();
            conversion.Cancellation.Dispose();
            throw Missing();
        }
        catch
        {
            _ledger.Revoke(job => job == identity);
            _ledger.Purge(id);
            throw;
        }
    }
    private static void BeforeConversion(object __0, string __1, ref CancellationToken __2)
    {
        var frame = Current.Value;
        if (frame?.NativeActive != true || frame.Mode is not ("Bytes" or "FileBytes" or "HlsBytes" or "HlsLive") || frame.Converted == null)
        {
            if (Get(__0, "MediaSource") is MediaBrowser.Model.Dto.MediaSourceInfo source && PrivatePath(source.Path)) throw Missing();
            return;
        }
        var conversion = frame.Converted;
        frame.Boundary = "EncoderStartValidation";
        if (!frame.Allowed() || !conversion.Current(false) || !ReferenceEquals(conversion.NativeState, __0)
            || !SamePath(__1, conversion.Path) || !SamePath(Get(__0, "OutputFilePath") as string ?? "", conversion.Path)
            || Get(__0, "MediaSource") is not MediaBrowser.Model.Dto.MediaSourceInfo media
            || !SamePath(media.Path, conversion.Lease.Input!.NativePath)) throw Missing();
        __2 = conversion.Cancellation.Token;
        frame.Boundary = "EncoderStarting";
    }
    private static void AfterConversionStart(MethodBase __originalMethod, ref object __result)
    {
        var conversion = Current.Value?.Converted;
        if (conversion == null) return;
        __result = typeof(PersonalYouTubeLiveGate).GetMethod(nameof(CaptureConversion), All)!
            .MakeGenericMethod(((MethodInfo)__originalMethod).ReturnType.GetGenericArguments()[0]).Invoke(null, new[] { __result, conversion })!;
    }
    private static async Task<T> CaptureConversion<T>(Task<T> task, Conversion conversion) where T : class
    {
        var job = await task.ConfigureAwait(false);
        conversion.NativeJob = job;
        if (!conversion.Current(false)) { await StopConversion(conversion).ConfigureAwait(false); throw Missing(); }
        if (!SamePath(Get(job, "Path") as string ?? "", conversion.Path)) throw Missing();
        // For a VOD with only one fragment the native job can finish
        // without a single segment-complete callback. Emby then polls for
        // the missing callback even for init.mp4. Use its file-based
        // completion mode only on this private, already exited job, after
        // verifying the closed playlist, init and entire contiguous set.
        var frame = Current.Value;
        if (frame is { FragmentLeader: true, Fragments.NeedsInit: true } && ReferenceEquals(frame.Converted, conversion))
        {
            frame.Boundary = "FragmentJob";
            await WaitForFiniteHls(frame, conversion.Cancellation.Token).ConfigureAwait(false);
            if (conversion.FragmentPlaylist == null || !frame.Allowed() || !conversion.Current(false)) throw Missing();
            if (Get(job, "RequiresSegmentCompleteWorkaround") is false
                && job.GetType().GetMethod("IsSegmentComplete", All)!.Invoke(job, new object[] { "output_init.mp4" }) is false)
            {
                Set(job, "RequiresSegmentCompleteWorkaround", true);
                conversion.RestoreSegmentMode = true;
            }
            frame.Boundary = "FragmentJobFinished";
        }
        return job;
    }
    private static void CaptureProgressiveOptions(object __0)
    {
        var frame = Current.Value;
        if (frame?.NativeActive != true || frame.Converted == null)
        {
            if (PrivatePath(Get(__0, "Path") as string) || PrivatePath((Get(__0, "MediaSource") as MediaBrowser.Model.Dto.MediaSourceInfo)?.Path)) throw Missing();
            return;
        }
        var conversion = frame.Converted;
        if (!frame.Allowed() || !conversion.Current(false) || !SamePath(Get(__0, "Path") as string ?? "", conversion.Path)
            || Get(__0, "MediaSource") is not MediaBrowser.Model.Dto.MediaSourceInfo source || !SamePath(source.Path, conversion.Lease.Input!.NativePath)) throw Missing();
        conversion.Options = __0;
        if (Get(__0, "ContentType") is string contentType && contentType.Length is > 0 and < 256
            && !contentType.Contains('\r') && !contentType.Contains('\n')) conversion.ContentType = contentType;
    }
    private static Task StopConversion(Conversion conversion)
    {
        var job = conversion.NativeJob;
        if (job == null) return Task.CompletedTask;
        using var guard = PersonalYouTubeTransferLease.EnterMonitor(conversion.StopGate);
        if (conversion.Stopping is { IsCompleted: false }) return conversion.Stopping;
        if (Get(job, "HasExited") is true) return Task.CompletedTask;
        return conversion.Stopping = Task.Run(async () =>
        {
            await ((Task)_killConversion!.Invoke(_encodingManager, new object[] { job, false })!).ConfigureAwait(false);
            if (Get(job, "HasExited") is not true) throw new IOException("Native encoder is still running.");
        });
    }
    private static async Task<object> CompleteConversion(Frame frame, object result)
    {
        var conversion = frame.Converted!;
        if (frame.Mode == "FileBytes" && frame.Request.Verb == "HEAD")
        {
            // Native progressive HEAD returns empty metadata without starting
            // an encoder. Do not demand a progressive body that it never made.
            // The frozen source was validated by the normal native state path;
            // keep source/owner/generation checks on the final metadata writer.
            if (!frame.Allowed() || !conversion.Current(false) || conversion.NativeJob != null || conversion.Options != null
                || result.GetType().FullName != "Emby.Server.Implementations.HttpServer.StreamWriter"
                || result.GetType().GetField("SourceBytes", All)?.GetValue(result) is not ReadOnlyMemory<byte> bytes || !bytes.IsEmpty
                || frame.Lease?.FileTransport != true) throw Missing();
            conversion.Produced.TrySetResult(true);
            await CloseLease(frame.Lease).ConfigureAwait(false);
            PersonalYouTubeStaticSourceGate.End(frame.FileScope);
            frame.FileScope = null; frame.Converted = null; frame.Lease = null;
            if (!frame.Allowed()) throw Missing();
            return result;
        }
        var options = conversion.Options ?? throw Missing();
        var completed = Get(options, "IsCompleted") as Func<bool> ?? throw Missing();
        if (result.GetType().FullName != "Emby.Server.Implementations.HttpServer.ProgressiveStreamWriter"
            || conversion.NativeJob == null) throw Missing();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        while (Get(conversion.NativeJob, "HasExited") is not true || !completed())
        {
            if (!frame.Allowed() || !conversion.Current(false) || DateTimeOffset.UtcNow >= deadline) throw Missing();
            await Task.Delay(50, conversion.Cancellation.Token).ConfigureAwait(false);
        }
        if (!frame.Allowed() || !conversion.Current(false)) throw Missing();
        var runner = Get(conversion.NativeJob, "EncodingRunner") ?? throw Missing();
        if (Get(runner, "IsRunning") is not false || Get(runner, "LastExitCode") is not int exitCode || exitCode != 0) throw Missing();
        string digest;
        using (var output = new FileStream(conversion.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        { conversion.Length = output.Length; digest = new PersonalYouTubeTransferLease.MediaBudget(conversion.Cancellation.Token).Digest(output); }
        if (conversion.Length <= 0) throw Missing();
        conversion.Input = PersonalYouTubeSyncInput.Create(conversion.Path, conversion.Length, digest,
            System.IO.Path.Combine(conversion.Directory, ".private-inputs"), () => frame.Allowed() && conversion.OutputCurrent(frame.Lease, false), conversion.Cancellation.Token);
        var paths = new List<(string Path, bool Original)> { (conversion.Path, false) };
        if (OperatingSystem.IsWindows()) paths.Add((conversion.Input.NativePath, false));
        var attested = _ledger!.Attest(conversion.Identity.JobItemId, paths, conversion.Cancellation.Token);
        if (attested.Outputs.Any(output => output.Length != conversion.Length || output.Sha256 != digest)) throw Missing();
        conversion.Ready = true;
        if (!frame.Allowed() || !conversion.Current()) throw Missing();
        // Release the original native progressive state's completed request.
        // The separate frozen handle remains owned until consumer cleanup.
        if (Interlocked.Exchange(ref conversion.CompletedCallback, 1) == 0) (Get(options, "OnComplete") as Action)?.Invoke();
        return await _results!.GetStaticFileResult(frame.Request, new StaticFileResultOptions {
            Path = conversion.Input.NativePath,
            ContentType = conversion.ContentType,
            ResponseHeaders = new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" }
        }).ConfigureAwait(false);
    }
}
