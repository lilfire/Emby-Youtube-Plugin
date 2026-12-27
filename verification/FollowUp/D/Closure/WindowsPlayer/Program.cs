using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Exercise Windows' actual MediaPlayer, without opening a window or logging the URI.
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var input = JsonDocument.Parse(Console.In.ReadToEnd());
        var address = new Uri(input.RootElement.GetProperty("Url").GetString()!);
        if (address.Scheme != "http" || address.Host != "127.0.0.1" || address.Port is not (18180 or 18182)
            || !address.AbsolutePath.StartsWith("/emby/", StringComparison.OrdinalIgnoreCase)
            || address.UserInfo != "") throw new ArgumentException("Expected isolated player fixture");
        bool seek = input.RootElement.GetProperty("Seek").GetBoolean();
        var player = new MediaPlayer { Volume = 0, ScrubbingEnabled = true };
        var clock = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var events = new List<string>();
        var pixels = new Dictionary<string, int>();
        int length = 0, width = 0, height = 0, progress = 0, before = 0, after = 0;
        long? seekClock = null;
        player.MediaOpened += (_, _) =>
        {
            events.Add("Opened");
            width = player.NaturalVideoWidth;
            height = player.NaturalVideoHeight;
            if (player.NaturalDuration.HasTimeSpan)
                length = (int)player.NaturalDuration.TimeSpan.TotalMilliseconds;
        };
        player.MediaEnded += (_, _) => { events.Add("Ended"); frame.Continue = false; };
        player.MediaFailed += (_, error) =>
        {
            events.Add("Failed");
            events.Add(error.ErrorException.GetType().Name);
            frame.Continue = false;
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            if (clock.ElapsedMilliseconds > 14000) { events.Add("Timeout"); frame.Continue = false; return; }
            if (width <= 0 || height <= 0) return;
            int now = (int)player.Position.TotalMilliseconds;
            progress = Math.Max(progress, now);
            var visual = new DrawingVisual();
            using (var scene = visual.RenderOpen())
                scene.DrawVideo(player, new Rect(0, 0, 160, 90));
            var target = new RenderTargetBitmap(160, 90, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var pixel = new byte[4];
            target.CopyPixels(new Int32Rect(80, 45, 1, 1), pixel, 4, 0);
            var color = pixel[0] > 180 && Math.Max(pixel[1],pixel[2]) < 75 ? "blue"
                : pixel[2] > 180 && Math.Max(pixel[0],pixel[1]) < 75 ? "red" : "other";
            pixels[color] = pixels.GetValueOrDefault(color) + 1;
            if (seekClock.HasValue && color != "other") after++;
            if (seek && seekClock == null && now >= 400 && now < 1800 && color != "other")
            {
                before = now;
                seekClock = clock.ElapsedMilliseconds;
                player.Position = TimeSpan.FromSeconds(4);
            }
            if (seek ? now >= 4200 && after >= 3 : now >= 700) frame.Continue = false;
        };
        timer.Start();
        player.Open(address);
        player.Play();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        player.Close();
        var engine = typeof(MediaPlayer).Assembly;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Engine = "Windows MediaPlayer", Version = FileVersionInfo.GetVersionInfo(engine.Location).FileVersion,
            EngineSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(engine.Location))),
            Events = events, VideoWidth = width, VideoHeight = height, Samples = pixels.Values.Sum(),
            Colors = pixels, LengthMs = length, ProgressMs = progress, BeforeSeekMs = before,
            SamplesAfterSeek = after, SeekElapsedMs = clock.ElapsedMilliseconds - seekClock,
            ElapsedMs = clock.ElapsedMilliseconds
        }));
    }
}
