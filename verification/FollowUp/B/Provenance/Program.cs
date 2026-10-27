using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Emby.YouTubePlugin;

var workspace = Path.Combine(Path.GetTempPath(), "emby-b-provenance-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);
var observations = new List<object>();
void Check(string name, bool pass)
{
    observations.Add(new { Name = name, Pass = pass });
    if (!pass) throw new InvalidOperationException(name);
}
void Denies(string name, Action action)
{
    try { action(); Check(name, false); }
    catch (Exception error) when (error is InvalidDataException or UnauthorizedAccessException or InvalidOperationException
        && error.Message != name) { Check(name, true); }
}
string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
void DirectoryLink(string path, string target)
{
    if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(path, target); return; }
    var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true };
    start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-Command");
    start.ArgumentList.Add("New-Item -ItemType Junction -Path '" + path.Replace("'", "''")
        + "' -Target '" + target.Replace("'", "''") + "' | Out-Null");
    using var process = System.Diagnostics.Process.Start(start)!;
    if (!process.WaitForExit(10000) || process.ExitCode != 0) throw new InvalidOperationException("Cannot create test junction.");
}
var ownerA = Guid.NewGuid(); var ownerB = Guid.NewGuid();
var personal = Path.Combine(workspace, "personal"); var sync = Path.Combine(workspace, "sync");
var source = Path.Combine(workspace, "original.mp4"); File.WriteAllText(source, "owner A source");
var ledger = new PersonalYouTubeSyncLedger(personal, sync);
PersonalYouTubeSyncLedger.Identity Identity(long job, long item, Guid owner) => new(owner, Guid.NewGuid(), Guid.NewGuid(),
    item + 1000, Guid.NewGuid(), job, item, "device-" + owner.ToString("N"), "original-or-profile",
    source, new FileInfo(source).Length, Hash(File.ReadAllText(source)));
