using Emby.YouTubePlugin;
using System.Text.Json;

var results = new List<object>();
var temporary = Path.GetTempFileName();
void Check(string name, bool valid, Action action) {
    bool accepted;
    try { action(); accepted = true; } catch (ArgumentException) { accepted = false; }
    results.Add(new { Name = name, Passed = accepted == valid });
    if (accepted != valid) throw new Exception(name);
}
void Validate(bool enabled = false, string path = "", int videos = 50, long video = 1048576, long collection = 2097152, long storage = 4194304)
    => PersonalYouTubeConfigurationValidation.Validate(enabled, path, path, path, videos, video, collection, storage);
try {
    Check("disabled-empty-tools", true, () => Validate());
    Check("enabled-existing-files", true, () => Validate(true, temporary));
    Check("enabled-empty-tools", true, () => Validate(true));
    Check("relative-path", false, () => Validate(path: "tool.exe"));
    Check("missing-absolute-file", false, () => Validate(path: temporary + ".missing"));
    Check("directory-is-not-tool", false, () => Validate(path: Path.GetDirectoryName(temporary)!));
    Check("control-character", false, () => Validate(path: temporary + "\n"));
    Check("zero-videos", false, () => Validate(videos: 0));
    Check("too-many-videos", false, () => Validate(videos: 10001));
    Check("oversized-video", false, () => Validate(video: 4294967297));
    Check("video-over-collection", false, () => Validate(video: 3145728));
    Check("collection-over-storage", false, () => Validate(collection: 5242880));
    Check("oversized-budget", false, () => Validate(storage: 1099511627777));
    Check("maximum-boundaries", true, () => Validate(videos: 10000, video: 4294967296, collection: 1099511627776, storage: 1099511627776));
    var publisher = File.ReadAllText("src/Personal/Fixtures/PersonalYouTubeNativePublisher.cs");
    if (!publisher.Contains("video.Overview = metadata.Description.Replace(\"<\", \"&lt;\").Replace(\">\", \"&gt;\");")) throw new Exception("Reinspect metadata path.");
    foreach (var raw in new[] { "Rock & roll", "It's \"quoted\"", "Rock &amp; roll", "<script>alert('synthetic')</script>" })
    {
        var overview = raw.Replace("<", "&lt;").Replace(">", "&gt;");
        var passed = !overview.Contains('<') && !overview.Contains('>') && (raw.Contains('<') || overview == raw);
        results.Add(new { Name = "metadata-current-publisher-expression", Input = raw, Overview = overview, Passed = passed, Limitation = "Expression reproduction; rendering is proven by the web/TV runs" });
        if (!passed) throw new Exception("Overview encoding " + raw);
    }
} finally { File.Delete(temporary); }
results.Add(new { Name = "temporary-tool-file-removed", Passed = !File.Exists(temporary) });
Console.WriteLine(JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
