using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Emby.YouTubePlugin;

// Runs one media tool with everything it starts. Process.Kill(true) cannot
// find children whose parent has already exited, and those children keep the
// output pipes open. Windows therefore uses a job object which the kernel
// closes with the server. Linux children carry an inherited marker that is
// also found again after a killed server restarts.
internal static class PersonalYouTubeToolProcess
{
    internal sealed record Result(int ExitCode, string Output, string Error);
    private const string Marker = "EMBY_PERSONAL_YOUTUBE_TOOL";
    internal static TimeSpan PipeGrace { get; set; } = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(10);
    private static string Scope(string directory) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory)))) + ":";

    internal static ProcessStartInfo Command(string directory, string tool, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(tool) {
            // Windows CreateProcess rejects a current directory beyond
            // MAX_PATH, even when the downloader supports long output
            // filenames. The owner/generation/task staging hierarchy can
            // cross that limit. Outputs remain absolute and task-owned;
            // use the existing private root only as the process cwd.
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if(OperatingSystem.IsLinux())
        {
            // Emby can set its private native-library search path on the
            // server process. Inheriting it crashes unrelated Linux tools
            // (confirmed for yt-dlp, Node and FFmpeg in the Docker image).
            // Configured tool wrappers may establish their own environment.
            start.Environment.Remove("LD_LIBRARY_PATH");
            start.Environment.Remove("LD_PRELOAD");
        }
        foreach(var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }
    internal static Task<Result> RunAsync(string directory, string tool, IEnumerable<string> arguments,
        TimeSpan limit, Action? poll, CancellationToken cancellationToken)
        => RunAsync(directory, Command(directory, tool, arguments), limit, poll, cancellationToken);
    internal static async Task<Result> RunAsync(string directory, ProcessStartInfo start,
        TimeSpan limit, Action? poll, CancellationToken cancellationToken)
    {
        var marker = Scope(directory) + Guid.NewGuid().ToString("N");
        start.Environment[Marker] = marker;
        cancellationToken.ThrowIfCancellationRequested();
        Process process;
        try { process = Process.Start(start) ?? throw new PersonalYouTubeJobFailure("MediaToolsUnavailable"); }
        catch(System.ComponentModel.Win32Exception) { throw new PersonalYouTubeJobFailure("MediaToolsUnavailable"); }
        using(process)
        {
            using var job = OperatingSystem.IsWindows() ? WindowsJob.Create(process) : null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(limit);
            var output = new Tail(process.StandardOutput); var error = new Tail(process.StandardError);
            var drained = Task.WhenAll(output.Completion, error.Completion);
            var exit = process.WaitForExitAsync(CancellationToken.None);
            try
            {
                while(!exit.IsCompleted)
                {
                    Expired(deadline.Token, cancellationToken);
                    poll?.Invoke();
                    await Task.WhenAny(exit, Task.Delay(250, deadline.Token)).ConfigureAwait(false);
                }
                // A finished tool may leave a helper holding its pipes. Its
                // output is no longer needed after a short grace period.
                await Task.WhenAny(drained, Task.Delay(PipeGrace, deadline.Token)).ConfigureAwait(false);
                Expired(deadline.Token, cancellationToken);
            }
            finally
            {
                try { if(!process.HasExited) process.Kill(entireProcessTree: true); }
                catch(Exception failure) when(failure is InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception) { }
                job?.Terminate();
                if(OperatingSystem.IsLinux()) KillMarked(marker);
                await Task.WhenAny(Task.WhenAll(exit, drained), Task.Delay(KillWait, CancellationToken.None)).ConfigureAwait(false);
            }
            if(!exit.IsCompleted) throw new PersonalYouTubeJobFailure("MediaToolStuck");
            return new(process.ExitCode, output.Text, error.Text);
        }
    }
    // Local fixture jobs probe the configured media tools. An absolute path
    // alone says nothing about architecture, execute bits or loader support.
    internal static async Task<string> ProbeAsync(string directory, string downloader, string ffmpeg, string node,
        CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(ffmpeg)) throw new PersonalYouTubeJobFailure("MediaToolsUnavailable");
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        var versions = new List<string>();
        foreach (var (path, flag, prefix) in new[] {
            (downloader, "--version", ""), (node, "--version", "v"),
            (ffmpeg, "-version", "ffmpeg version "), (probe, "-version", "ffprobe version ") })
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new PersonalYouTubeJobFailure("MediaToolsUnavailable");
            var result = await RunAsync(directory, path, new[] { flag }, TimeSpan.FromSeconds(15), null, token).ConfigureAwait(false);
            var line = result.Output.Split('\n')[0].Trim();
            if (result.ExitCode != 0 || !line.StartsWith(prefix, StringComparison.Ordinal)
                || line.Length <= prefix.Length || (flag == "--version" && !char.IsDigit(line[prefix.Length])))
                throw new PersonalYouTubeJobFailure("MediaToolsUnavailable");
            versions.Add(line);
        }
        // Tool output is untrusted. Report only a fingerprint for comparisons.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", versions))));
    }
    private static void Expired(CancellationToken deadline, CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        // A time limit is a failure the owner must see, not a cancellation.
        if(deadline.IsCancellationRequested) throw new PersonalYouTubeJobFailure("MediaToolTimeout");
    }
    // Remove tools left by a killed server before its staging is reused.
    internal static void KillAbandoned(string directory)
    { if(OperatingSystem.IsLinux()) KillMarked(Scope(directory)); }
    private static void KillMarked(string prefix)
    {
        var expected = Encoding.UTF8.GetBytes(Marker + "=" + prefix);
        // Repeat for a child started while the previous pass was reading.
        for(var pass = 0; pass < 20; pass++)
        {
            var found = false;
            foreach(var path in Directory.EnumerateDirectories("/proc"))
            {
                if(!int.TryParse(Path.GetFileName(path), out var id) || id == Environment.ProcessId) continue;
                try
                {
                    var environment = File.ReadAllBytes(Path.Combine(path, "environ"));
                    var at = environment.AsSpan().IndexOf(expected);
                    if(at < 0 || at > 0 && environment[at - 1] != 0) continue;
                    found = true;
                    using var process = Process.GetProcessById(id); process.Kill();
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException
                    or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            if(!found) return;
            Thread.Sleep(25);
        }
    }
    // Only the end is kept, in memory, to choose a fixed error code. Tool
    // output can contain addresses and is never logged or returned to users.
    private sealed class Tail
    {
        private readonly StringBuilder _text = new();
        internal Task Completion { get; }
        internal string Text { get { lock(_text) return _text.ToString(); } }
        internal Tail(StreamReader reader) => Completion = ReadAsync(reader);
        // A separate method: see PersonalYouTubeStorageBudget.CheckVolumeLocked.
        private void Append(char[] buffer, int count)
        {
            lock(_text)
            {
                _text.Append(buffer, 0, count);
                if(_text.Length > 32768) _text.Remove(0, _text.Length - 16384);
            }
        }
        private async Task ReadAsync(StreamReader reader)
        {
            var buffer = new char[2048]; int count;
            try
            {
                while((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
                    Append(buffer, count);
            }
            catch(Exception error) when(error is IOException or ObjectDisposedException or OperationCanceledException) { }
        }
    }
    private sealed class WindowsJob : IDisposable
    {
        private IntPtr _handle;
        internal static WindowsJob? Create(Process process)
        {
            var handle = CreateJobObject(IntPtr.Zero, null);
            if(handle == IntPtr.Zero) return null;
            var limits = new ExtendedLimits(); limits.Basic.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
            bool assigned;
            try { assigned = SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()) && AssignProcessToJobObject(handle, process.Handle); }
            catch(InvalidOperationException) { assigned = false; }
            if(assigned) return new() { _handle = handle };
            CloseHandle(handle); return null;
        }
        internal void Terminate() { if(_handle != IntPtr.Zero) TerminateJobObject(_handle, 1); }
        public void Dispose() { var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero); if(handle != IntPtr.Zero) CloseHandle(handle); }
        [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
        {
            internal long PerProcessUserTimeLimit, PerJobUserTimeLimit; internal uint LimitFlags; internal UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            internal uint ActiveProcessLimit; internal UIntPtr Affinity; internal uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
        {
            internal BasicLimits Basic; internal ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            internal UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateJobObjectW")] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(IntPtr job, int type, ref ExtendedLimits limits, uint length);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateJobObject(IntPtr job, uint code);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    }
}
