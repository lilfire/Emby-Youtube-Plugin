using Emby.YouTubePlugin;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

if(args.Length > 0 && args[0] == "child")
{
    var childStore = new PersonalYouTubeStore(args[1]);
    var owner = Guid.Parse(args[2]);
    try
    {
        var view = childStore.Read(owner);
        childStore.Save(owner, view.Revision, view.Channels, "synthetic-rotated-child", false);
    }
    catch (IOException) { Environment.ExitCode = 3; }
    return;
}
var artifact = Path.GetFullPath("verification/Suites/StoreChecks/bin");
Directory.CreateDirectory(artifact);
var server = Path.Combine(artifact, "store-" + Guid.NewGuid().ToString("N"));
var root = Path.Combine(server, "data", "youtube-personal");
var rows = new List<object>();
bool complete = false;
void Check(string name, bool pass) { rows.Add(new { Label = name, Passed = pass }); if(!pass) throw new Exception(name); }
void Reject(string name, Action action)
{
    try { action(); } catch(Exception ex) when(ex is InvalidDataException or CryptographicException or InvalidOperationException)
    { Check(name, true); return; }
    Check(name, false);
}
try
{
    var store = new PersonalYouTubeStore(root);
    var a = Guid.NewGuid(); var b = Guid.NewGuid();
    var channel = "UC" + new string('a', 22);
    store.Save(a, 0, new[] { channel }, "synthetic-shared", false);
    store.Save(b, 0, new[] { channel }, "synthetic-shared", false);
    var aPath = Path.Combine(root, a.ToString("N") + ".json");
    var bPath = Path.Combine(root, b.ToString("N") + ".json");
    var keyPath = Path.Combine(root, "encryption.key");
    var aOriginal = File.ReadAllText(aPath); var bOriginal = File.ReadAllText(bPath); var key = File.ReadAllBytes(keyPath);
    if(!OperatingSystem.IsWindows())
    {
        Check("Private Unix directory and files", (int)File.GetUnixFileMode(root) == 448 &&
            (int)File.GetUnixFileMode(keyPath) == 384 && (int)File.GetUnixFileMode(aPath) == 384);
    }
    else
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        foreach (var path in new[] { root, keyPath, aPath })
        {
            System.Security.AccessControl.FileSystemSecurity acl = path == root
                ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            var rules = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
            Check("Windows ACL restricted to server identity", acl.AreAccessRulesProtected &&
                rules.Count == 1 && rules[0]!.IdentityReference.Equals(sid));
        }
        Check("Windows restricted token receives access denied on key and profile",
            WindowsReadProbe.Denied(keyPath) && WindowsReadProbe.Denied(aPath));
    }
    Check("Identical secret has randomized ciphertext and distinct collection", JsonNode.Parse(aOriginal)!["Current"]!["EncryptedApiKey"]!.ToString() != JsonNode.Parse(bOriginal)!["Current"]!["EncryptedApiKey"]!.ToString() && store.Read(a).CollectionId != store.Read(b).CollectionId);
    var corrupt = JsonNode.Parse(aOriginal)!;
    var encrypted = Convert.FromBase64String(corrupt["Current"]!["EncryptedApiKey"]!.GetValue<string>());
    encrypted[^1] ^= 1; corrupt["Current"]!["EncryptedApiKey"] = Convert.ToBase64String(encrypted);
    File.WriteAllText(aPath, corrupt.ToJsonString());
    Reject("Corrupt ciphertext fails authenticated decryption", () => store.Prepare(a));
    Check("Corrupt A does not affect B", store.Prepare(b).ApiKey == "synthetic-shared" && File.ReadAllText(bPath) == bOriginal);
    File.WriteAllText(aPath, aOriginal);
    foreach(var replacement in new[] { Array.Empty<byte>(), RandomNumberGenerator.GetBytes(32) })
    {
        File.WriteAllBytes(keyPath, replacement);
        Reject("Invalid or replaced server key denies prepared secret", () => store.Prepare(a));
        Check("Key failure preserves both profile files", File.ReadAllText(aPath) == aOriginal && File.ReadAllText(bPath) == bOriginal);
    }
    File.Delete(keyPath);
    Reject("Missing server key denies secret retrieval", () => store.Prepare(a));
    Reject("Missing key cannot silently regenerate for existing profiles", () => store.Save(a, store.Read(a).Revision, new[] { channel }, "synthetic-new", false));
    Check("Missing key leaves files unchanged and remains missing", !File.Exists(keyPath) && File.ReadAllText(aPath) == aOriginal && File.ReadAllText(bPath) == bOriginal);
    File.WriteAllBytes(keyPath, key);
    Check("Matching backup key recovers both secrets", store.Prepare(a).ApiKey == "synthetic-shared" && store.Prepare(b).ApiKey == "synthetic-shared");
    var old = store.Prepare(a);
    var rotated = store.Save(a, old.Revision, old.Channels, "synthetic-rotated", false);
    Check("Owner key rotation invalidates old snapshot and preserves B", !store.IsCurrent(old) && rotated.KeyRevision == old.KeyRevision + 1 && store.Prepare(a).ApiKey == "synthetic-rotated" && File.ReadAllText(bPath) == bOriginal);
    File.WriteAllText(aPath, aOriginal);
    Check("Restoring old matching profile and key revives old snapshot at store layer", store.IsCurrent(old) && store.Prepare(a).ApiKey == "synthetic-shared");

    foreach(var mutation in new[] { "key", "channels", "delete" })
    {
        store.Save(a, store.Read(a).Revision, new[] { channel }, "synthetic-shared", false);
        var before = store.Prepare(a);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async request => {
            if(request.RequestUri!.AbsolutePath.EndsWith("playlistItems"))
            { entered.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            object payload = request.RequestUri!.AbsolutePath.EndsWith("channels")
                ? new { items = new[] { new { id = channel, contentDetails = new { relatedPlaylists = new { uploads = "UU" + channel[2..] } } } } }
                : (object)new { items = new[] { new { contentDetails = new { videoId = "abcdefghijk" }, snippet = new { channelId = channel, title = "fixture", description = "fixture" } } } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(payload)) };
        }));
        var request = new PersonalYouTubeCatalog(store, http).ReadPageAsync(before, channel, null, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = new PersonalYouTubeStore(root);
        if(mutation == "delete") second.Delete(a, before.Revision);
        else second.Save(a, before.Revision, mutation == "channels" ? new[] { "UC" + new string('b', 22) } : before.Channels, mutation == "key" ? "synthetic-replacement" : null, false);
        release.TrySetResult();
        bool denied = false;
        try { await request; } catch(InvalidOperationException) { denied = true; }
        bool published = false;
        Check("Delayed real catalog response rejected after " + mutation, denied && !store.PublishIfCurrent(before, () => published = true) && !published);
        Check("Delayed A response mutation leaves B key and file unchanged", store.Prepare(b).ApiKey == "synthetic-shared" && File.ReadAllText(bPath) == bOriginal);
    }
    store.Save(a, store.Read(a).Revision, new[] { channel }, "synthetic-shared", false);
    var prepared = store.Prepare(a);
    int Child()
    {
        var executable = Environment.ProcessPath!;
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if(Path.GetFileNameWithoutExtension(executable) == "dotnet") info.ArgumentList.Add(typeof(Handler).Assembly.Location);
        info.ArgumentList.Add("child"); info.ArgumentList.Add(root); info.ArgumentList.Add(a.ToString());
        using var process = Process.Start(info)!;
        if(!process.WaitForExit(10000)) { process.Kill(true); throw new Exception("Child timeout"); }
        return process.ExitCode;
    }
    var publication = store.PublishIfCurrent(prepared, () => Check("Second writer excluded during publication", Child() == 3));
    Check("Publication retains current snapshot", publication && store.IsCurrent(prepared));
    Check("Next process can write after release", Child() == 0 && !store.IsCurrent(prepared));
    Check("Separate process A write preserves B", File.ReadAllText(bPath) == bOriginal);
    var history = Path.Combine(artifact, "history-" + Guid.NewGuid().ToString("N"));
    try
    {
        root = Path.Combine(server, "fresh", "youtube-personal");
        PersonalYouTubeRecoveryHistory.Attach(root, history);
        store = new PersonalYouTubeStore(root);
        store.Save(a, 0, new[] { channel }, "synthetic-shared", false);
        store.Save(b, 0, new[] { channel }, "synthetic-shared", false);
        aPath = Path.Combine(root, a.ToString("N") + ".json");
        bPath = Path.Combine(root, b.ToString("N") + ".json");
        keyPath = Path.Combine(root, "encryption.key");
        aOriginal = File.ReadAllText(aPath);
        bOriginal = File.ReadAllText(bPath);
        CryptographicOperations.ZeroMemory(key);
        key = File.ReadAllBytes(keyPath);
        old = store.Prepare(a);
        store.Save(a, old.Revision, old.Channels, "synthetic-updated", false);
        Check("Server excludes another process even between jobs", Child() == 3);
        var snapshot = store.Prepare(a);
        var request = Path.Combine(root, "rotate-encryption-key.request");
        var keyMarker = keyPath + ".id";
        File.Delete(keyMarker);
        File.WriteAllBytes(keyPath, RandomNumberGenerator.GetBytes(32));
        Reject("Missing key marker rejects an unrelated server key", () => store.Save(Guid.NewGuid(), 0, snapshot.Channels, "wrong", false));
        Check("Missing key marker is never silently recreated", !File.Exists(keyMarker));
        File.WriteAllBytes(keyPath, key);
        Reject("Missing marker blocks even a matching key", () => store.Prepare(a));
        File.WriteAllBytes(keyMarker, SHA256.HashData(key));
        Check("Restoring the marker authenticates both owners", store.Prepare(a).ApiKey == "synthetic-updated"
            && store.Prepare(b).ApiKey == "synthetic-shared");
        snapshot = store.Prepare(a);
        File.WriteAllBytes(request, Array.Empty<byte>());
        File.WriteAllText(aPath, "{");
        Reject("Damaged profile prevents rotation", store.RotateIfRequested);
        Check("Failed rotation preserves old key and B", File.ReadAllBytes(keyPath).SequenceEqual(key) && store.Prepare(b).ApiKey == "synthetic-shared");
        File.WriteAllText(aPath, aOriginal);
        Check("Stale profile cannot be reactivated", store.Read(a).State == "Deleted" && !store.IsCurrent(old));
        store.Save(a, store.Read(a).Revision, snapshot.Channels, "synthetic-again", false);
        snapshot = store.Prepare(a);
        var before = File.ReadAllText(aPath);
        store.RotateIfRequested();
        var next = File.ReadAllBytes(keyPath);
        var rotatedA = File.ReadAllText(aPath);
        var rotatedB = File.ReadAllText(bPath);
        Check("Rotation commits new key and both ciphertexts", !next.SequenceEqual(key) && !File.Exists(request)
            && File.ReadAllText(aPath) != before && File.ReadAllText(bPath) != bOriginal);
        Check("Rotation preserves identities and both secrets", store.IsCurrent(snapshot) && store.Prepare(a).ApiKey == "synthetic-again"
            && store.Prepare(b).ApiKey == "synthetic-shared");
        var staged = JsonNode.Parse(before)!;
        staged["Current"]!["PendingApiKey"] = JsonNode.Parse(rotatedA)!["Current"]!["EncryptedApiKey"]!.DeepClone();
        File.WriteAllText(aPath, staged.ToJsonString());
        File.WriteAllBytes(request, SHA256.HashData(next));
        store.RotateIfRequested();
        Check("Interrupted promotion resumes without rotating again", File.ReadAllBytes(keyPath).SequenceEqual(next) &&
            File.ReadAllText(aPath) == rotatedA && File.ReadAllText(bPath) == rotatedB && !File.Exists(request));
        File.WriteAllBytes(keyPath, key);
        Reject("Old server key rejects new ciphertext", () => store.Prepare(a));
        Reject("Wrong key cannot overwrite existing credentials", () => store.Save(a, snapshot.Revision, snapshot.Channels, "replacement", false));
        Reject("Wrong server key cannot enroll a new owner", () => store.Save(Guid.NewGuid(), 0, snapshot.Channels, "replacement", false));
        File.WriteAllBytes(keyPath, next);
        File.WriteAllText(aPath, before);
        Reject("Old ciphertext rejects new server key", () => store.Prepare(a));
        File.WriteAllBytes(keyPath, key);
        File.WriteAllBytes(keyMarker, SHA256.HashData(key));
        Check("Matching profile and key recover after rotation", store.Prepare(a).ApiKey == "synthetic-again");
        File.WriteAllText(aPath, staged.ToJsonString());
        File.WriteAllText(bPath, bOriginal);
        File.WriteAllBytes(request, SHA256.HashData(next));
        store.RotateIfRequested();
        Check("Interrupted staging restarts with the authoritative original key", !File.Exists(request) &&
            store.Prepare(a).ApiKey == "synthetic-again" && store.Prepare(b).ApiKey == "synthetic-shared");
        File.Delete(keyPath);
        Check("Account revocation works with missing key", store.RevokeAccount(a) && store.Read(a).State == "Deleted"
            && !store.Read(a).HasApiKey && !store.IsCurrent(snapshot) && !File.Exists(keyPath));
        CryptographicOperations.ZeroMemory(next);
    }
    finally
    {
        PersonalYouTubeStorage.For(root).Detach();
        if (Directory.Exists(history)) Directory.Delete(history, true);
    }
    CryptographicOperations.ZeroMemory(key);
    complete = true;
}
finally
{
    if(Directory.Exists(server)) Directory.Delete(server, true);
    File.WriteAllText(Path.Combine(artifact, "store-results.json"), JsonSerializer.Serialize(new { Completed = complete, TestDataGone = !Directory.Exists(root), Observations = rows }, new JsonSerializerOptions { WriteIndented = true }));
}
Console.WriteLine("F store/catalog checks: " + rows.Count);
sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => response(request);
}
