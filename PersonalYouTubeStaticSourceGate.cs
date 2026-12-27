using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

// Audited local static video factory only. Dynamic/live factories require
// separate provenance; no universal source/transport guarantee.
internal static partial class PersonalYouTubeStaticSourceGate
{
    private const string Owner = "emby.youtubeplugin.personal-static-source";
    internal interface IFileSnapshot : IDisposable
    {
        string NativePath { get; }
        long Length { get; }
        Guid CacheKey { get; }
        bool MetadataCurrent();
        Task<StreamHandler> Open(long offset, long count, CancellationToken cancel);
    }
    internal sealed class Scope
    {
        internal readonly IRequest Request;
        internal readonly Func<string, bool> AllowedPath;
        // Optional verified reader (private assets): serves checked bytes instead of the native file reader.
        internal readonly Func<string, long, long, CancellationToken, Task<StreamHandler>>? VerifiedReader;
        internal readonly Func<string, IFileSnapshot>? ResolveFile;
        internal readonly Dictionary<string, IFileSnapshot> Files = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        internal readonly object FileGate = new();
        internal bool Released;
        internal bool MetadataOnly;
        internal bool HasVerifiedBytes => VerifiedReader != null || ResolveFile != null;
        internal volatile bool Constructing = true, Failed;
        internal Scope(IRequest request, Func<string, bool> allowed, Func<string, long, long, CancellationToken, Task<StreamHandler>>? reader,
            Func<string, IFileSnapshot>? resolve)
        { Request = request; AllowedPath = allowed; VerifiedReader = reader; ResolveFile = resolve; }
    }
    private sealed class Proof
    {
        internal readonly Scope Scope;
        internal readonly StaticFileResultOptions Options;
        internal readonly string Path;
        internal StaticFileResultOptions? ReaderOptions;
        internal Func<long, long, CancellationToken, Task<StreamHandler>>? Reader, BoundFactory;
        internal Stream? OpenedStream;
        internal IFileSnapshot? Snapshot;
        internal string? OriginalRange;
        internal bool RangeRewritten;
        internal volatile bool Registered;
        internal Proof(Scope scope, StaticFileResultOptions options, string path) { Scope = scope; Options = options; Path = path; }
    }
    private static readonly ConditionalWeakTable<IRequest, Scope> Requests = new();
    private static readonly ConditionalWeakTable<StaticFileResultOptions, Proof> Options = new();
    private static readonly ConditionalWeakTable<object, Proof> Results = new();
    private static readonly object Gate = new();
    private static Func<bool>? Verify;
    private static bool Installed;
    private static string Error = "NotInitialized";
    private static string LastFailure = "";
    private static long Factories, Reads, IoCalls, Denied;
    internal sealed record State(bool Installed, string Error, long Factories, long Reads, long IoCalls, long Denied, string LastFailure);
    internal static State Snapshot()
    {
        lock (Gate)
        {
            bool valid;
            try { valid = Installed && Verify?.Invoke() == true; } catch (Exception) { valid = false; }
            return new(valid, valid ? "" : Installed ? "PatchLost" : Error, Interlocked.Read(ref Factories), Interlocked.Read(ref Reads), Interlocked.Read(ref IoCalls), Interlocked.Read(ref Denied), Volatile.Read(ref LastFailure));
        }
    }
    private static string Hash(MethodInfo method) => PersonalYouTubeNativeContractHash.Canonical(method);
    internal static State Install(IHttpResultFactory factory)
    {
        lock (Gate)
        {
            if (Installed) return Snapshot();
            try
            {
                var type = factory.GetType();
                var file = type.GetMethod("GetStaticFileResult", new[] { typeof(IRequest), typeof(StaticFileResultOptions) })!;
                var core = type.GetMethod("GetStaticResult", new[] { typeof(IRequest), typeof(StaticResultOptions) })!;
                if (type.FullName != "Emby.Server.Implementations.HttpServer.HttpResultFactory"
                    || file.ReturnType != typeof(Task<object>) || core.ReturnType != typeof(Task<object>)
                    || Hash(file) != "2F31DF16E9D4669F8D95C3945A1D88A705DF182AF7635397030FD0D061C8A782"
                    || Hash(core) != "4C716F3B7CB1817B7B1B25FD24854AF16614FA227E09B1DA38D5F22A545ACB11") throw new InvalidOperationException();
                var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
                var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
                var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var harmony = Activator.CreateInstance(harmonyType, Owner)!;
                object Patch(string name)
                {
                    var result = Activator.CreateInstance(methodType, typeof(PersonalYouTubeStaticSourceGate).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!)!;
                    methodType.GetField("priority")!.SetValue(result, 800); return result;
                }
                var patch = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
                patch.Invoke(harmony, new object?[] { file, Patch(nameof(BeforeFile)), Patch(nameof(AfterFactory)), null, Patch(nameof(FactoryFailed)) });
                patch.Invoke(harmony, new object?[] { core, Patch(nameof(BeforeCore)), Patch(nameof(AfterFactory)), null, Patch(nameof(FactoryFailed)) });
                bool Has(MethodInfo original, string field, string name)
                {
                    var info = harmonyType.GetMethod("GetPatchInfo", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, new object[] { original });
                    var entries = info?.GetType().GetField(field)!.GetValue(info) as System.Collections.IEnumerable;
                    return entries != null && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                        && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry)
                            == typeof(PersonalYouTubeStaticSourceGate).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
                }
                Verify = () => Has(file, "Prefixes", nameof(BeforeFile)) && Has(core, "Prefixes", nameof(BeforeCore))
                    && new[] { file, core }.All(method => Has(method, "Postfixes", nameof(AfterFactory)) && Has(method, "Finalizers", nameof(FactoryFailed)));
                if (!Verify()) throw new InvalidOperationException();
                Installed = true; Error = "";
            }
            catch (Exception) { Installed = false; Error = "UnverifiedStaticFactoryContract"; }
            return Snapshot();
        }
    }
    internal static Scope Begin(IRequest request, Func<string, bool> allowed, Func<string, long, long, CancellationToken, Task<StreamHandler>>? reader = null,
        Func<string, IFileSnapshot>? resolve = null)
    {
        if (!Snapshot().Installed) throw Missing();
        var scope = new Scope(request, allowed, reader, resolve);
        if (!ReferenceEquals(Requests.GetValue(request, _ => scope), scope)) throw Missing();
        return scope;
    }
    private static void ReleaseFiles(Scope scope)
    {
        IFileSnapshot[] held;
        lock (scope.FileGate)
        {
            if (scope.Released) return;
            scope.Released = true;
            held = scope.Files.Values.ToArray();
            scope.Files.Clear();
        }
        foreach (var file in held) file.Dispose();
    }
    private static IFileSnapshot ResolveSnapshot(Scope scope, string path)
    {
        var cancel = scope.Request.CancellationToken;
        using (PersonalYouTubeTransferLease.EnterMonitor(scope.FileGate, cancel))
        {
            if (scope.Released || scope.Failed) throw Missing();
            if (scope.Files.TryGetValue(path, out var current)) return current;
        }
        // Do not hold an admission lock during a full-file freeze. A losing
        // factory disposes its own snapshot, even if the request has ended.
        var created = scope.ResolveFile!(path);
        bool retained = false;
        try
        {
            using var guard = PersonalYouTubeTransferLease.EnterMonitor(scope.FileGate, cancel);
            if (scope.Released || scope.Failed) throw Missing();
            if (scope.Files.TryGetValue(path, out var current)) return current;
            scope.Files.Add(path, created);
            retained = true;
            return created;
        }
        finally { if (!retained) created.Dispose(); }
    }
    internal static void End(Scope? scope)
    {
        if (scope == null) return;
        scope.Constructing = false;
        if (scope.Failed || scope.MetadataOnly || scope.Request.Verb.Equals("HEAD", StringComparison.OrdinalIgnoreCase)) ReleaseFiles(scope);
    }
    internal static void Abort(Scope? scope) { if (scope != null) { scope.Failed = true; scope.Constructing = false; ReleaseFiles(scope); } }
    internal static void Discard(object? result)
    {
        if (result != null && Results.TryGetValue(result, out var proof)) ReleaseFiles(proof.Scope);
    }
    internal static Task CompleteWriter(Task task, object result)
        => Results.TryGetValue(result, out var proof) && proof.Scope.ResolveFile != null ? FinishWriter(task, proof.Scope) : task;
    private static async Task FinishWriter(Task task, Scope scope)
    {
        try { await task.ConfigureAwait(false); }
        finally { ReleaseFiles(scope); }
    }
    private static ResourceNotFoundException Missing() => new("Item not found.");
    private static bool Stable(Proof proof) => !proof.Scope.Failed
        && string.Equals(System.IO.Path.GetFullPath(proof.Options.Path), proof.Path, StringComparison.OrdinalIgnoreCase)
        && (proof.ReaderOptions == null || string.Equals(System.IO.Path.GetFullPath(proof.ReaderOptions.Path), proof.Path, StringComparison.OrdinalIgnoreCase))
        && (proof.Reader == null || ReferenceEquals(proof.Options.ContentFactory, proof.BoundFactory))
        && (proof.Snapshot?.MetadataCurrent() ?? proof.Scope.AllowedPath(proof.Path));
    private static void Fail(Scope scope, object? result = null)
    {
        scope.Failed = true; Interlocked.Increment(ref Denied);
        ReleaseFiles(scope);
        PersonalYouTubeItemListGate.DiscardPrivateResult(result, scope.Request.Response);
    }
    private static StaticFileResultOptions Copy(StaticFileResultOptions source)
    {
        if (source.GetType() != typeof(StaticFileResultOptions)) throw Missing();
        var target = new StaticFileResultOptions();
        foreach (var property in typeof(StaticFileResultOptions).GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0))
        {
            var value = property.GetValue(source);
            if (value is IDictionary<string, string> headers) value = new Dictionary<string, string>(headers);
            property.SetValue(target, value);
        }
        return target;
    }
    private static bool BeforeFile(IRequest __0, ref StaticFileResultOptions __1, ref Task<object> __result, out object? __state)
    {
        __state = null;
        if (!Requests.TryGetValue(__0, out var scope)) return true;
        var stage = "FileScope";
        try
        {
            if (!scope.Constructing || scope.Failed || __1.ContentFactory != null) throw Missing();
            stage = "FilePath"; var path = System.IO.Path.GetFullPath(__1.Path);
            stage = "FilePermission";
            if (!scope.AllowedPath(path)) throw Missing();
            stage = "FileCopy"; var copy = Copy(__1); copy.Path = path;
            IFileSnapshot? snapshot = null;
            if (scope.ResolveFile != null)
            {
                stage = "FileFreeze";
                snapshot = ResolveSnapshot(scope, path);
                if (!snapshot.MetadataCurrent()) throw Missing();
                copy.Path = snapshot.NativePath; copy.CacheKey = snapshot.CacheKey;
                copy.ContentLength = snapshot.Length; copy.DateLastModified = DateTimeOffset.UtcNow;
                var complete = copy.OnComplete; var error = copy.OnError;
                copy.OnComplete = () => { try { complete?.Invoke(); } finally { snapshot.Dispose(); } };
                copy.OnError = () => { try { error?.Invoke(); } finally { snapshot.Dispose(); } };
                path = System.IO.Path.GetFullPath(copy.Path);
            }
            var proof = new Proof(scope, copy, path) { Snapshot = snapshot }; Options.Add(copy, proof);
            __1 = copy; __state = proof; Interlocked.Increment(ref Factories); return true;
        }
        catch (Exception error) { Volatile.Write(ref LastFailure, stage + ":" + error.GetType().Name); Fail(scope); __result = Task.FromException<object>(Missing()); return false; }
    }
    private static bool BeforeCore(object __instance, IRequest __0, StaticResultOptions __1, ref Task<object> __result, out object? __state)
    {
        __state = null;
        if (!Requests.TryGetValue(__0, out var scope)) return true;
        var stage = "CoreScope";
        try
        {
            if (!scope.Constructing || __1 is not StaticFileResultOptions file || !Options.TryGetValue(file, out var proof)
                || !ReferenceEquals(proof.Scope, scope) || proof.Reader != null || !Stable(proof)) throw Missing();
            stage = "CoreDelegate";
            var original = file.ContentFactory ?? throw Missing();
            var target = original.Target ?? throw Missing(); var type = target.GetType();
            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var captured = fields.Single(field => field.Name == "options" && field.FieldType == typeof(StaticFileResultOptions));
            var instance = fields.Single(field => field.Name == "<>4__this" && field.FieldType == __instance.GetType());
            if (type.FullName != "Emby.Server.Implementations.HttpServer.HttpResultFactory+<>c__DisplayClass30_0"
                || fields.Length != 2 || !ReferenceEquals(captured.GetValue(target), file) || !ReferenceEquals(instance.GetValue(target), __instance)
                || Hash(original.Method) != "6EF1D70DA9C84A39140CC50C0166C4A8A9670A07ED10ECB324632061E649FC1B") throw Missing();
            stage = "CoreReaderCopy";
            var readerOptions = Copy(file); readerOptions.Path = proof.Path; readerOptions.ContentFactory = null;
            var readerTarget = Activator.CreateInstance(type, true)!;
            stage = "CoreReaderFields";
            captured.SetValue(readerTarget, readerOptions); instance.SetValue(readerTarget, __instance);
            proof.ReaderOptions = readerOptions;
            stage = "CoreReaderDelegate";
            proof.Reader = (Func<long, long, CancellationToken, Task<StreamHandler>>)Delegate.CreateDelegate(typeof(Func<long, long, CancellationToken, Task<StreamHandler>>), readerTarget, original.Method);
            proof.BoundFactory = (offset, count, token) => Read(proof, offset, count, token);
            file.ContentFactory = proof.BoundFactory;
            __state = proof;
            NormalizeFrozenRange(proof);
            return true;
        }
        catch (Exception error) { Volatile.Write(ref LastFailure, stage + ":" + error.GetType().Name); Fail(scope); __result = Task.FromException<object>(Missing()); return false; }
    }
    private static async Task<StreamHandler> Read(Proof proof, long offset, long count, CancellationToken token)
    {
        Interlocked.Increment(ref Reads);
        StreamHandler? opened = null;
        try
        {
            if ((!proof.Scope.Constructing && !proof.Registered) || !Stable(proof)) throw Missing();
            Interlocked.Increment(ref IoCalls);
            opened = proof.Snapshot != null ? await proof.Snapshot.Open(offset, count, token).ConfigureAwait(false) : proof.Scope.VerifiedReader != null
                ? await proof.Scope.VerifiedReader(proof.Path, offset, count, token).ConfigureAwait(false)
                : await proof.Reader!(offset, count, token).ConfigureAwait(false);
            if (!Stable(proof)) throw Missing();
            if (proof.Scope.Constructing) proof.OpenedStream = opened.Stream;
            return opened;
        }
        catch (Exception) { opened?.Dispose(); Fail(proof.Scope); throw Missing(); }
    }
    private static void AfterFactory(ref Task<object> __result, object? __state)
    {
        if (__state is Proof proof) __result = Finish(__result, proof);
    }
    private static async Task<object> Finish(Task<object> task, Proof proof)
    {
        object? result = null;
        try
        {
            result = await task.ConfigureAwait(false);
            if (!Stable(proof)) throw Missing();
            if (result.GetType().FullName == "Emby.Server.Implementations.HttpServer.FileWriter")
            {
                var factory = result.GetType().GetProperty("ContentFactory")!.GetValue(result);
                if (!ReferenceEquals(factory, proof.BoundFactory)) throw Missing();
                if (proof.Scope.HasVerifiedBytes)
                {
                    // Native known-length files can use IResponse.TransmitFile
                    // and bypass both ContentFactory and its completion path.
                    // Private data must pass the revocable, verified reader.
                    var transfer = result.GetType().GetField("_useFileTransfer", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (transfer?.FieldType != typeof(bool)) throw Missing();
                    transfer.SetValue(result, false);
                    if (transfer.GetValue(result) is not false) throw Missing();
                }
            }
            else if (result.GetType().FullName == "Emby.Server.Implementations.HttpServer.StreamWriter"
                && proof.Scope.HasVerifiedBytes && proof.OpenedStream != null
                && result.GetType().GetField("SourceStream", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(result) is StreamHandler handler
                && ReferenceEquals(handler.Stream, proof.OpenedStream)) { }
            else if (result.GetType().FullName != "Emby.Server.Implementations.Services.EmptyHttpResult"
                || result is not IHttpResult http || http.StatusCode != System.Net.HttpStatusCode.NotModified) throw Missing();
            if (result is IHttpResult response && response.StatusCode == System.Net.HttpStatusCode.NotModified) proof.Scope.MetadataOnly = true;
            if (!ReferenceEquals(Results.GetValue(result, _ => proof), proof)) throw Missing();
            return result;
        }
        catch (Exception) { Fail(proof.Scope, result); throw Missing(); }
        finally { RestoreRange(proof); }
    }
    internal static Func<bool> ProtectResult(Scope scope, object result)
    {
        if (!Results.TryGetValue(result, out var proof) || !ReferenceEquals(proof.Scope, scope) || !Stable(proof))
        { Fail(scope, result); throw Missing(); }
        proof.Registered = true;
        return () => Stable(proof) && (result.GetType().FullName != "Emby.Server.Implementations.HttpServer.FileWriter"
            || ReferenceEquals(result.GetType().GetProperty("ContentFactory")!.GetValue(result), proof.BoundFactory)
                && (!scope.HasVerifiedBytes || result.GetType().GetField("_useFileTransfer", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(result) is false))
            && (result.GetType().FullName != "Emby.Server.Implementations.HttpServer.StreamWriter"
                || proof.OpenedStream != null && result.GetType().GetField("SourceStream", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(result) is StreamHandler handler
                    && ReferenceEquals(handler.Stream, proof.OpenedStream));
    }
    private static Exception? FactoryFailed(Exception? __exception, object? __state)
    {
        if (__exception == null || __state is not Proof proof) return __exception;
        RestoreRange(proof);
        Fail(proof.Scope); return Missing();
    }
}
