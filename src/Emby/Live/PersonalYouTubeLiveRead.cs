using MediaBrowser.Model.Services;
using MediaBrowser.Model.IO;
using System.Reflection;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    private static void AfterStreamState(MethodBase __originalMethod, ref object __result)
    {
        var frame = Current.Value;
        if (frame?.NativeActive != true || frame.Mode is not ("Bytes" or "FileBytes" or "HlsBytes" or "HlsLive") || frame.Lease == null) return;
        __result = typeof(PersonalYouTubeLiveGate).GetMethod(nameof(BindStreamState), All)!
            .MakeGenericMethod(((MethodInfo)__originalMethod).ReturnType.GetGenericArguments()[0]).Invoke(null, new[] { __result, frame })!;
    }
    private static async Task<T> BindStreamState<T>(Task<T> task, Frame frame) where T : class
    {
        var state = await task.ConfigureAwait(false);
        frame.Boundary = "StateResult";
        var lease = frame.Lease ?? throw Missing();
        var media = Get(state, "MediaSource") as MediaSourceInfo ?? throw Missing();
        if (lease.FileTransport)
        {
            frame.Boundary = "FileSourceValidation";
            if (!frame.Allowed() || lease.Input == null || media.Protocol != MediaProtocol.File || media.IsInfiniteStream
                || !(SamePath(media.Path, lease.Source.Path) || frame.Mode is "HlsBytes" or "HlsLive" && SamePath(media.Path, lease.Input.NativePath))) throw Missing();
            // These are independent native encoding fields, populated before
            // GetState returns; assigning MediaSource does not update them.
            if (!SamePath(Get(state, "DirectMediaPath") as string ?? "", media.Path)
                || !SamePath(Get(state, "MediaPath") as string ?? "", media.Path)) throw Missing();
            frame.Boundary = "FileSourceClone";
            var copy = Copy(media); copy.Path = lease.Input.NativePath;
            frame.Boundary = "FileSourceAssignment";
            Set(state, "MediaSource", copy); media = copy;
            Set(state, "DirectMediaPath", lease.Input.NativePath);
            Set(state, "MediaPath", lease.Input.NativePath);
        }
        frame.Boundary = "FrozenStateValidation";
        if (!frame.Allowed() || lease.Input == null || media.Protocol != MediaProtocol.File || media.IsInfiniteStream
            || !SamePath(media.Path, lease.Input.NativePath) || !ReferenceEquals(Get(state, "LiveStream"), lease.NativeStream)) throw Missing();
        // A sealed finite file uses the native file transport. The native
        // push writer assumes ILiveStream.CopyToAsync even for providers that
        // do not implement it. Keep the registered consumer lease; detach
        // only this request's push transport before native ProcessRequest.
        Set(state, "LiveStream", null);
        frame.Boundary = "DirectPathValidation";
        if (!SamePath(Get(state, "DirectMediaPath") as string ?? "", lease.Input.NativePath)) throw Missing();
        if (frame.Converted is { } conversion)
        {
            if (!conversion.Current(false)) throw Missing();
            conversion.NativeState = state;
            frame.Boundary = "OutputPathAssignment";
            Set(state, "OutputFilePath", conversion.Path);
        }
        frame.Boundary = "BoundState";
        return state;
    }
    private static void PrepareLiveReader(Frame frame)
    {
        var lease = frame.Lease ?? throw Missing();
        var isStatic = Get(frame.Dto, "Static") is true
            || PersonalYouTubeNativeAccess.IsOriginalStaticStream(Get(frame.Dto, "StreamFileName") as string);
        if (lease.Input == null || lease.Media == null) throw Missing();
        var source = Get(frame.Dto, "MediaSourceId") as string;
        if (!string.IsNullOrEmpty(source) && source != lease.Media.Id) throw Missing();
        if (!isStatic)
        {
            frame.Converted = BeginConversion(frame);
            frame.OwnsConversion = true;
        }
        else Set(frame.Dto, "Static", true);
        if (frame.Mode == "HlsLive") return;
        frame.FileScope = PersonalYouTubeStaticSourceGate.Begin(frame.Request,
            path => frame.Mode == "HlsBytes" ? HlsOutputAllowed(frame, path) : frame.Allowed() && lease.Current() && (frame.Converted is { } converted
                ? converted.Current() && converted.Input != null && SamePath(path, converted.Input.NativePath)
                : SamePath(path, lease.Input.NativePath)),
            (path, offset, count, cancel) => frame.Mode == "HlsBytes" ? OpenHlsInput(frame, path, offset, count, cancel)
                : OpenLiveInput(frame, lease, path, offset, count, cancel));
    }
    private static Task<StreamHandler> OpenLiveInput(Frame frame, LiveLease lease, string path, long offset, long count, CancellationToken cancel, bool closeOnDispose = true)
    {
        cancel.ThrowIfCancellationRequested();
        var input = frame.Converted?.Input ?? lease.Input;
        if (!frame.Allowed() || !lease.Current(true, true) || input == null || !SamePath(path, input.NativePath)
            || frame.Converted is { } converted && !converted.Current()) throw Missing();
        var stream = input.OpenRead(cancel);
        try
        {
            var total = stream.Length;
            if (total != (frame.Converted?.Length ?? lease.Source.Length) || offset < 0 || offset > total) throw Missing();
            var size = count > 0 ? Math.Min(count, total - offset) : total - offset;
            stream.Position = offset;
            Interlocked.Increment(ref _reads);
            return Task.FromResult(new StreamHandler { Stream = new LiveReader(stream, size, frame, closeOnDispose), Length = size, TotalLength = total });
        }
        catch { stream.Dispose(); throw; }
    }
    private sealed class LiveReader : Stream
    {
        private readonly Stream _stream;
        private readonly long _length;
        private readonly Frame _frame;
        private readonly bool _closeOnDispose;
        private readonly IDisposable? _ownedInput;
        private long _position;
        internal LiveReader(Stream stream, long length, Frame frame, bool closeOnDispose, IDisposable? ownedInput = null)
        { _stream = stream; _length = length; _frame = frame; _closeOnDispose = closeOnDispose; _ownedInput = ownedInput; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void Check()
        {
            _frame.Request.CancellationToken.ThrowIfCancellationRequested();
            if (!_frame.AllowedForIO(reading: true)
                || (_frame.Lease == null && !ReferenceEquals(_frame.HlsBodyReader, this))
                || _frame.Converted is { } converted && !converted.OutputCurrent(_frame.Lease))
            {
                try { PersonalYouTubeItemListGate.DiscardPrivateResult(null, _frame.Request.Response); } catch { }
                throw Missing();
            }
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Check(); var read = _stream.Read(buffer, offset, (int)Math.Min(65536, Math.Min(count, _length - _position)));
            Check(); _position += read; return read;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(); var read = await _stream.ReadAsync(buffer[..(int)Math.Min(65536, Math.Min(buffer.Length, _length - _position))], cancellationToken).ConfigureAwait(false);
            Check(); _position += read; return read;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long length) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _stream.Dispose(); } finally { _ownedInput?.Dispose(); }
                if (_closeOnDispose && _frame.Lease?.FileTransport == true && _frame.Mode is not ("HlsBytes" or "HlsLive" or "HlsCachedBytes")) _ = BeginCloseLease(_frame.Lease);
            }
            base.Dispose(disposing);
        }
    }
}