string Produce(PersonalYouTubeSyncLedger.Entry entry, string text)
{
    Directory.CreateDirectory(entry.Directory); var output = Path.Combine(entry.Directory, "output.mp4");
    File.WriteAllText(output, text); return output;
}
bool completed = false; string? errorType = null;
try
{
    var a = Identity(101, 201, ownerA); var aEntry = ledger.Begin(a);
    Check("Intent survives restart before output or native job lookup", new PersonalYouTubeSyncLedger(personal, sync).Find(201) is { State: "Preparing" });
    var aOutput = Produce(aEntry, "converted A bytes"); ledger.Attest(201, new[] { (aOutput, false) });
    Check("Attested output survives native job removal without lookup", new PersonalYouTubeSyncLedger(personal, sync).Find(201) is { State: "Ready" });
    if (OperatingSystem.IsWindows())
    {
        var path = Path.Combine(personal, "sync-provenance.json");
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var replacing = Task.Run(() => ledger.Revoke(_ => false));
        try
        {
            await Task.Delay(100);
            if (replacing.Exception?.GetBaseException() is Exception failure)
                Console.WriteLine(JsonSerializer.Serialize(new { Type = failure.GetType().Name, SharingError = failure.HResult & 0xffff }));
            Check("A short-lived external read lock does not abort provenance replacement", !replacing.IsCompleted);
        }
        finally { held.Dispose(); }
        await replacing.WaitAsync(TimeSpan.FromSeconds(3));
        Check("Provenance remains readable and Ready after read lock release", ledger.Find(201) is { State: "Ready" });
        Check("Windows replacement retried the observed read conflict", PersonalYouTubeSyncLedger.WindowsReplaceRetries > 0);
        using (var persistent = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            try { await Task.Run(() => ledger.Revoke(_ => false)).WaitAsync(TimeSpan.FromSeconds(3)); Check("Persistent read conflict must fail", false); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            { Check("Persistent read conflict stops at the one-second retry bound", elapsed.Elapsed >= TimeSpan.FromMilliseconds(900) && elapsed.Elapsed < TimeSpan.FromSeconds(2)); }
        }
        Check("A timed-out replacement leaves the prior provenance consistent", ledger.Find(201) is { State: "Ready" }
            && PersonalYouTubeSyncLedger.WindowsReplaceTimeouts == 1);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        try
        {
            var retries = PersonalYouTubeSyncLedger.WindowsReplaceRetries;
            try { ledger.Revoke(_ => false); Check("Read-only provenance must fail", false); }
            catch (UnauthorizedAccessException)
            { Check("Read-only provenance is neither retried nor made writable", PersonalYouTubeSyncLedger.WindowsReplaceRetries == retries && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0); }
        }
        finally { File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly); }
    }
    Denies("Foreign owner cannot open private output", () => ledger.OpenVerified(201, aOutput, id => id.Owner == ownerB));
    using (var stream = ledger.OpenVerified(201, aOutput, id => id.Owner == ownerA && id.Generation == a.Generation))
        Check("Owner reads attested converted bytes", new StreamReader(stream).ReadToEnd() == "converted A bytes");
    Denies("Historical job-item cannot be rebound to another owner", () => ledger.Begin(a with { Owner = ownerB }));
    Denies("Historical job-item cannot be rebound to a new generation", () => ledger.Begin(a with { Generation = Guid.NewGuid() }));
    Denies("Ready file cannot be reattested after replacement", () => ledger.Attest(201, new[] { (aOutput, false) }));
    using (var frozen = ledger.OpenVerified(201, aOutput, _ => true))
    {
        if (!OperatingSystem.IsWindows()) Check("Private reader spool has no filesystem name while open",
            !Directory.EnumerateFiles(Path.Combine(personal, "sync-readers")).Any());
        File.WriteAllText(aOutput, "foreign B content");
        Check("File replacement after verification cannot change delivered bytes", new StreamReader(frozen).ReadToEnd() == "converted A bytes");
    }
    Denies("New reader rejects replaced output content", () => ledger.OpenVerified(201, aOutput, _ => true));
    ledger.Revoke(id => id.Owner == ownerA);
    Check("Replaced attested output is preserved for investigation", !ledger.Purge(201)
        && File.ReadAllText(Path.Combine(ledger.Find(201)!.CleanupPath!, "output.mp4")) == "foreign B content");
    Check("Quarantine path survives a restart", new PersonalYouTubeSyncLedger(personal, sync).Find(201) is { State: "Purging", CleanupPath: not null });
    File.WriteAllText(Path.Combine(ledger.Find(201)!.CleanupPath!, "output.mp4"), "converted A bytes");
    var b = Identity(102, 202, ownerB); var bEntry = ledger.Begin(b); var bOutput = Produce(bEntry, "converted B bytes");
    ledger.Attest(202, new[] { (bOutput, false) });
    Check("Revoked owner is purged without native job records", ledger.Purge(201) && !Directory.Exists(aEntry.Directory));
    Check("Other owner's output is retained", File.ReadAllText(bOutput) == "converted B bytes" && ledger.Find(202) is { State: "Ready" });
    Denies("Purged historical identity cannot be reused", () => ledger.Begin(a));
    Denies("Old output cannot be reopened after purge", () => ledger.OpenVerified(201, aOutput, _ => true));
    var original = Identity(103, 203, ownerA); var originalEntry = ledger.Begin(original);
    ledger.Attest(203, new[] { (source, true) }); ledger.Revoke(id => id.JobItemId == 203);
    Check("Cleanup never removes the original source", ledger.Purge(203) && File.ReadAllText(source) == "owner A source");
    var partial = ledger.Begin(Identity(104, 204, ownerA)); Produce(partial, "interrupted partial conversion");
    ledger.Revoke(id => id.JobItemId == 204);
    Check("Preparing intent enables cleanup after interrupted conversion", new PersonalYouTubeSyncLedger(personal, sync).Purge(204)
        && !Directory.Exists(partial.Directory));
    using (var stream = ledger.OpenVerified(202, bOutput, _ => true))
    {
        ledger.Revoke(id => id.Owner == ownerB);
        Denies("Revocation stops an already opened byte stream", () => stream.ReadByte());
    }
    var sessionLive = true; var c = Identity(105, 205, ownerB); var cEntry = ledger.Begin(c); var cOutput = Produce(cEntry, new string('B', 131072));
    ledger.Attest(205, new[] { (cOutput, false) });
    using (var stream = ledger.OpenVerified(205, cOutput, _ => sessionLive))
    {
        Check("Valid session receives first bounded chunk", stream.Read(new byte[131072]) == 65536);
        sessionLive = false;
        Denies("Session callback is rechecked at the next read", () => stream.ReadByte());
    }
    var outside = Path.Combine(workspace, "outside.mp4"); File.WriteAllText(outside, "public sentinel");
    var d = Identity(106, 206, ownerA); ledger.Begin(d);
    Denies("An arbitrary external file cannot be registered as Sync output", () => ledger.Attest(206, new[] { (outside, false) }));
    Denies("Another source cannot be registered as Original", () => ledger.Attest(206, new[] { (outside, true) }));
    Check("External control file remains intact", File.ReadAllText(outside) == "public sentinel");
    var unknown = Identity(107, 207, ownerA); var existing = Path.Combine(sync, "107", "207");
    Directory.CreateDirectory(existing); File.WriteAllText(Path.Combine(existing, "unknown"), "keep");
    Denies("Unknown pre-existing output is never claimed", () => ledger.Begin(unknown));
    var ledgerPath = Path.Combine(personal, "sync-provenance.json"); var bytes = File.ReadAllBytes(ledgerPath);
    File.Delete(ledgerPath);
    Denies("Missing required ledger fails closed after restart", () => new PersonalYouTubeSyncLedger(personal, sync).Read());
    File.WriteAllBytes(ledgerPath, bytes);
    File.AppendAllText(ledgerPath, " ");
    Denies("Changed ledger bytes fail integrity validation", () => ledger.Read());
    File.WriteAllBytes(ledgerPath, bytes);
    Check("Exact ledger restore retains all historical entries", ledger.Read().Length == 6);
    var originals = new PersonalYouTubeSourceAttestations(personal);
    var originalPath = Path.Combine(personal, "media", a.Owner.ToString("N"), a.Collection.ToString("N"), a.Generation.ToString("N"), "published.mp4");
    Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!); File.WriteAllText(originalPath, "verified publication");
    var originalProof = new PersonalYouTubeSourceAttestations.Entry(a.Owner, a.Collection, a.Generation, a.SourceId, a.SourceGuid,
        originalPath, new FileInfo(originalPath).Length, Hash("verified publication"));
    Denies("Publisher cannot attest copied bytes with the wrong buffered digest", () => originals.Register(new[] { originalProof with { Sha256 = Hash("foreign content") } }));
    originals.Register(new[] { originalProof });
    Check("Original-content proof persists with native identity and generation", new PersonalYouTubeSourceAttestations(personal).Find(a.SourceId) == originalProof);
    Denies("Original-content identity cannot be reassigned to another generation", () => originals.Register(new[] { originalProof with { Generation = Guid.NewGuid() } }));
    File.WriteAllText(originalPath, "foreign replacement");
    var replacedProof = originalProof with { Length = new FileInfo(originalPath).Length, Sha256 = Hash("foreign replacement") };
    Denies("Hashing a replaced original cannot establish new trust", () => originals.Register(new[] { replacedProof }));
    Check("Failed reattestation preserves original buffered content proof", originals.Find(a.SourceId) == originalProof);
    string converterPath; PersonalYouTubeSyncInput? closedConverter = null;
    using (var converter = PersonalYouTubeSyncInput.Create(source, new FileInfo(source).Length, Hash("owner A source"),
        Path.Combine(personal, "sync-inputs"), () => true))
    {
        closedConverter = converter;
        converterPath = converter.NativePath;
        using (var first = converter.OpenRead())
        using (var second = converter.OpenRead())
        {
            Check("Frozen readers start at independent offsets", first.ReadByte() == (byte)'o' && second.Position == 0);
            Check("Identity-bound reader returns the exact attested input", new StreamReader(second).ReadToEnd() == "owner A source");
        }
        if (OperatingSystem.IsWindows())
        {
            var rejected = false;
            try { Directory.Move(personal, personal + "-moved"); Directory.Move(personal + "-moved", personal); }
            catch (IOException) { rejected = true; }
            Check("A frozen native input prevents substituting an ancestor directory", rejected);
        }
        File.WriteAllText(source, "foreign source replacement");
        using (var input = new FileStream(converter.NativePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            Check("Native converter reads the frozen original after source replacement", new StreamReader(input).ReadToEnd() == "owner A source");
        var writeRejected = false;
        try
        {
            using var writer = new FileStream(converter.NativePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            writer.WriteByte(42); writer.Flush(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { writeRejected = true; }
        Check("Native input rejects another writer at the OS boundary", writeRejected);
    }
    Check("Converter input disappears when its owner handle closes", !File.Exists(converterPath));
    Denies("A closed frozen input cannot reopen a reused descriptor or pathname", () => closedConverter!.OpenRead());
    Denies("Replaced original cannot produce a new converter snapshot", () => PersonalYouTubeSyncInput.Create(source,
        new FileInfo(source).Length, Hash("owner A source"), Path.Combine(personal, "sync-inputs"), () => true));
    File.WriteAllText(source, "owner A source");
    {
        var swapped = ledger.Begin(Identity(110, 210, ownerA));
        var swappedOutput = Produce(swapped, "owned conversion");
        ledger.Attest(210, new[] { (swappedOutput, false) });
        var originalDirectory = swapped.Directory + "-original";
        Directory.Move(swapped.Directory, originalDirectory);
        Directory.CreateDirectory(swapped.Directory);
        var foreign = Path.Combine(swapped.Directory, "foreign.txt"); File.WriteAllText(foreign, "foreign owner B");
        ledger.Revoke(id => id.JobItemId == 210);
        Check("A replaced job directory is never moved or deleted", !ledger.Purge(210) && File.ReadAllText(foreign) == "foreign owner B");
        File.Delete(foreign); Directory.Delete(swapped.Directory); Directory.Move(originalDirectory, swapped.Directory);
        Check("Restored owned directory can be purged after replacement was rejected", ledger.Purge(210));
        var extra = ledger.Begin(Identity(111, 211, ownerA)); var extraOutput = Produce(extra, "owned A output");
        ledger.Attest(211, new[] { (extraOutput, false) });
        var extraForeign = Path.Combine(extra.Directory, "foreign.txt"); File.WriteAllText(extraForeign, "unrelated file");
        ledger.Revoke(id => id.JobItemId == 211);
        Check("Unexpected files added to an attested job are retained in quarantine", !ledger.Purge(211)
            && File.ReadAllText(Path.Combine(ledger.Find(211)!.CleanupPath!, "foreign.txt")) == "unrelated file");
        File.Delete(Path.Combine(ledger.Find(211)!.CleanupPath!, "foreign.txt"));
        Check("Exact attested output set can finish cleanup after unrelated file removal", ledger.Purge(211));
        var partialSwap = ledger.Begin(Identity(112, 212, ownerA));
        var partialSaved = partialSwap.Directory + "-original";
        Directory.Move(partialSwap.Directory, partialSaved); Directory.CreateDirectory(partialSwap.Directory);
        var partialForeign = Path.Combine(partialSwap.Directory, "foreign.mp4"); File.WriteAllText(partialForeign, "other generation");
        ledger.Revoke(id => id.JobItemId == 212);
        Check("An interrupted intent cannot claim a replacement directory", !ledger.Purge(212) && File.ReadAllText(partialForeign) == "other generation");
        File.Delete(partialForeign); Directory.Delete(partialSwap.Directory); Directory.Move(partialSaved, partialSwap.Directory);
        Check("An owned interrupted intent remains recoverable after restart", new PersonalYouTubeSyncLedger(personal,sync).Purge(212));
        var copiedMarker = ledger.Begin(Identity(113, 213, ownerA));
        var copiedSaved = copiedMarker.Directory + "-original";
        Directory.Move(copiedMarker.Directory, copiedSaved); Directory.CreateDirectory(copiedMarker.Directory);
        File.Copy(Path.Combine(copiedSaved,".private-youtube-sync-owner"),Path.Combine(copiedMarker.Directory,".private-youtube-sync-owner"));
        var copiedForeign = Path.Combine(copiedMarker.Directory,"foreign.mp4"); File.WriteAllText(copiedForeign,"foreign content with copied marker");
        ledger.Revoke(id=>id.JobItemId==213);
        Check("A copied marker cannot transfer ownership of an interrupted job directory", !ledger.Purge(213)
            && File.Exists(copiedForeign) && File.ReadAllText(copiedForeign)=="foreign content with copied marker");
        File.Delete(copiedForeign);File.Delete(Path.Combine(copiedMarker.Directory,".private-youtube-sync-owner"));
        Directory.Delete(copiedMarker.Directory);Directory.Move(copiedSaved,copiedMarker.Directory);
        Check("The original directory retains its durable identity after a copied-marker attack",new PersonalYouTubeSyncLedger(personal,sync).Purge(213));
    }
    {
        var linkedIdentity = Identity(108, 208, ownerA); var linked = ledger.Begin(linkedIdentity);
        Directory.CreateDirectory(linked.Directory);
        DirectoryLink(Path.Combine(linked.Directory, "nested"), workspace);
        ledger.Revoke(id => id.JobItemId == 208);
        Denies("Nested symlink or junction prevents cleanup", () => ledger.Purge(208));
        Check("Linked cleanup leaves external sentinel intact", File.ReadAllText(outside) == "public sentinel");
        Directory.Delete(Path.Combine(ledger.Find(208)!.CleanupPath!, "nested"));
        var aliasRoot = Path.Combine(workspace, "linked-sync"); DirectoryLink(aliasRoot, sync);
        var aliasLedger = new PersonalYouTubeSyncLedger(Path.Combine(workspace, "alias-personal"), aliasRoot);
        Denies("Configured Sync root symlink or junction is rejected", () => aliasLedger.Begin(Identity(109, 209, ownerA)));
        Directory.Delete(aliasRoot);
    }
    completed = true;
}
catch (Exception error) { errorType = error.GetType().Name; Console.Error.WriteLine(error.Message); }
finally
{
    // This UUID directory was created by this process solely for the test.
    if (!Path.GetFullPath(workspace).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.Ordinal)) throw new InvalidOperationException();
    Directory.Delete(workspace, true);
}
var result = new { Completed = completed, Platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
    Scope = "Production Sync provenance component; no Emby/HTTP/provider integration claim", ErrorType = errorType,
    Observations = observations, WorkspaceGone = !Directory.Exists(workspace) };
if (args.Length > 0) File.WriteAllText(args[0], JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(new { result.Completed, Checks = observations.Count, result.ErrorType, result.WorkspaceGone }));
return completed ? 0 : 1;
