using System.Security.Cryptography;
using System.Text.Json;
using Emby.YouTubePlugin;
using Kind = Emby.YouTubePlugin.PersonalYouTubeLiveHistory.ReferenceKind;

if (args.Length != 2) throw new ArgumentException("Fresh test directory and result file required.");
var directory = Path.GetFullPath(args[0]);
if (Directory.Exists(directory) || File.Exists(args[1])) throw new InvalidOperationException("Preserve earlier test artifacts.");
Directory.CreateDirectory(directory);
var rows = new List<object>();
void Check(string name, bool pass)
{
    rows.Add(new { Name = name, Pass = pass });
    if (!pass) throw new InvalidOperationException(name);
}
void Denies(string name, Action action)
{
    try { action(); }
    catch (InvalidDataException) { Check(name, true); return; }
    Check(name, false);
}
var store = new PersonalYouTubeLiveHistory(directory);
const string raw = "synthetic-private-provider-token-never-persist";
Check("Fresh history classifies unknown references without granting a lease", store.Count == 0 && !store.Contains(Kind.Open, raw));
store.Remember(Kind.Open, raw);
Check("Provider token is remembered before a consumer can be published", store.Count == 1 && store.Contains(Kind.Open, raw));
Check("Case variants cannot revive a remembered private native reference", store.Contains(Kind.Open, raw.ToUpperInvariant()));
Check("Token history does not classify an unrelated native stream ID", !store.Contains(Kind.Live, raw));
store.Remember(Kind.Open, raw);
Check("Repeated classification is idempotent", store.Count == 1);
store.Remember(Kind.Live, raw);
Check("Open and Live references have independent history", store.Count == 2 && store.Contains(Kind.Live, raw));
store = new(directory);
Check("History survives a new store instance", store.Count == 2 && store.Contains(Kind.Open, raw) && store.Contains(Kind.Live, raw));
var path = Path.Combine(directory, "live-reference-history.json"); var marker = path + ".required";
var original = File.ReadAllBytes(path); var originalMarker = File.ReadAllBytes(marker);
Check("Persistent history contains hashes and no raw provider or stream token", !File.ReadAllText(path).Contains(raw));
var document = JsonDocument.Parse(original);
Check("Reference kinds use distinct hash domains", document.RootElement.GetProperty("Entries")[0].GetProperty("Digest").GetString()
    != document.RootElement.GetProperty("Entries")[1].GetProperty("Digest").GetString());
File.Delete(marker);
Denies("A missing obligation marker cannot make private IDs public", () => store.Contains(Kind.Open, raw));
Denies("A missing marker cannot be repaired by silently replacing history", () => store.Remember(Kind.Live, "new-synthetic-reference"));
File.WriteAllBytes(marker, originalMarker);
File.Delete(path);
Denies("A required missing history denies reads", () => store.Contains(Kind.Open, raw));
Denies("A required missing history denies replacement writes", () => store.Remember(Kind.Open, "new-synthetic-reference"));
File.WriteAllBytes(path, original);
File.AppendAllText(path, " ");
Denies("Changed history fails its persisted integrity check", () => store.Contains(Kind.Open, raw));
File.WriteAllBytes(path, original);
void ReplaceDocument(object value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
    File.WriteAllBytes(path, bytes);
    File.WriteAllText(marker, Convert.ToHexString(SHA256.HashData(bytes)));
}
ReplaceDocument(new { Version = 2, Entries = Array.Empty<object>() });
Denies("Unsupported history versions fail closed", () => store.Contains(Kind.Open, raw));
var entry = document.RootElement.GetProperty("Entries")[0].Clone();
ReplaceDocument(new { Version = 1, Entries = new[] { entry, entry } });
Denies("Duplicate history identities fail closed even with a matching checksum", () => store.Contains(Kind.Open, raw));
ReplaceDocument(new { Version = 1, Entries = new[] { new { Kind = 99, Digest = new string('A', 64) } } });
Denies("Unknown history reference kinds fail closed", () => store.Contains(Kind.Open, raw));
File.WriteAllBytes(path, original); File.WriteAllBytes(marker, originalMarker);
Parallel.For(0, 20, number => new PersonalYouTubeLiveHistory(directory).Remember(Kind.Open, "synthetic-concurrent-" + number));
Check("Concurrent store instances preserve all durable classifications", store.Count == 22
    && Enumerable.Range(0, 20).All(number => store.Contains(Kind.Open, "synthetic-concurrent-" + number)));
Denies("Unbounded provider tokens are rejected", () => store.Remember(Kind.Open, new string('x', 16385)));
Check("Rejected token does not change durable history", new PersonalYouTubeLiveHistory(directory).Count == 22);
File.WriteAllText(args[1], JsonSerializer.Serialize(new { Scope = "Hash-only live history component; no native live transport or access-grant claim", BClosed = false,
    Passed = rows.Count, Rows = rows }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Live history component controls: {rows.Count}");
