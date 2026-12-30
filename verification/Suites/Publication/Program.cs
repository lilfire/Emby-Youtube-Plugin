using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Emby.YouTubePlugin;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;
using Item = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;

// Calls production storage/creation/lifecycle code. LibraryProxy is deliberately
// an adapter: it does not prove native Emby events, HTTP, indexing or patch loss.
internal static class Program
{
    private static readonly List<object> Rows = new();
    private static readonly List<string> Skips = new();
    private static string Base = "";
    private static void Check(string id, bool condition, string observation, bool? requirementMet = null)
    {
        Rows.Add(new { Id = id, Reproduced = condition, RequirementMet = requirementMet, Observation = observation });
        if (!condition) throw new InvalidOperationException("Unexpected result: " + id);
    }
    private static bool Throws<T>(Action action) where T : Exception
    { try { action(); return false; } catch (T) { return true; } }
    private static bool DiskFailure(Action action)
    { try { action(); return false; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } }
    private static Case New(string name) => new(Path.Combine(Base, name));
    internal static async Task Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--child") { Child(args[1], args[2]); return; }
        var output = Path.GetFullPath(args.Length > 0 ? args[0] : "verification/Suites/Publication/bin/windows");
        Directory.CreateDirectory(output);
        Base = Path.Combine(output, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Base);
        var completed = false;
        try
        {
            Identity(); Mismatches(); OwnerRecovery(); Recovery(); Cleanup(); Restore(); VerifyRestoredMedia(); HookAvailability();
            if (args.Contains("--bounded-volume")) BoundedVolume();
            foreach (var phase in new[] { "Waiting", "Buffering", "Preparing", "Reserved", "Publishing", "Active", "Cleaning" })
                await Crash(phase);
            completed = true;
        }
        finally
        {
            // All links created by tests are removed at their creation site.
            // Refuse recursive cleanup if a link was unexpectedly left behind.
            if (!Path.GetFullPath(Base).StartsWith(output + Path.DirectorySeparatorChar)) throw new Exception("Unsafe test root");
            if (Directory.EnumerateFileSystemEntries(Base, "*", SearchOption.AllDirectories)
                .Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)) throw new Exception("Link left in test root");
            PersonalYouTubeStorage.For(Path.Combine(Base, "restore/data/youtube-personal")).Detach();
            Directory.Delete(Base, true);
            var dll = typeof(PersonalYouTubeService).Assembly.Location;
            File.WriteAllText(Path.Combine(output, "EVIDENCE.json"), JsonSerializer.Serialize(new {
                Completed = completed, Platform = OperatingSystem.IsWindows() ? "Windows" : "Linux",
                Runtime = Environment.Version.ToString(), PluginVersion = typeof(PersonalYouTubeService).Assembly.GetName().Version!.ToString(),
                PluginSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll))),
                TestSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))),
                Scope = "Production components; synthetic SDK library adapter; real child process kills; no Emby server, Google or downloader",
                Observations = Rows, Skipped = Skips, TestDataGone = !Directory.Exists(Base)
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"E completed: {Rows.Count} observations, {Skips.Count} skipped; test data removed.");
    }
    private static void BoundedVolume()
    {
        // Only the isolated, explicitly sized tmpfs supplied by the E runner.
        const string volume = "/e-bounded";
        if (!OperatingSystem.IsLinux() || !File.ReadLines("/proc/self/mountinfo").Any(line =>
            line.Contains(" /e-bounded ") && line.Contains(" - tmpfs ")))
            throw new InvalidOperationException("Expected a dedicated tmpfs.");
        var disk = new DriveInfo(volume);
        if (disk.TotalSize > 8 * 1024 * 1024 || Directory.EnumerateFileSystemEntries(volume).Any())
            throw new InvalidOperationException("Expected a fresh bounded volume.");
        var c = new Case(Path.Combine(volume, "fixture"));
        c.ActivateB();
        c.Journal.Begin(c.Sa);
        c.Journal.ReserveRootIdentity(c.Sa, c.Ra.ItemId);
        c.Bindings.Register(c.Sa, new[] { c.Ra, c.Va });
        c.FilesA();
        ControlsBeforeActivation(c);
        var journal = Path.Combine(c.Root, "publication-owners", c.A.ToString("N") + ".json");
        var initial = File.ReadAllBytes(journal);
        var filler = Path.Combine(volume, "fill");
        try
        {
            using (var file = File.Create(filler))
            {
                var block = new byte[4096];
                while (disk.AvailableFreeSpace >= block.Length) file.Write(block);
                file.Flush(true);
            }
            Check("disk.full", disk.AvailableFreeSpace == 0, "Dedicated tmpfs exhausted", true);
            Check("disk.activation", DiskFailure(() => c.Journal.Activate(c.Sa, c.Ra))
                && initial.SequenceEqual(File.ReadAllBytes(journal)) && !Directory.EnumerateFiles(c.Root, "*.tmp").Any(),
                "Failed journal write preserves the previous document and removes the temporary", true);
            ControlsBeforeActivation(c);
        }
        finally { File.Delete(filler); }
        Check("disk.retry", c.Journal.Activate(c.Sa, c.Ra), "Retry after freeing the volume completes activation", true);
        Controls(c, "disk.recovered");
    }
    private static void ControlsBeforeActivation(Case c)
    {
        Check("disk.preparing", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Decide(c.Va, c.Ra, c.B, c.MediaA) == Access.Denied
            && c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed,
            "A remains preparing and B retains access", true);
    }
    private static void Controls(Case c, string phase)
    {
        Check(phase + ".owner", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Allowed, "Owner A allowed", true);
        Check(phase + ".foreign", c.Decide(c.Va, c.Ra, c.B, c.MediaA) == Access.Denied, "Foreign B denied A", true);
        Check(phase + ".other-owner", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "Owner B still allowed", true);
    }
    private static void Identity()
    {
        var c = New("identity"); c.ActivateBoth(); Controls(c, "identity.baseline");
        var unknown = new Item(999, Guid.NewGuid());
        Check("identity.unregistered", c.Decide(unknown, c.Ra, c.A, c.MediaA) == Access.Denied && c.Decide(unknown, c.Ra, c.B, c.MediaA) == Access.Denied,
            "Unknown descendant denied even to owner before durable registration", true);
        c.Bindings.Register(c.Sa, new[] { unknown });
        Check("identity.registered", c.Decide(unknown, c.Ra, c.A, c.MediaA) == Access.Allowed && c.Decide(unknown, c.Ra, c.B, c.MediaA) == Access.Denied,
            "Registered descendant has paired owner/foreign decisions", true);
        Check("identity.reparent", c.Decide(c.Va, c.Rb, c.A, c.MediaB) == Access.Denied && c.Decide(c.Va, c.Rb, c.B, c.MediaB) == Access.Denied,
            "Reparenting across owners cannot transfer binding", true);
        Check("identity.detached", c.Journal.DecideSources(c.Va, Array.Empty<Item>(), c.A, Array.Empty<string>()) == Access.Denied,
            "Detached bound child denied without active root ancestry", true);
        Check("identity.same-name-new-account", c.Decide(c.Va, c.Ra, Guid.NewGuid(), c.MediaA) == Access.Denied,
            "New account GUID cannot inherit owner identity", true);
        var derived = new Item(1001, Guid.NewGuid());
        c.Bindings.RegisterDerived(c.Sa, new[] { derived });
        Check("identity.derived", c.Journal.DecideSources(derived, Array.Empty<Item>(), c.A, Array.Empty<string>()) == Access.Allowed
            && c.Journal.DecideSources(derived, Array.Empty<Item>(), c.B, Array.Empty<string>()) == Access.Denied,
            "Derived identity is bound to its owner's active generation", true);
        c.Profiles.Delete(c.A, c.Profiles.Read(c.A).Revision);
        var fresh = new PersonalYouTubePublicationJournal(c.Root);
        Check("identity.derived-revoked", fresh.DecideSources(derived, Array.Empty<Item>(), c.A, Array.Empty<string>()) == Access.Denied
            && fresh.DeniedRegisteredIds(c.A).Contains(derived.InternalId), "Revocation denies the old derived reference and query", true);
        Check("identity.reused-native-id", fresh.DecideSources(new Item(c.Va.InternalId, Guid.NewGuid()), Array.Empty<Item>(), c.B, Array.Empty<string>()) == Access.Denied
            && fresh.DecideSources(new Item(1002, c.Va.ItemId), Array.Empty<Item>(), c.B, Array.Empty<string>()) == Access.Denied,
            "A reused numeric ID or GUID cannot become public or transfer to B", true);
        Check("identity.retired", fresh.DecideAbsentReference(unknown.InternalId.ToString()) == Access.Denied
            && fresh.DecideAbsentReference(unknown.ItemId.ToString("D")) == Access.Denied,
            "Registered old aliases stay denied without new snapshot", true);
        var transient = new Video { InternalId = 1003, Id = Guid.NewGuid(), Path = Path.Combine(c.MediaA, "transient01.mp4") };
        var history = new PersonalYouTubeNativeMemberHistory(c.Root);
        history.Observe(c.Library, new ItemChangeEventArgs(c.Library) { Item = transient, Parent = c.Proxy.Items[c.Ra.InternalId] });
        Check("identity.unseen-removed", fresh.DecideAbsentReference(transient.Id.ToString("N")) == Access.Denied
            && fresh.DecideAbsentReference(transient.InternalId.ToString()) == Access.Denied,
            "A transient child observed by the event handler stays private without a new inventory", true);
        Check("identity.unknown-public", fresh.DecideAbsentReference(Guid.NewGuid().ToString("N")) == Access.Unknown,
            "An unrelated absent identifier has no private provenance", true);
        Check("identity.reuse", Throws<InvalidOperationException>(() => c.Bindings.Register(c.Sb, new[] { new Item(unknown.InternalId, Guid.NewGuid()) }))
            && Throws<InvalidOperationException>(() => c.Bindings.Register(c.Sb, new[] { new Item(998, unknown.ItemId) })),
            "Numeric ID and GUID reuse rejected independently", true);
        Check("identity.other-after-delete", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "B unaffected by A profile deletion", true);
    }
    private static void Mismatches()
    {
        var c = New("mismatch"); c.ActivateBoth(); Controls(c, "mismatch.baseline");
        var journalPath = Path.Combine(c.Root, "publication-owners", c.A.ToString("N") + ".json"); var saved = File.ReadAllText(journalPath);
        var doc = JsonNode.Parse(saved)!;
        void WriteJournal()
        {
            // Exercise validation of semantic mismatches even with an intact digest.
            doc["Digest"] = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(doc["Journal"])));
            File.WriteAllText(journalPath, doc.ToJsonString());
        }
        doc["Journal"]!["Entries"] = new JsonArray();
        WriteJournal();
        Check("mismatch.missing-entry-own", c.Journal.DecideSources(c.Va, new[] { c.Ra }, c.A, Array.Empty<string>()) == Access.Denied,
            "Missing A entry denies the bound child without a physical source", true);
        Check("mismatch.missing-entry-list", c.Journal.DeniedRegisteredIds(c.A).Contains(c.Va.InternalId),
            "Missing A entry excludes the child before query", true);
        ResolverControls(c, "missing-entry", Access.Denied);
        Check("mismatch.missing-entry-path", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied,
            "Private media source compensates for missing journal entry only when supplied", true);
        Check("mismatch.missing-entry-foreign", c.Journal.DecideSources(c.Va, new[] { c.Ra }, c.B, Array.Empty<string>()) == Access.Denied,
            "Foreign owner still denied by binding; missing entry is not demonstrated cross-owner byte leakage", true);
        Check("mismatch.missing-entry-B", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "B unaffected by omitted A entry", true);
        File.WriteAllText(journalPath, saved);
        doc = JsonNode.Parse(saved)!;
        var aEntry = doc["Journal"]!["Entries"]!.AsArray().Single(n => n!["OwnerUserId"]!.GetValue<Guid>() == c.A)!;
        aEntry["OwnerUserId"] = Guid.NewGuid(); WriteJournal();
        Check("mismatch.owner-entry", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed && Throws<InvalidDataException>(() => c.Journal.Entries(c.A)),
            "An inconsistent journal denies only the affected owner", true);
        File.WriteAllText(journalPath, saved);
        ResolverControls(c, "restored", Access.Allowed);
        doc = JsonNode.Parse(saved)!;
        aEntry = doc["Journal"]!["Entries"]!.AsArray().Single(n => n!["OwnerUserId"]!.GetValue<Guid>() == c.A)!;
        aEntry["CreationRevision"] = c.Sa.Revision + 10; WriteJournal();
        Check("mismatch.revision-resume", c.Lifecycle.ReadActive(c.Sa) == null, "Publication revision mismatch rejects resume", true);
        Check("mismatch.revision-access", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Decide(c.Va, c.Ra, c.B, c.MediaA) == Access.Denied, "Revision mismatch denies both owner and foreign access", true);
        ResolverControls(c, "revision", Access.Denied);
        Check("mismatch.revision-publication", Throws<InvalidOperationException>(() => c.Journal.Begin(c.Sa))
            && Throws<InvalidOperationException>(() => c.Journal.Activate(c.Sa, c.Ra)), "Stale active publication cannot be reused", true);
        File.WriteAllText(journalPath, "{");
        Check("mismatch.corrupt-owner", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed
            && Throws<InvalidDataException>(() => c.Journal.Entries(c.A)) && File.ReadAllText(journalPath) == "{",
            "Malformed owner journal cannot be silently rewritten, B remains available", true);
        File.WriteAllText(journalPath, saved);
        var profile = Path.Combine(c.Root, c.A.ToString("N") + ".json"); var profileSaved = File.ReadAllText(profile);
        File.WriteAllText(profile, "{");
        Check("mismatch.corrupt-profile-A", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied, "Corrupt A profile denies A", true);
        Check("mismatch.corrupt-profile-B", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "B access survives corrupt A profile", true);
        c.Proxy.Items.Remove(c.Rb.InternalId);
        c.Lifecycle.RepairInterrupted();
        Check("mismatch.corrupt-startup", File.ReadAllText(profile) == "{" && !c.Profiles.IsCurrent(c.Sb),
            "Repair preserves corrupt A and still rotates B after native root loss", true);
        c.Proxy.Add(c.Rb, c.Vb, c.MediaB, "bbbbbbbbbbb.mp4");
        File.WriteAllText(profile, profileSaved);
        var marker = Path.Combine(c.Root, "publication-journal.required"); File.Delete(marker);
        Check("mismatch.marker", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied, "Missing required marker fails closed", true);
        File.WriteAllBytes(marker, new byte[] { 2 });
        File.Delete(journalPath);
        Check("mismatch.missing-journal", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied, "Missing required journal fails closed", true);
        File.WriteAllText(journalPath, saved);
        // A directory at the rename target reproduces an OS write failure, not ENOSPC.
        var f = New("journal-write-failure");
        f.ActivateB();
        Directory.CreateDirectory(Path.Combine(f.Root, "publication-owners", f.A.ToString("N") + ".json"));
        Check("mismatch.write-failure", DiskFailure(() => f.Journal.Begin(f.Sa)), "Journal rename target failure rejects Begin", true);
        Check("mismatch.write-failure-temp", !Directory.EnumerateFiles(f.Root, "*.tmp", SearchOption.AllDirectories).Any(), "Failed journal write cleans temporary file", true);
        Check("mismatch.write-failure-marker", File.Exists(Path.Combine(f.Root, "publication-owners", f.A.ToString("N") + ".json.required"))
            && Throws<InvalidDataException>(() => f.Journal.Entries(f.A)), "Failed first journal write leaves fail-closed marker", true);
    }
    private static void ResolverControls(Case c, string phase, Access expected)
    {
        var resolver = new PersonalYouTubeNativeAccess(c.Root, c.Library);
        var a = new User { Id = c.A, InternalId = 1, Policy = new() };
        var b = new User { Id = c.B, InternalId = 2, Policy = new() };
        var denied = resolver.DeniedRegisteredIds(a);
        Check("resolver." + phase + ".A",
            resolver.DecideReference(c.Va.InternalId.ToString(), a) == expected
            && resolver.DecideReference(c.Ra.ItemId.ToString("N"), a) == expected
            && denied.Contains(c.Va.InternalId) == (expected == Access.Denied)
            && denied.Contains(c.Ra.InternalId) == (expected == Access.Denied),
            "Native resolver and pre-query exclusions agree for A root and child", true);
        Check("resolver." + phase + ".B",
            resolver.DecideReference(c.Va.ItemId.ToString("N"), b) == Access.Denied
            && resolver.DecideReference(c.Va.InternalId.ToString(), null) == Access.Denied
            && resolver.DecideReference(c.Vb.InternalId.ToString(), b) == Access.Allowed
            && !resolver.DeniedRegisteredIds(b).Contains(c.Vb.InternalId)
            && denied.Contains(c.Vb.InternalId), "Foreign and anonymous denied, B retains own access", true);
    }
    private static void OwnerRecovery()
    {
        var c = New("partitioned");
        c.ActivateBoth();
        Controls(c, "owners");
        var path = Path.Combine(c.Root, "publication-owners", c.A.ToString("N") + ".json");
        var saved = File.ReadAllBytes(path);
        var stamp = PersonalYouTubeSourceAuthorityStamp.Read(c.Root, c.A);
        var wrongOwner = JsonNode.Parse(saved)!;
        wrongOwner["Owner"] = c.B;
        File.WriteAllText(path, wrongOwner.ToJsonString());
        Check("partition.owner-conflict", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "An owner mismatch in the partitioned journal isolates A", true);
        File.WriteAllText(path, "{");
        Check("partition.corrupt-A", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Journal.DeniedRegisteredIds(c.A).Contains(c.Va.InternalId)
            && PersonalYouTubeSourceAuthorityStamp.Read(c.Root, c.A) != stamp, "Corrupt owner journal revokes A and invalidates cached proofs", true);
        Check("partition.keep-B", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed
            && c.Lifecycle.ReadActive(c.Sb) != null, "B retains access and resume", true);
        Check("partition.no-overwrite", Throws<InvalidDataException>(() => c.Journal.Begin(c.Sa))
            && File.ReadAllText(path) == "{", "A cannot recreate a damaged journal", true);
        File.Delete(path);
        Check("partition.missing", Throws<InvalidDataException>(() => c.Journal.Begin(c.Sa))
            && c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied, "Required missing journal denies A", true);
        File.WriteAllBytes(path, saved);
        Controls(c, "owners.restored");
        var profile = Path.Combine(c.Root, c.A.ToString("N") + ".json");
        File.WriteAllText(profile, "{");
        using var jobs = new PersonalYouTubeJobs(c.Root, (snapshot, _, _) =>
            Task.FromResult(c.Lifecycle.ReadActive(snapshot)!));
        jobs.Recover();
        jobs.DrainAsync().GetAwaiter().GetResult();
        Check("partition.jobs", jobs.Read(c.B).State == "Ready" && jobs.Read(c.A).State == "Idle",
            "Corrupt A does not stop B's scheduled job", true);
        var damaged = New("damaged-key");
        var view = damaged.Profiles.Save(damaged.B, damaged.Sb.Revision, Array.Empty<string>(), null, true);
        var key = Path.Combine(damaged.Root, "encryption.key");
        File.WriteAllBytes(key, Array.Empty<byte>());
        using var recovered = new PersonalYouTubeJobs(damaged.Root, (_, _, _) => throw new InvalidOperationException());
        recovered.Recover();
        recovered.DrainAsync().GetAwaiter().GetResult();
        Check("partition.truncated-key", recovered.Read(damaged.A).State == "Idle"
            && recovered.Read(damaged.B).State == "WaitingForSettings"
            && recovered.Read(damaged.B).ProfileRevision == view.Revision && new FileInfo(key).Length == 0,
            "Broken key blocks preparation but does not stop a profile with no key", true);
    }
    private static void Recovery()
    {
        var c = New("recovery"); c.ActivateBoth(); Controls(c, "recovery.baseline");
        Check("recovery.read-active", c.Lifecycle.ReadActive(c.Sa) != null && c.Lifecycle.ReadActive(c.Sb) != null,
            "Adapter supplies matching root, source, bound video and actual file", true);
        c.Proxy.Items.Remove(c.Ra.InternalId);
        Check("recovery.missing-root", c.Lifecycle.ReadActive(c.Sa) == null, "Missing native A root cannot be resumed", true);
        c.Lifecycle.RepairInterrupted();
        Check("recovery.rollover-A", !c.Profiles.IsCurrent(c.Sa), "Missing root rotates A generation", true);
        Check("recovery.keep-B", c.Profiles.IsCurrent(c.Sb) && c.Lifecycle.ReadActive(c.Sb) != null, "B remains resumable after A repair", true);
        var orphan = New("pre-journal-orphan");
        var staging = orphan.Staging(orphan.Sa); Directory.CreateDirectory(staging); File.WriteAllText(Path.Combine(staging, "orphan00001.mp4"), "synthetic");
        orphan.Profiles.Delete(orphan.A, orphan.Profiles.Read(orphan.A).Revision);
        orphan.Lifecycle.CleanupAsync(orphan.A, default).GetAwaiter().GetResult();
        Check("recovery.pre-journal-orphan", !Directory.Exists(Path.GetDirectoryName(staging)),
            "Deleted profile identifies its staging even before Begin", true);
        var other = orphan.Staging(orphan.Sb);
        Directory.CreateDirectory(other);
        var untouched = Path.Combine(other, "staging0002.mp4");
        File.WriteAllText(untouched, "B");
        orphan.Lifecycle.CleanupAsync(orphan.A, default).GetAwaiter().GetResult();
        Check("recovery.pre-journal-retry", File.ReadAllText(untouched) == "B",
            "Retry leaves B staging intact", true);
        var recreated = New("pre-journal-recreated");
        var previous = recreated.Staging(recreated.Sa);
        Directory.CreateDirectory(previous);
        File.WriteAllText(Path.Combine(previous, "orphan00001.mp4"), "synthetic");
        var deleted = recreated.Profiles.Delete(recreated.A, recreated.Sa.Revision);
        recreated.Profiles.Save(recreated.A, deleted.Revision, recreated.Sa.Channels, "synthetic-key-A", false);
        var current = recreated.Staging(recreated.Profiles.Prepare(recreated.A));
        Directory.CreateDirectory(current);
        recreated.Lifecycle.CleanupAsync(recreated.A, default).GetAwaiter().GetResult();
        Check("recovery.recreated", !Directory.Exists(previous) && Directory.Exists(current),
            "Only the retired staging generation is removed after recreation", true);
    }
    private static void Cleanup()
    {
        var c = New("cleanup"); c.ActivateBoth(); Controls(c, "cleanup.baseline");
        var staging = c.Staging(c.Sa); Directory.CreateDirectory(staging); File.WriteAllText(Path.Combine(staging, "staging0001.mp4"), "synthetic");
        c.Profiles.Delete(c.A, c.Profiles.Read(c.A).Revision);
        c.Lifecycle.CleanupAsync(c.A, default).GetAwaiter().GetResult();
        Check("cleanup.native-media-staging", !c.Proxy.Items.ContainsKey(c.Ra.InternalId) && !Directory.Exists(c.MediaA)
            && !Directory.Exists(Path.GetDirectoryName(staging)), "Retired root, owned media and staging removed", true);
        c.Lifecycle.CleanupAsync(c.A, default).GetAwaiter().GetResult();
        Check("cleanup.idempotent", c.Journal.DecideAbsentReference(c.Va.InternalId.ToString()) == Access.Denied,
            "Retry retains durable identity tombstone", true);
        Check("cleanup.other", c.Lifecycle.ReadActive(c.Sb) != null, "B files and resume survive A cleanup", true);
        var unexpected = New("cleanup-unexpected"); unexpected.ActivateBoth();
        File.WriteAllText(Path.Combine(unexpected.MediaA, "unmanaged.txt"), "synthetic");
        unexpected.Profiles.Delete(unexpected.A, unexpected.Profiles.Read(unexpected.A).Revision);
        Check("cleanup.unexpected", Throws<InvalidDataException>(() => unexpected.Lifecycle.CleanupAsync(unexpected.A, default).GetAwaiter().GetResult())
            && File.Exists(Path.Combine(unexpected.MediaA, "unmanaged.txt")), "Unexpected media retained for explicit handling", true);
        Check("cleanup.non-atomic", !unexpected.Proxy.Items.ContainsKey(unexpected.Ra.InternalId) && Directory.Exists(unexpected.MediaA),
            "Native removal precedes disk rejection; cleanup is retryable, not atomic", null);
        Check("cleanup.unknown-B", unexpected.Lifecycle.ReadActive(unexpected.Sb) != null
            && unexpected.Decide(unexpected.Va, unexpected.Ra, unexpected.A, unexpected.MediaA) == Access.Denied,
            "A remains revoked and B stays available during disk rejection", true);
        File.Move(Path.Combine(unexpected.MediaA, "unmanaged.txt"), Path.Combine(unexpected.Root, "retained.txt"));
        unexpected.Lifecycle.CleanupAsync(unexpected.A, default).GetAwaiter().GetResult();
        Check("cleanup.retry-after-native-removal", !Directory.Exists(unexpected.MediaA)
            && File.ReadAllText(Path.Combine(unexpected.Root, "retained.txt")) == "synthetic"
            && unexpected.Lifecycle.ReadActive(unexpected.Sb) != null,
            "After moving the unknown file aside, retry removes only managed A media", true);
        var changed = New("cleanup-directory-replaced");
        changed.ActivateBoth();
        changed.Profiles.Delete(changed.A, changed.Sa.Revision);
        var original = changed.MediaA + ".original";
        var replacement = Path.Combine(changed.MediaA, "replacement.mp4");
        changed.Proxy.AfterRemoval = () =>
        {
            Directory.Move(changed.MediaA, original);
            Directory.CreateDirectory(changed.MediaA);
            File.WriteAllText(replacement, "preserve");
        };
        Check("cleanup.directory-replaced", Throws<InvalidDataException>(() =>
            changed.Lifecycle.CleanupAsync(changed.A, default).GetAwaiter().GetResult())
            && File.ReadAllText(replacement) == "preserve" && Directory.Exists(original)
            && changed.Lifecycle.ReadActive(changed.Sb) != null, "Native removal cannot redirect cleanup to another directory", true);
        Check("cleanup.replaced-retry", Throws<InvalidDataException>(() =>
            new PersonalYouTubeLifecycle(changed.Root, changed.Library, null).CleanupAsync(changed.A, default).GetAwaiter().GetResult())
            && File.ReadAllText(replacement) == "preserve", "A fresh cleanup cannot adopt a replacement directory", true);
        Directory.Move(changed.MediaA, changed.MediaA + ".replacement");
        Directory.Move(original, changed.MediaA);
        changed.Lifecycle.CleanupAsync(changed.A, default).GetAwaiter().GetResult();
        Check("cleanup.directory-retry", !Directory.Exists(changed.MediaA)
            && File.Exists(Path.Combine(changed.MediaA + ".replacement", "replacement.mp4")), "Retry after restoration preserves unrelated files", true);
        var outside = Path.Combine(Base, "link-target"); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "sentinel000.mp4"), "synthetic");
        var linked = New("cleanup-link");
        var gen = Path.GetDirectoryName(linked.Staging(linked.Sa))!; Directory.CreateDirectory(Path.GetDirectoryName(gen)!);
        var linkType = CreateDirectoryLink(gen, outside);
        try
        {
            Check("cleanup.symlink", Throws<InvalidDataException>(() => linked.Lifecycle.DeleteStaging(linked.A, linked.Sa.CollectionId, linked.Sa.GenerationId))
                && File.Exists(Path.Combine(outside, "sentinel000.mp4")), $"Generation {linkType} rejected; outside sentinel intact", true);
        }
        finally { Directory.Delete(gen); }
        // Test the configured root separately with a disposable target.
        var storageLink = Path.Combine(Base, "storage-link");
        var owner = Guid.NewGuid(); var collection = Guid.NewGuid(); var generation = Guid.NewGuid();
        var taskPath = Path.Combine(outside, "buffer", owner.ToString("N"), collection.ToString("N"), generation.ToString("N"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(taskPath); var file = Path.Combine(taskPath, "outside0001.mp4"); File.WriteAllText(file, "synthetic");
        linkType = CreateDirectoryLink(storageLink, outside);
        try
        {
            var lifecycle = new PersonalYouTubeLifecycle(storageLink, linked.Library, null);
            Check("cleanup.storage-root-link", Throws<InvalidDataException>(() => lifecycle.DeleteStaging(owner, collection, generation))
                && File.Exists(file), $"Configured root {linkType} rejected; target staging intact", true);
        }
        finally { Directory.Delete(storageLink); }
    }
    private static string CreateDirectoryLink(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
            return "symlink";
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is UnauthorizedAccessException or IOException)
        {
            // Windows permits a directory junction without the symlink privilege.
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("New-Item -ItemType Junction -Path '" + path.Replace("'", "''")
                + "' -Target '" + target.Replace("'", "''") + "' -ErrorAction Stop | Out-Null");
            using var process = Process.Start(start)!;
            if (!process.WaitForExit(10000) || process.ExitCode != 0 ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                throw new IOException("Cannot create test junction.");
            return "junction";
        }
    }
    private static void Restore()
    {
        var root = Path.Combine(Base, "restore/data/youtube-personal");
        var history = Path.Combine(Base, "history");
        PersonalYouTubeRecoveryHistory.Attach(root, history);
        var c = new Case(root); c.ActivateBoth();
        Controls(c, "restore.baseline");
        var backup = Path.Combine(Base, "backup"); Copy(c.Root, backup);
        Copy(backup, c.Root);
        Check("restore.coherent", new PersonalYouTubeStore(c.Root).Prepare(c.A).ApiKey == "synthetic-key-A"
            && c.Lifecycle.ReadActive(c.Sa) != null && c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Allowed,
            "Coherent file backup restores key, profile, binding and journal against matching adapter native state", true);
        c.Profiles.Delete(c.A, c.Profiles.Read(c.A).Revision);
        Check("restore.deleted-before", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied, "Current deletion denies A", true);
        Copy(backup, c.Root);
        Check("restore.replays-revocation", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Profiles.Read(c.A).State == "Deleted" && c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed,
            "External history denies the restored deleted generation and preserves B", true);
        var reopened = c.Profiles.Save(c.A, c.Profiles.Read(c.A).Revision, c.Sa.Channels, "synthetic-key-A", false);
        Check("restore.new-generation", reopened.GenerationId != c.Sa.GenerationId && c.Profiles.Read(c.A).State == "Draft"
            && c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied, "New consent cannot reactivate the old generation", true);
        var record = Directory.EnumerateFiles(history, c.A.ToString("N") + ".json", SearchOption.AllDirectories).Single();
        var recordBytes = File.ReadAllBytes(record);
        File.Delete(record);
        Check("restore.missing-history", Throws<InvalidDataException>(() => c.Profiles.Read(c.A))
            && c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "Missing owner record fails closed without blocking B", true);
        File.WriteAllBytes(record, recordBytes);
        var marker = Path.Combine(c.Root, "recovery-history.id");
        File.Delete(marker);
        Copy(backup, c.Root);
        File.Delete(marker);
        Check("restore.missing-marker", Throws<InvalidDataException>(() => PersonalYouTubeRecoveryHistory.Attach(c.Root, history))
            && !File.Exists(marker), "A missing recovery marker cannot authorize restored profiles", true);
        File.Copy(Path.Combine(backup, "recovery-history.id"), marker);
        PersonalYouTubeRecoveryHistory.Attach(c.Root, history);
        Check("restore.marker-repaired", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
            && c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed,
            "Restoring the marker cannot reactivate a revoked generation", true);
        var keyPath = Path.Combine(c.Root, "encryption.key"); var key = File.ReadAllBytes(keyPath);
        File.WriteAllBytes(keyPath, RandomNumberGenerator.GetBytes(key.Length));
        Check("restore.key-mismatch", Throws<CryptographicException>(() => c.Profiles.Prepare(c.B)), "Wrong encryption key prevents preparation", true);
        Check("restore.key-access", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed,
            "Existing local playback remains available with valid ownership and publication", true);
        File.WriteAllBytes(keyPath, key); CryptographicOperations.ZeroMemory(key);
        c.Proxy.Items[c.Rb.InternalId] = new CollectionFolder { InternalId = c.Rb.InternalId, Id = Guid.NewGuid() };
        Check("restore.native-mismatch", c.Lifecycle.ReadActive(c.Sb) == null, "Mismatched native GUID cannot resume", true);
        var path = Path.Combine(c.Root, "publication-owners", c.A.ToString("N") + ".json"); var saved = File.ReadAllText(path); var doc = JsonNode.Parse(saved)!;
        doc["Journal"]!["Version"] = 2; File.WriteAllText(path, doc.ToJsonString());
        Check("restore.unsupported-version", Throws<InvalidDataException>(() => c.Journal.Entries(c.A)), "Unsupported owner journal version is rejected", true);
        File.WriteAllText(path, saved);
    }
    private static void VerifyRestoredMedia()
    {
        var c = New("verified-restore"); c.ActivateBoth();
        var proofs = new PersonalYouTubeSourceAttestations(c.Root);
        proofs.Register(new[] { Proof(c.Sa, c.Va), Proof(c.Sb, c.Vb) });
        PersonalYouTubeSourceAttestations.Entry Proof(PersonalYouTubeStore.Prepared owner, Item video)
        {
            var source = c.Proxy.Items[video.InternalId].Path;
            var bytes = File.ReadAllBytes(source);
            return new(owner.OwnerUserId, owner.CollectionId, owner.GenerationId, video.InternalId, video.ItemId,
                source, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        }
        var restoreRequest = Path.Combine(c.Root, "restore-media.request");
        File.WriteAllBytes(restoreRequest, Array.Empty<byte>());
        var aVideo = c.Proxy.Items[c.Va.InternalId].Path;
        var original = File.ReadAllBytes(aVideo);
        File.WriteAllText(aVideo, "synthetic-X");
        Check("restore.tampered", Throws<InvalidDataException>(c.Lifecycle.VerifyRestore) && File.Exists(restoreRequest),
            "A same-length replacement does not pass restore attestation", true);
        File.WriteAllBytes(aVideo, original);
        c.Proxy.Items[c.Rb.InternalId].Id = Guid.NewGuid();
        Check("restore.root-guid", Throws<InvalidDataException>(c.Lifecycle.VerifyRestore) && File.Exists(restoreRequest),
            "A mismatched native root GUID cannot be rebound", true);
        c.Proxy.Items[c.Rb.InternalId].Id = c.Rb.ItemId;
        c.Lifecycle.VerifyRestore();
        Check("restore.verified", !File.Exists(restoreRequest) && c.Lifecycle.ReadActive(c.Sb) != null,
            "Matching media and bindings complete explicit restore verification", true);
    }
    private static void HookAvailability()
    {
        var c = New("hook");
        var state = PersonalYouTubeNativeCreationHook.Install(c.Library);
        Check("hook.unsupported", !state.Installed && !state.ContractMatched, "Unverified SDK adapter cannot satisfy native hook contract", true);
        var before = c.Journal.Entries().Length;
        Check("hook.publisher-blocked", Throws<InvalidOperationException>(() => new PersonalYouTubeNativePublisher(c.Root, c.Library)
            .CreatePreparingLibrary(c.Sa, "YouTube synthetic")) && c.Proxy.AddCalls == 0 && c.Journal.Entries().Length == before
            && !Directory.Exists(Path.Combine(c.Root, "media")), "Publisher blocks before journal/media/native mutation when hook unavailable", true);
    }
    private static async Task Crash(string phase)
    {
        var directory = Path.Combine(Base, "crash-" + phase); Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { Assembly.GetExecutingAssembly().Location, "--child", directory, phase }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        try
        {
            var deadline = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(directory, "ready")))
            {
                if (process.HasExited) throw new Exception("Child did not reach phase: " + await process.StandardError.ReadToEndAsync());
                if (deadline.Elapsed > TimeSpan.FromSeconds(20)) throw new Exception("Child phase timeout");
                await Task.Delay(25);
            }
            process.Kill(); await process.WaitForExitAsync();
            var c = new Case(directory, load: true);
            Check("crash." + phase + ".process", process.HasExited && process.ExitCode != 0, "Actual .NET child forcibly terminated at persisted component boundary", true);
            Check("crash." + phase + ".B", c.Decide(c.Vb, c.Rb, c.B, c.MediaB) == Access.Allowed, "B binding/journal positive control after new process", true);
            if (phase is "Preparing" or "Reserved" or "Publishing")
            {
                Check("crash." + phase + ".denied", c.Decide(c.Va, c.Ra, c.A, c.MediaA) == Access.Denied
                    && c.Decide(c.Va, c.Ra, c.B, c.MediaA) == Access.Denied, "Unfinished A publication denied to owner and foreign", true);
                c.Lifecycle.RepairInterrupted();
                Check("crash." + phase + ".repair", !c.Profiles.IsCurrent(c.Sa), "Repair rotates incomplete generation", true);
                c.Lifecycle.CleanupAsync(c.A, default).GetAwaiter().GetResult();
                Check("crash." + phase + ".cleanup", !Directory.Exists(c.MediaA), "Retired partially copied media removed with adapter native state", true);
            }
            else if (phase == "Active")
            {
                Check("crash.Active.resume", c.Lifecycle.ReadActive(c.Sa) != null && c.Decide(c.Va, c.Ra, c.B, c.MediaA) == Access.Denied,
                    "Activated component state resumes; foreign remains denied", true);
            }
            else if (phase == "Cleaning")
            {
                c.Lifecycle.CleanupAsync(c.A, default).GetAwaiter().GetResult();
                Check("crash.Cleaning.retry", !Directory.Exists(c.MediaA) && c.Lifecycle.ReadActive(c.Sb) != null,
                    "Cleanup retry finishes remaining files and preserves B", true);
            }
            else
            {
                c.Lifecycle.RepairInterrupted();
                Check("crash." + phase + ".pre-journal", c.Profiles.IsCurrent(c.Sa), "Pre-journal generation retained; job runtime must restart work", true);
            }
        }
        finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); } }
    }
    private static void Child(string directory, string phase)
    {
        var c = new Case(directory); c.ActivateB();
        File.WriteAllText(Path.Combine(directory, "identities.json"), JsonSerializer.Serialize(new Identities(c.A, c.B, c.Ra, c.Va, c.Rb, c.Vb)));
        if (phase == "Buffering") { var path = c.Staging(c.Sa); Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "staging0001.mp4"), "synthetic"); }
        if (phase is "Preparing" or "Reserved" or "Publishing" or "Active" or "Cleaning") c.Journal.Begin(c.Sa);
        if (phase is "Reserved" or "Publishing" or "Active" or "Cleaning") c.Journal.ReserveRootIdentity(c.Sa, c.Ra.ItemId);
        if (phase is "Publishing" or "Active" or "Cleaning") { c.FilesA(); c.Bindings.Register(c.Sa, new[] { c.Ra, c.Va }); }
        if (phase is "Active" or "Cleaning") c.Journal.Activate(c.Sa, c.Ra);
        if (phase == "Cleaning") { c.Profiles.Delete(c.A, c.Profiles.Read(c.A).Revision); File.Delete(Path.Combine(c.MediaA, "aaaaaaaaaaa.mp4")); }
        File.WriteAllText(Path.Combine(directory, "ready"), phase);
        Thread.Sleep(Timeout.Infinite);
    }
    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from).Where(file => Path.GetFileName(file) != ".writer.lock"))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var directory in Directory.EnumerateDirectories(from)) Copy(directory, Path.Combine(to, Path.GetFileName(directory)));
    }
    private sealed record Identities(Guid A, Guid B, Item Ra, Item Va, Item Rb, Item Vb);
    private sealed class Case
    {
        internal string Root;
        internal Guid A = Guid.NewGuid(), B = Guid.NewGuid();
        internal Item Ra = new(101, Guid.NewGuid()), Va = new(102, Guid.NewGuid()), Rb = new(201, Guid.NewGuid()), Vb = new(202, Guid.NewGuid());
        internal PersonalYouTubeStore Profiles;
        internal PersonalYouTubeStore.Prepared Sa, Sb;
        internal PersonalYouTubePublicationJournal Journal;
        internal PersonalYouTubeNativeBindings Bindings;
        internal ILibraryManager Library;
        internal LibraryProxy Proxy;
        internal PersonalYouTubeLifecycle Lifecycle;
        internal string MediaA => Journal.MediaPath(new(A, Sa.CollectionId, Sa.GenerationId, Sa.Revision, "Preparing", null));
        internal string MediaB => Journal.MediaPath(new(B, Sb.CollectionId, Sb.GenerationId, Sb.Revision, "Preparing", null));
        internal Case(string root, bool load = false)
        {
            Root = root; Profiles = new(root); Journal = new(root); Bindings = new(root);
            if (load)
            {
                var ids = JsonSerializer.Deserialize<Identities>(File.ReadAllText(Path.Combine(root, "identities.json")))!;
                (A, B, Ra, Va, Rb, Vb) = (ids.A, ids.B, ids.Ra, ids.Va, ids.Rb, ids.Vb);
                // Cleaning snapshots were valid before persisted deletion.
                var av = Profiles.Read(A);
                Sa = new(A, av.CollectionId, av.GenerationId, av.State == "Deleted" ? av.Revision - 1 : av.Revision,
                    av.State == "Deleted" ? av.KeyRevision - 1 : av.KeyRevision, new[] { "UC" + new string('a', 22) }, "synthetic-key-A");
            }
            else
            {
                Profiles.Save(A, 0, new[] { "UC" + new string('a', 22) }, "synthetic-key-A", false);
                Profiles.Save(B, 0, new[] { "UC" + new string('b', 22) }, "synthetic-key-B", false);
                Sa = Profiles.Prepare(A);
            }
            Sb = Profiles.Prepare(B);
            Library = DispatchProxy.Create<ILibraryManager, LibraryProxy>(); Proxy = (LibraryProxy)Library;
            Lifecycle = new(root, Library, null);
            Proxy.Add(Ra, Va, MediaA, "aaaaaaaaaaa.mp4"); Proxy.Add(Rb, Vb, MediaB, "bbbbbbbbbbb.mp4");
        }
        internal Access Decide(Item item, Item parent, Guid owner, string media) => Journal.DecideItem(item, new[] { parent }, owner, Path.Combine(media, "aaaaaaaaaaa.mp4"));
        internal void FilesA() { Directory.CreateDirectory(MediaA); File.WriteAllText(Path.Combine(MediaA, "aaaaaaaaaaa.mp4"), "synthetic-A"); }
        internal void ActivateB()
        {
            var entry = Journal.Begin(Sb); Journal.ReserveRootIdentity(Sb, Rb.ItemId); Bindings.Register(Sb, new[] { Rb, Vb });
            Directory.CreateDirectory(MediaB); File.WriteAllText(Path.Combine(MediaB, "bbbbbbbbbbb.mp4"), "synthetic-B"); Journal.Activate(Sb, Rb);
        }
        internal void ActivateBoth()
        {
            ActivateB(); Journal.Begin(Sa); Journal.ReserveRootIdentity(Sa, Ra.ItemId); Bindings.Register(Sa, new[] { Ra, Va }); FilesA(); Journal.Activate(Sa, Ra);
        }
        internal string Staging(PersonalYouTubeStore.Prepared snapshot) => Path.Combine(Root, "buffer", snapshot.OwnerUserId.ToString("N"), snapshot.CollectionId.ToString("N"), snapshot.GenerationId.ToString("N"), Guid.NewGuid().ToString("N"));
    }
}

