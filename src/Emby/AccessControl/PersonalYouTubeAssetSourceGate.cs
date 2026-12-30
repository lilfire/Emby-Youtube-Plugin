using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;

namespace Emby.YouTubePlugin;

// Binds audited native producer outputs to one private request. Derived image
// and subtitle cache files must match an independently computed recipe path and
// a content attestation written right after the native producer created them in
// an authorized private request. Unattested or changed cache files are removed so
// the native producer regenerates them. Delivery serves the verified bytes of one
// opened handle and rechecks access while the body is sent. Intermediate image
// chains (converted, enhanced or imagecache copies) never match the registered
// source and are denied. Chunked subtitle output is disabled for private items.
internal static class PersonalYouTubeAssetSourceGate
{
    private const string Owner = "emby.youtubeplugin.personal-asset-source";
    private static readonly AsyncLocal<Scope?> Current = new();
    private static readonly object Gate = new();
    private static Func<bool>? Verify;
    private static PropertyInfo? JobOutput, JobChunked;
    private static MethodInfo? JobFinish, JobFault;
    private static MethodInfo? ImageCacheRoot, SubtitleCacheRoot, SubtitleOptions;
    private static FieldInfo? SubtitleJson, SubtitleOptionsManager;
    private static bool Installed;
    private static string Error = "NotInitialized";
    private static long Producers, Outputs, Denied, ImageRecipes, SubtitleRecipes, Attested, Regenerated, VerifiedReads, Revoked;
    private static string LastFailure = "";
    internal sealed record State(bool Installed, string Error, long Producers, long Outputs, long Denied, long ImageRecipes = 0, int ImageRecipeVersion = 0,
        long SubtitleRecipes = 0, long Attested = 0, long Regenerated = 0, long VerifiedReads = 0, long Revoked = 0, int ContentAttestationVersion = 0, string LastFailure = "");
    internal sealed class Production
    {
        internal readonly string Path, Kind, Root, Source; internal readonly long ItemId;
        internal readonly (long Length, long Ticks) SourceFingerprint; internal readonly bool Fresh; internal readonly SemaphoreSlim Lock;
        internal Production(string path, string kind, string root, string source, long itemId, (long, long) fingerprint, bool fresh, SemaphoreSlim gate)
        { Path = path; Kind = kind; Root = root; Source = System.IO.Path.GetFullPath(source); ItemId = itemId; SourceFingerprint = fingerprint; Fresh = fresh; Lock = gate; }
    }
    internal sealed class Scope
    {
        internal CancellationToken RequestCancelled;
        internal readonly Scope? Previous;
        internal readonly bool Image;
        internal readonly Func<long, string, bool> ImageInput;
        internal readonly Func<string, string, bool> SubtitleInput;
        internal readonly Func<string, bool> Direct;
        internal readonly ImageType Type;
        internal readonly int Index;
        internal readonly Guid OwnerId;
        internal readonly long ItemId;
        internal readonly string Directory;
        internal volatile bool Failed, Constructing = true;
        private static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        private readonly Dictionary<string, Func<bool>> Paths = new(Comparer);
        private readonly HashSet<string> Derived = new(Comparer);
        private readonly Dictionary<string, Func<bool>> ImageSources = new(Comparer);
        private readonly Dictionary<string, Func<bool>> SubtitleSources = new(Comparer);
        private readonly Dictionary<string, Func<bool>> Candidates = new(Comparer);
        private readonly Dictionary<string, Production> Productions = new(Comparer);
        internal Scope(bool image, ImageType type, int index, Guid owner, long itemId, string directory,
            Func<long, string, bool> imageInput, Func<string, string, bool> subtitleInput, Func<string, bool> direct)
        {
            Previous = Current.Value; Image = image; Type = type; Index = index; OwnerId = owner; ItemId = itemId; Directory = directory;
            ImageInput = imageInput; SubtitleInput = subtitleInput; Direct = direct;
        }
        internal bool AllowedPath(string path)
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) return !Failed && (Direct(path) || Paths.TryGetValue(System.IO.Path.GetFullPath(path), out var input) && input());
        }
        internal bool IsDerived(string path) { using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) return Derived.Contains(System.IO.Path.GetFullPath(path)); }
        internal void Add(string path, Func<bool> input, bool derived)
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled))
            {
                if (Failed || !Constructing || string.IsNullOrEmpty(path) || !input()) throw Missing();
                var full = System.IO.Path.GetFullPath(path);
                Paths[full] = input; if (derived) Derived.Add(full); Interlocked.Increment(ref Outputs);
            }
        }
        internal void ImageSource(string path, Func<bool> input)
        { using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) { if(Failed || !Constructing || !input()) throw Missing(); ImageSources[System.IO.Path.GetFullPath(path)] = input; } }
        internal Func<bool> ImageSourceProof(string path)
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled))
            {
                if(Failed || !Constructing || !ImageSources.TryGetValue(System.IO.Path.GetFullPath(path), out var input) || !input()) throw Missing();
                return input;
            }
        }
        internal void SubtitleSource(string path, Func<bool> input)
        { using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) { if(Failed || !Constructing || !input()) throw Missing(); SubtitleSources[System.IO.Path.GetFullPath(path)] = input; } }
        // A subtitle recipe starts from the registered media/sidecar input or,
        // for JSON output, from a derived file produced in this request.
        internal Func<bool> SubtitleSourceProof(string path, bool allowDerived)
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled))
            {
                var full = System.IO.Path.GetFullPath(path);
                if(!Failed && Constructing && SubtitleSources.TryGetValue(full, out var input) && input()) return input;
                if(!Failed && Constructing && allowDerived && Candidates.TryGetValue(full, out var derived) && derived()) return derived;
                throw Missing();
            }
        }
        internal bool Candidate(Production production, Func<bool> input)
        {
            using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled))
            {
                if(Failed || !Constructing || !input()) throw Missing();
                if(Productions.ContainsKey(production.Path)) return false;
                Candidates[production.Path] = input; Productions[production.Path] = production; return true;
            }
        }
        internal bool HoldsProduction(string path) { using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) return Productions.ContainsKey(System.IO.Path.GetFullPath(path)); }
        internal Production[] Held() { using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) return Productions.Values.ToArray(); }
        internal Func<bool>? CandidateInput(string path) { using (PersonalYouTubeTransferLease.EnterMonitor(Paths, RequestCancelled)) return Candidates.TryGetValue(System.IO.Path.GetFullPath(path), out var input) ? input : null; }
        internal void ReleaseProductions()
        {
            Production[] held;
            lock(Paths) { held = Productions.Values.ToArray(); Productions.Clear(); }
            foreach(var production in held) production.Lock.Release();
        }
    }
    private sealed record Proof(Scope Scope, Func<bool> Stable);
    private sealed record CacheProof(Scope Scope, string Expected, string Root, string Source, Func<bool> Stable);
    internal static State Snapshot()
    {
        lock (Gate)
        {
            bool valid; try { valid = Installed && Verify?.Invoke() == true; } catch (Exception) { valid = false; }
            return new(valid, valid ? "" : Installed ? "PatchLost" : Error, Interlocked.Read(ref Producers), Interlocked.Read(ref Outputs), Interlocked.Read(ref Denied), Interlocked.Read(ref ImageRecipes), valid ? 1 : 0,
                Interlocked.Read(ref SubtitleRecipes), Interlocked.Read(ref Attested), Interlocked.Read(ref Regenerated), Interlocked.Read(ref VerifiedReads), Interlocked.Read(ref Revoked), valid ? 1 : 0, Volatile.Read(ref LastFailure));
        }
    }
    private static string Hash(MethodInfo method) => PersonalYouTubeNativeContractHash.Canonical(method);
    internal static State Install()
    {
        lock (Gate)
        {
            if (Installed) return Snapshot();
            var stage = "FindImage";
            try
            {
                Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(name)).Single(type => type != null)!;
                var image = Find("Emby.Drawing.ImageProcessor").GetMethod("ProcessImage", new[] { typeof(ImageProcessingOptions), typeof(CancellationToken) })!;
                stage = "FindSubtitle";
                var encoder = Find("Emby.Server.MediaEncoding.Subtitles.SubtitleEncoder");
                var subtitle = encoder.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(method => method.Name == "GetSubtitleJob" && method.GetParameters().Length == 12);
                stage = "Contract";
                if (image.ReturnType != typeof(Task<Tuple<string, string, DateTimeOffset>>)
                    || !subtitle.ReturnType.IsGenericType || subtitle.ReturnType.GetGenericTypeDefinition() != typeof(Task<>)
                    || subtitle.ReturnType.GetGenericArguments()[0].FullName != "MediaBrowser.Controller.MediaEncoding.ISubtitleConversionJob"
                    || subtitle.GetParameters()[9].ParameterType != typeof(bool) || subtitle.GetParameters()[9].Name != "enableChunkedResponse"
                    || Hash(image) != "F7FEFE139B5BD9049FE7DEC85A3490D6ADEC300CC3E4F401951726A21714B7AB"
                    || Hash(subtitle) != "648D30A8D9F44E7D8BF0F4A0BDBEDB7DE587BEA890F3AC304F610E3AD885648A") throw new InvalidOperationException();
                string AsyncHash(MethodInfo method) => Hash(method.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType
                    .GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!);
                if (AsyncHash(image) != "F1118A4EBEABCC48A75D8658E1ACF6C70BE6C193D03B8A955B9A814269999B7B"
                    || AsyncHash(subtitle) != "71C777FEC44EF018D12A6E4A7B832F442C03FFE53C44ED4DDC9664423D194288") throw new InvalidOperationException();
                stage = "ImageCacheContract";
                var cache = image.DeclaringType!.GetMethod("GetCacheFilePath", BindingFlags.Instance | BindingFlags.NonPublic)!;
                ImageCacheRoot = image.DeclaringType.GetMethod("GetResizedImageCachePath", BindingFlags.Instance | BindingFlags.NonPublic)!;
                if(cache.ReturnType != typeof(string) || !cache.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] {
                    typeof(string), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(DateTimeOffset), typeof(ImageFormat), typeof(int?), typeof(string), typeof(string) })
                    || Hash(cache) != "6099FEDB8EC28B3BF08D9D055EC3160991107083A62FCD98506478261505A628"
                    || ImageCacheRoot.ReturnType != typeof(string) || Hash(ImageCacheRoot) != "7CD0EDE19C22395EF13DBA3A76A7F757A44EF8CD1E0FE21A8BC28BF5A0765F4D") throw new InvalidOperationException();
                stage = "SubtitleCacheContract";
                var subtitleCache = encoder.GetMethod("GetSubtitleCachePath", BindingFlags.Instance | BindingFlags.NonPublic)!;
                SubtitleCacheRoot = encoder.GetProperty("SubtitleCachePath", BindingFlags.Instance | BindingFlags.NonPublic)!.GetMethod!;
                SubtitleJson = encoder.GetField("_json", BindingFlags.Instance | BindingFlags.NonPublic)!;
                SubtitleOptionsManager = encoder.GetField("subtitleOptionsManager", BindingFlags.Instance | BindingFlags.NonPublic)!;
                // Native GetSubtitleOptions() is an extension that casts GetOptions().
                SubtitleOptions = SubtitleOptionsManager.FieldType.GetMethod("GetOptions", Type.EmptyTypes) ?? throw new InvalidOperationException();
                var optionsType = Find("Emby.Server.MediaEncoding.Configuration.Subtitles.SubtitleOptions");
                if (optionsType.GetProperty("SubtitleOptionsContent") == null || optionsType.GetProperty("SubtitleOptionsAppearance") == null) throw new InvalidOperationException();
                if(subtitleCache.ReturnType != typeof(string) || !subtitleCache.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] {
                    typeof(string), typeof(MediaProtocol), typeof(int), typeof(string), typeof(long), typeof(long), typeof(bool) })
                    || Hash(subtitleCache) != "888C8D9DF6A47D6BD56FF9320FE04807C7ABD96F9A774123CCF37DA36B6C4F15"
                    || SubtitleCacheRoot.ReturnType != typeof(string) || SubtitleJson.FieldType.GetMethod("SerializeToString", new[] { typeof(object) }) == null)
                    throw new InvalidOperationException();
                var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
                var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
                var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var jobType = subtitle.ReturnType.GetGenericArguments()[0];
                JobFinish = typeof(PersonalYouTubeAssetSourceGate).GetMethod(nameof(FinishSubtitle), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(jobType);
                JobFault = typeof(Task).GetMethod(nameof(Task.FromException), 1, new[] { typeof(Exception) })!.MakeGenericMethod(jobType);
                stage = "JobOutput";
                JobOutput = jobType.GetProperty("OutputPath") ?? throw new InvalidOperationException();
                JobChunked = jobType.GetProperty("IsChunked") ?? throw new InvalidOperationException();
                if (JobOutput.PropertyType != typeof(string) || JobOutput.GetMethod == null || JobChunked.PropertyType != typeof(bool)) throw new InvalidOperationException();
                MethodInfo Hook(string name)
                {
                    var hook = typeof(PersonalYouTubeAssetSourceGate).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
                    return hook.IsGenericMethodDefinition ? hook.MakeGenericMethod(jobType) : hook;
                }
                object Patch(string name)
                {
                    var patch = Activator.CreateInstance(methodType, Hook(name))!;
                    methodType.GetField("priority")!.SetValue(patch, 800); return patch;
                }
                var harmony = Activator.CreateInstance(harmonyType, Owner)!;
                var apply = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
                stage = "ApplyImage";
                apply.Invoke(harmony, new object?[] { image, Patch(nameof(BeforeImage)), Patch(nameof(AfterImage)), null, null });
                stage = "ApplySubtitle";
                apply.Invoke(harmony, new object?[] { subtitle, Patch(nameof(BeforeSubtitle)), Patch(nameof(AfterSubtitle)), null, null });
                stage = "ApplyImageCache";
                apply.Invoke(harmony, new object?[] { cache, Patch(nameof(BeforeImageCache)), Patch(nameof(AfterImageCache)), null, null });
                stage = "ApplySubtitleCache";
                apply.Invoke(harmony, new object?[] { subtitleCache, Patch(nameof(BeforeSubtitleCache)), Patch(nameof(AfterSubtitleCache)), null, null });
                bool Has(MethodInfo native, string field, string name)
                {
                    var info = harmonyType.GetMethod("GetPatchInfo", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, new object[] { native });
                    var entries = info?.GetType().GetField(field)!.GetValue(info) as System.Collections.IEnumerable;
                    return entries != null && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                        && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry) == Hook(name));
                }
                stage = "Verify";
                Verify = () => Has(image, "Prefixes", nameof(BeforeImage)) && Has(image, "Postfixes", nameof(AfterImage))
                    && Has(subtitle, "Prefixes", nameof(BeforeSubtitle)) && Has(subtitle, "Postfixes", nameof(AfterSubtitle))
                    && Has(cache, "Prefixes", nameof(BeforeImageCache)) && Has(cache, "Postfixes", nameof(AfterImageCache))
                    && Has(subtitleCache, "Prefixes", nameof(BeforeSubtitleCache)) && Has(subtitleCache, "Postfixes", nameof(AfterSubtitleCache));
                if (!Verify()) throw new InvalidOperationException();
                Installed = true; Error = "";
            }
            catch (Exception error) { Installed = false; Error = stage + ":" + (error is TargetInvocationException { InnerException: not null } reflection ? reflection.InnerException!.GetType().Name : error.GetType().Name); }
            return Snapshot();
        }
    }
    internal static Scope Begin(bool image, ImageType type, int index, Guid owner, long itemId, string directory,
        Func<long, string, bool> imageInput, Func<string, string, bool> subtitleInput, Func<string, bool> direct, CancellationToken cancel)
    {
        if (!Snapshot().Installed) throw Missing();
        var scope = new Scope(image, type, index, owner, itemId, directory, imageInput, subtitleInput, direct) { RequestCancelled = cancel };
        Current.Value = scope;
        return scope;
    }
    internal static void Restore(Scope? scope) { if (scope != null && ReferenceEquals(Current.Value, scope)) Current.Value = scope.Previous; }
    internal static void End(Scope? scope) { if (scope != null) { scope.Constructing = false; scope.ReleaseProductions(); } Restore(scope); }
    private static ResourceNotFoundException Missing() => new("Item not found.");
    // Internal denial reason (fixed code). Callers still see the generic 404.
    private sealed class Denial : Exception { internal readonly string Code; internal Denial(string code) : base(code) { Code = code; } }
    // Stage and exception type only; never paths, names or provider text.
    private static void Fail(Scope scope, string stage = "", Exception? error = null)
    {
        scope.Failed = true; Interlocked.Increment(ref Denied);
        if (stage.Length == 0) return;
        var entry = stage + ":" + (error is Denial denial ? denial.Code : error?.GetType().Name ?? "Denied");
        lock (Gate) { var all = (LastFailure.Length == 0 ? entry : LastFailure + ";" + entry); LastFailure = all.Length > 400 ? all[^400..] : all; }
    }
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static T Copy<T>(T source) where T : class, new()
    {
        if (source.GetType() != typeof(T)) throw Missing();
        var copy = new T();
        foreach (var property in typeof(T).GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0))
        {
            var value = property.GetValue(source);
            if (value is Array array) value = array.Clone();
            if (value is IDictionary<string, string> headers) value = new Dictionary<string, string>(headers);
            property.SetValue(copy, value);
        }
        return copy;
    }
    private static bool BeforeImage(ref ImageProcessingOptions __0, ref Task<Tuple<string, string, DateTimeOffset>> __result, out object? __state)
    {
        __state = null; var scope = Current.Value; if (scope == null || !scope.Constructing) return true;
        try
        {
            if (!scope.Image || scope.Failed || !scope.Constructing || __0.ImageIndex != scope.Index || __0.Image == null || __0.Image.Type != scope.Type) throw Missing();
            var id = __0.Item?.InternalId ?? __0.ItemId; var source = __0.Image.Path;
            if (id <= 0 || (__0.ItemId != 0 && __0.ItemId != id)) throw Missing();
            if (!scope.ImageInput(id, source)) throw Missing();
            var copy = Copy(__0); copy.Image = Copy(__0.Image); __0 = copy;
            bool Stable() => !scope.Failed && (copy.Item?.InternalId ?? copy.ItemId) == id && copy.Image.Path == source && scope.ImageInput(id, source);
            scope.ImageSource(source, Stable);
            __state = new Proof(scope, Stable); Interlocked.Increment(ref Producers); return true;
        }
        catch (Exception error) { Fail(scope, "BeforeImage", error); __result = Task.FromException<Tuple<string, string, DateTimeOffset>>(Missing()); return false; }
    }
    private static void AfterImage(ref Task<Tuple<string, string, DateTimeOffset>> __result, object? __state)
    { if (__state is Proof proof) __result = FinishImage(__result, proof); }
    private static async Task<Tuple<string, string, DateTimeOffset>> FinishImage(Task<Tuple<string, string, DateTimeOffset>> task, Proof proof)
    {
        try
        {
            var result = await task.ConfigureAwait(false); var path = result.Item1;
            if (Complete(proof.Scope, path, proof.Stable)) return result;
            // The registered original itself (no derived output was produced).
            bool OriginalStable() => proof.Stable() && proof.Scope.Direct(path);
            if (!OriginalStable()) throw new Denial("ImageOutput");
            proof.Scope.Add(path, OriginalStable, false); return result;
        }
        catch (Exception error) { Fail(proof.Scope, "FinishImage", error); throw Missing(); }
    }
    // Attests every derived file freshly produced in this request (including a
    // subtitle intermediate used for JSON) and registers the returned output.
    private static bool Complete(Scope scope, string path, Func<bool> stable)
    {
        var store = new PersonalYouTubeAssetAttestations(scope.Directory);
        foreach (var production in scope.Held())
        {
            var source = PersonalYouTubeAssetAttestations.Fingerprint(production.Source);
            if (source == null || source.Value != production.SourceFingerprint) throw new Denial("SourceChanged");
            if (!production.Fresh || !File.Exists(production.Path) || store.Find(production.Path) is { } existing && Valid(scope, existing, production)) continue;
            var info = new FileInfo(production.Path);
            if (info.Length > PersonalYouTubeAssetAttestations.MaxAssetBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw Missing();
            string sha; long length;
            using (var stream = new FileStream(production.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            { length = stream.Length; sha = PersonalYouTubeAssetAttestations.Sha(stream); }
            store.Put(new(production.Path, production.Kind, production.Root, scope.OwnerId, GenerationOf(scope, production.ItemId), production.ItemId,
                length, sha, production.Source, production.SourceFingerprint.Length, production.SourceFingerprint.Ticks, DateTimeOffset.UtcNow));
            Interlocked.Increment(ref Attested);
        }
        var full = Path.GetFullPath(path);
        var input = scope.CandidateInput(full);
        var held = scope.Held().FirstOrDefault(production => string.Equals(production.Path, full, PathComparison));
        if (input == null || held == null) return false;
        if (!stable() || !input()) throw new Denial("OutputStable");
        if (!Valid(scope, store.Find(full), held)) throw new Denial("OutputAttestation");
        bool OutputStable() => stable() && input() && Valid(scope, store.Find(full), held, false);
        scope.Add(full, OutputStable, true);
        return true;
    }
    private static Guid GenerationOf(Scope scope, long itemId)
    {
        if (itemId <= 0) return Guid.Empty;
        try { return new PersonalYouTubeNativeBindings(scope.Directory).Find(itemId.ToString())?.GenerationId ?? Guid.Empty; }
        catch (Exception) { return Guid.Empty; }
    }
    // Binding check; the content itself is also verified on the delivered bytes.
    private static bool Valid(Scope scope, PersonalYouTubeAssetAttestations.Entry? entry, Production production, bool hash = true)
    {
        if (entry == null || entry.Owner != scope.OwnerId || entry.Kind != production.Kind
            || !string.Equals(entry.SourcePath, production.Source, PathComparison)
            || (entry.SourceLength, entry.SourceTicks) != production.SourceFingerprint) return false;
        var info = new FileInfo(entry.Path);
        if (!info.Exists || info.Length != entry.Length || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        if (!hash) return true;
        using var stream = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return PersonalYouTubeAssetAttestations.Sha(stream) == entry.Sha256;
    }
    // Before the native FileExists check: keep only attested cache files of this
    // owner and source; remove anything else so the producer creates it again.
    private static void Prepare(CacheProof proof, string kind)
    {
        var scope = proof.Scope;
        if (scope.HoldsProduction(proof.Expected)) return;
        var gate = PersonalYouTubeAssetAttestations.Production(proof.Expected);
        if (!gate.Wait(PersonalYouTubeTransferLease.MaximumWait, scope.RequestCancelled)) throw new Denial("ProductionLock");
        try
        {
            var fingerprint = PersonalYouTubeAssetAttestations.Fingerprint(proof.Source) ?? throw new Denial("SourceMissing");
            var store = new PersonalYouTubeAssetAttestations(scope.Directory);
            var fresh = true;
            if (File.Exists(proof.Expected))
            {
                var probe = new Production(proof.Expected, kind, proof.Root, proof.Source, scope.ItemId, fingerprint, false, gate);
                if (Valid(scope, store.Find(proof.Expected), probe)) fresh = false;
                else
                {
                    if (!PersonalYouTubeAssetAttestations.Inside(proof.Root, proof.Expected) || (File.GetAttributes(proof.Expected) & FileAttributes.ReparsePoint) != 0) throw Missing();
                    File.Delete(proof.Expected); store.Remove(proof.Expected); Interlocked.Increment(ref Regenerated);
                }
            }
            if (!scope.Candidate(new Production(proof.Expected, kind, proof.Root, proof.Source, scope.ItemId, fingerprint, fresh, gate), proof.Stable)) gate.Release();
        }
        catch (Exception) { gate.Release(); throw; }
    }
    private static void BeforeImageCache(object __instance, string __0, int __1, int __2, int __3, int __4, int __5,
        DateTimeOffset __6, ImageFormat __7, int? __8, string __9, string __10, out object? __state)
    {
        __state = null; var scope = Current.Value;
        if(scope == null || !scope.Constructing) return;
        try
        {
            if(!scope.Image || scope.Failed) throw Missing();
            var input = scope.ImageSourceProof(__0);
            var recipe = __0 + "requestedWidth=" + __1.ToString() + "requestedHeight=" + __2.ToString()
                + "requestedMaxWidth=" + __3.ToString() + "requestedMaxHeight=" + __4.ToString()
                + "quality=" + __5.ToString() + "datemodified=" + __6.UtcDateTime.Ticks.ToString() + "f=" + __7.ToString();
            if(__8.HasValue) recipe += "blur=" + __8.Value.ToString();
            if(!string.IsNullOrEmpty(__9)) recipe += "b=" + __9;
            if(!string.IsNullOrEmpty(__10)) recipe += "fl=" + __10;
            // Audited server provider hashes UTF-16LE, then formats a Guid.
            var name = new Guid(MD5.HashData(Encoding.Unicode.GetBytes(recipe))).ToString() + "." + __7.ToString().ToLowerInvariant();
            var root = (string)ImageCacheRoot!.Invoke(__instance, null)!;
            var expected = Path.GetFullPath(Path.Combine(root, name[..1], name));
            bool Stable() => !scope.Failed && input() && SamePath(root, (string)ImageCacheRoot!.Invoke(__instance, null)!);
            __state = new CacheProof(scope, expected, root, __0, Stable);
        }
        catch(Exception error) { Fail(scope, "BeforeImageCache", error); throw Missing(); }
    }
    private static void AfterImageCache(string __result, object? __state)
    {
        if(__state is not CacheProof proof) return;
        try
        {
            if(!proof.Stable()) throw new Denial("ImageCacheStable");
            if(!SamePath(__result, proof.Expected)) throw new Denial("ImageCacheRecipe");
            Prepare(proof, "image"); Interlocked.Increment(ref ImageRecipes);
        }
        catch(Exception error) { Fail(proof.Scope, "AfterImageCache", error); throw Missing(); }
    }
    private static void BeforeSubtitleCache(object __instance, string __0, MediaProtocol __1, int __2, string __3, long __4, long __5, bool __6, out object? __state)
    {
        __state = null; var scope = Current.Value;
        if(scope == null || !scope.Constructing) return;
        try
        {
            if(scope.Image || scope.Failed || __1 != MediaProtocol.File) throw new Denial("SubtitleCacheScope");
            var json = string.Equals(__3, ".json", StringComparison.Ordinal);
            if(!json && __2 != scope.Index || json && __2 != 0) throw new Denial("SubtitleCacheIndex");
            Func<bool> input;
            try { input = scope.SubtitleSourceProof(__0, json); } catch (ResourceNotFoundException) { throw new Denial("SubtitleCacheSource"); }
            // Same recipe as the native method, computed from verified inputs.
            var options = SubtitleOptions!.Invoke(SubtitleOptionsManager!.GetValue(__instance), null)!;
            var serializer = SubtitleJson!.GetValue(__instance)!;
            var serialize = serializer.GetType().GetMethod("SerializeToString", new[] { typeof(object) })!;
            var content = (string)serialize.Invoke(serializer, new[] { options.GetType().GetProperty("SubtitleOptionsContent")!.GetValue(options) })!;
            var appearance = (string)serialize.Invoke(serializer, new[] { options.GetType().GetProperty("SubtitleOptionsAppearance")!.GetValue(options) })!;
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var name = new Guid(MD5.HashData(Encoding.Unicode.GetBytes(__0 + content + appearance))).ToString("N")
                + "_" + File.GetLastWriteTimeUtc(__0).Ticks.ToString(culture) + "_" + __2.ToString(culture)
                + "_" + __4.ToString(culture) + "_" + __5.ToString(culture) + "_" + __6 + __3;
            var root = (string)SubtitleCacheRoot!.Invoke(__instance, null)!;
            var expected = Path.GetFullPath(Path.Combine(root, name[..1], name));
            bool Stable() => !scope.Failed && input() && SamePath(root, (string)SubtitleCacheRoot!.Invoke(__instance, null)!);
            __state = new CacheProof(scope, expected, root, __0, Stable);
        }
        catch(Exception error) { Fail(scope, "BeforeSubtitleCache", error); throw Missing(); }
    }
    private static void AfterSubtitleCache(string __result, object? __state)
    {
        if(__state is not CacheProof proof) return;
        try
        {
            if(!proof.Stable()) throw new Denial("SubtitleCacheStable");
            if(!SamePath(__result, proof.Expected)) throw new Denial("SubtitleCacheRecipe");
            Prepare(proof, "subtitle"); Interlocked.Increment(ref SubtitleRecipes);
        }
        catch(Exception error) { Fail(proof.Scope, "AfterSubtitleCache", error); throw Missing(); }
    }
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), PathComparison);
    private static bool BeforeSubtitle(string __0, ref IDictionary<string, string> __3, ref MediaStream __4, ref bool __9, ref object __result, out object? __state)
    {
        __state = null; var scope = Current.Value; if (scope == null || !scope.Constructing) return true;
        try
        {
            if (scope.Image || scope.Failed || !scope.Constructing || __4.Index != scope.Index || __4.Type != MediaStreamType.Subtitle) throw Missing();
            var source = __4.Path ?? "";
            if (!scope.SubtitleInput(__0, source)) throw Missing();
            __4 = Copy(__4); var stream = __4; if (__3 != null) __3 = new Dictionary<string, string>(__3);
            // A chunked response streams a temp file before it is complete and
            // cannot be attested; private requests use the completed output.
            __9 = false;
            bool Stable() => !scope.Failed && (stream.Path ?? "") == source && stream.Index == scope.Index && scope.SubtitleInput(__0, source);
            scope.SubtitleSource(stream.IsExternal ? source : __0, Stable);
            __state = new Proof(scope, Stable); Interlocked.Increment(ref Producers); return true;
        }
        catch (Exception error) { Fail(scope, "BeforeSubtitle", error); __result = JobFault!.Invoke(null, new object[] { Missing() })!; return false; }
    }
    private static void AfterSubtitle(ref object __result, object? __state)
    { if (__state is Proof proof) __result = JobFinish!.Invoke(null, new object[] { __result, proof })!; }
    private static async Task<T> FinishSubtitle<T>(Task<T> task, Proof proof) where T : class
    {
        T? result = null;
        try
        {
            result = await task.ConfigureAwait(false);
            if (!proof.Stable()) throw new Denial("SubtitleStable");
            if ((bool)JobChunked!.GetValue(result)!) throw new Denial("SubtitleChunked");
            var path = (string)JobOutput!.GetValue(result)!;
            if (!Complete(proof.Scope, path, proof.Stable))
            {
                // Unconverted external sidecar: the registered original itself.
                bool OriginalStable() => proof.Stable() && proof.Scope.Direct(path);
                if (!OriginalStable()) throw new Denial("SubtitleOutput");
                proof.Scope.Add(path, OriginalStable, false);
            }
            return result;
        }
        catch (Exception error) { (result as IDisposable)?.Dispose(); Fail(proof.Scope, "FinishSubtitle", error); throw Missing(); }
    }
    // Opens the file once, verifies the bytes that will be sent (attested derived
    // output, or the original still present at its registered path) and serves
    // them from memory, rechecking access while the response body is written.
    internal static async Task<StreamHandler> OpenVerified(Scope scope, string path, long offset, long length, Func<bool> allowed, CancellationToken token)
    {
        if (!allowed() || !scope.AllowedPath(path)) throw Missing();
        var full = Path.GetFullPath(path);
        byte[] bytes;
        using (var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (file.Length > PersonalYouTubeAssetAttestations.MaxAssetBytes) throw Missing();
            bytes = new byte[file.Length]; var read = 0;
            while (read < bytes.Length)
            {
                var count = await file.ReadAsync(bytes.AsMemory(read), token).ConfigureAwait(false);
                if (count == 0) throw Missing();
                read += count;
            }
            if (await file.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0) throw Missing();
        }
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        if (scope.IsDerived(full))
        {
            var entry = new PersonalYouTubeAssetAttestations(scope.Directory).Find(full);
            var source = entry == null ? null : PersonalYouTubeAssetAttestations.Fingerprint(entry.SourcePath);
            if (entry == null || entry.Owner != scope.OwnerId || entry.Length != bytes.Length || entry.Sha256 != digest
                || source == null || source.Value != (entry.SourceLength, entry.SourceTicks)) throw Missing();
        }
        else
        {
            // Original: what is at the registered path now must be what we send.
            using var again = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (again.Length != bytes.Length || PersonalYouTubeAssetAttestations.Sha(again) != digest) throw Missing();
        }
        if (!allowed() || !scope.AllowedPath(full)) throw Missing();
        Interlocked.Increment(ref VerifiedReads);
        if (offset < 0 || offset > bytes.Length) throw Missing();
        var size = length > 0 ? Math.Min(length, bytes.Length - offset) : bytes.Length - offset;
        return new StreamHandler
        {
            Stream = new GuardedStream(new MemoryStream(bytes, (int)offset, (int)size, false), () => allowed() && scope.AllowedPath(full)),
            Length = size, TotalLength = bytes.Length
        };
    }
    // Rechecks authorization before every read of the response body, so a
    // revoked profile, token or account stops a transfer that already started.
    internal sealed class GuardedStream : Stream
    {
        private readonly Stream _inner; private readonly Func<bool> _allowed;
        internal GuardedStream(Stream inner, Func<bool> allowed) { _inner = inner; _allowed = allowed; }
        private void Check() { if (!_allowed()) { Interlocked.Increment(ref Revoked); throw new IOException("Private asset access revoked."); } }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) { Check(); return _inner.Read(buffer, offset, Math.Min(count, 65536)); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { Check(); return await _inner.ReadAsync(buffer[..Math.Min(buffer.Length, 65536)], cancellationToken).ConfigureAwait(false); }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