public class LibraryProxy : DispatchProxy
{
    internal Dictionary<long, BaseItem> Items = new();
    private Dictionary<long, string> Sources = new();
    internal int AddCalls;
    internal Action? AfterRemoval;
    internal void Add(Item root, Item video, string path, string filename)
    {
        Items[root.InternalId] = new CollectionFolder { InternalId = root.InternalId, Id = root.ItemId };
        Items[video.InternalId] = new Video { InternalId = video.InternalId, Id = video.ItemId, ParentId = root.InternalId, Path = Path.Combine(path, filename) };
        Sources[root.InternalId] = path;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "GetItemById": return args![0] is long id ? Items.GetValueOrDefault(id) : Items.Values.SingleOrDefault(i => i.Id == (Guid)args![0]!);
            case "GetCollectionFolders": return Array.Empty<Folder>();
            case "GetItemList":
                var query = (InternalItemsQuery)args![0]!;
                return Items.Values.Where(i => query.AncestorIds.Contains(i.ParentId)).ToArray();
            case "GetVirtualFolders":
                // Construct the SDK's declared return type without using server internals.
                var element = method.ReturnType.IsArray ? method.ReturnType.GetElementType()! : method.ReturnType.GetGenericArguments()[0];
                var values = Sources.Where(pair => Items.ContainsKey(pair.Key)).Select(pair => {
                    var value = Activator.CreateInstance(element)!;
                    element.GetProperty("ItemId")!.SetValue(value, pair.Key.ToString());
                    element.GetProperty("Locations")!.SetValue(value, new[] { pair.Value });
                    return value;
                }).ToArray();
                var array = Array.CreateInstance(element, values.Length); for (var i = 0; i < values.Length; i++) array.SetValue(values[i], i);
                return method.ReturnType.IsArray ? array : Activator.CreateInstance(method.ReturnType, array);
            case "RemoveVirtualFolder":
                Items.Remove((long)args![0]!);
                AfterRemoval?.Invoke();
                return null;
            case "AddVirtualFolder": AddCalls++; throw new Exception("Unprotected native call reached adapter");
            default: throw new NotSupportedException(method.Name);
        }
    }
}
