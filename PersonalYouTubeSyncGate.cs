using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeSyncGate
{
    private const string Owner = "emby.youtubeplugin.personal-sync";
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly object Gate = new();
    private static readonly AsyncLocal<int> Internal = new();
    private static readonly AsyncLocal<RequestContext?> RequestScope = new();
    private static readonly AsyncLocal<Work?> WorkScope = new();
    private static readonly AsyncLocal<int> SuppressNativeCleanup = new();
    private static readonly ConcurrentDictionary<long, Work> Workers = new();
    private static readonly List<(MethodInfo Method, string? Before, string? After, string? Finally)> Hooks = new();
    private static ILibraryManager? _library;
    private static IUserManager? _users;
    private static IAuthorizationContext? _authorization;
    private static IHttpResultFactory? _results;
    private static PersonalYouTubeNativeAccess? _access;
    private static PersonalYouTubeNativeBindings? _bindings;
    private static PersonalYouTubeSourceAttestations? _originals;
    private static PersonalYouTubeSyncLedger? _ledger;
    private static Type? _harmony;
    private static Assembly? _assembly;
    private static string? _directory;
    private static bool _installed;
    private static string _error = "NotInitialized", _sweepError = "";
    private static string _verificationFailure = "";
    private static long _checked, _denied, _prepared, _attested, _cancelled, _purged;
    private static long _nativeWrites, _bypassedWrites;
    private static long _encoderSources;
    private static long _recoveredInterrupted;
    private static string _lastWriteStatus = "";
    private static Timer? _timer;
    private static int _sweeping;
    internal sealed record State(bool Installed, string Error, long Checked, long Denied,
        long Prepared, long Attested, long Cancelled, long Purged, int ActiveWorkers, string SweepError,
        long NativeWrites, long BypassedWrites, string LastWriteStatus, long FrozenEncoderSources, long RecoveredInterrupted,
        long ReadyNotificationsChecked, long ReadyNotificationsAllowed, string LastReadyNotificationFailure);
    internal static State Snapshot()
    {
        bool verified;
        lock (Gate) { try { verified = _installed && VerifyHooks(); } catch { verified = false; } }
        return new(verified, verified ? "" : _installed ? "PatchLost:" + Volatile.Read(ref _verificationFailure) : _error,
            Interlocked.Read(ref _checked), Interlocked.Read(ref _denied), Interlocked.Read(ref _prepared),
            Interlocked.Read(ref _attested), Interlocked.Read(ref _cancelled), Interlocked.Read(ref _purged), Workers.Count, Volatile.Read(ref _sweepError),
            Interlocked.Read(ref _nativeWrites), Interlocked.Read(ref _bypassedWrites), Volatile.Read(ref _lastWriteStatus), Interlocked.Read(ref _encoderSources), Interlocked.Read(ref _recoveredInterrupted),
            Interlocked.Read(ref _readyChecks), Interlocked.Read(ref _readyAllowed), Volatile.Read(ref _readyFailure));
    }
    internal static bool Installed() => Snapshot().Installed;
    private static ResourceNotFoundException Missing() => new("Sync item not found.");
    private static object? Get(object? value, string name) => value?.GetType().GetProperty(name, All)?.GetValue(value);
    private static void Set(object value, string name, object? content) => value.GetType().GetProperty(name, All)!.SetValue(value, content);
    private static long Number(object? value) => value switch { long n => n, int n => n,
        string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n, _ => 0 };
    private static Type NativeType(string name) => _assembly!.GetType(name, true)!;
    private static object Manager => NativeType("Emby.Server.Sync.SyncManager").GetField("Current", All)!.GetValue(null) ?? throw Missing();
    private static MethodInfo NativeMethod(string type, string name, params string[] parameters) => NativeType(type).GetMethods(All)
        .Single(method => method.Name == name && method.GetParameters().Select(parameter => parameter.Name).SequenceEqual(parameters));
    private static T Bypass<T>(Func<T> action) { Internal.Value++; try { return action(); } finally { Internal.Value--; } }
    private static object? Invoke(string method, object argument)
    {
        var manager = Manager;
        var repository = manager.GetType().GetField("SyncRepository", All)!.GetValue(manager)!;
        // Plain repository rows, before SyncManager.FillMetadata traverses a
        // source or produces a DTO for the requesting client.
        return Bypass(() => repository.GetType().GetMethod(method, new[] { argument.GetType(), typeof(CancellationToken) })!
            .Invoke(repository, new[] { argument, CancellationToken.None }));
    }
    private static object? Job(long id) => Invoke("GetJob", id);
    private static object? JobItem(long id) => Invoke("GetJobItem", id);
    private static object[] Items(object? result) => (Get(result, "Items") as Array)?.Cast<object>().ToArray() ?? Array.Empty<object>();
    private static IEnumerable<string> References(object? value) => value switch
    {
        null => Array.Empty<string>(), string text => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        long n => n > 0 ? new[] { n.ToString(CultureInfo.InvariantCulture) } : Array.Empty<string>(),
        string[] strings => strings, long[] numbers => numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)), _ => Array.Empty<string>()
    };
    private static IEnumerable<string> JobReferences(object job) => new[] { "ItemId", "ParentId", "RequestedItemIds" }
        .SelectMany(field => References(Get(job, field)));
    private static bool Private(string reference)
    {
        var binding = _bindings!.Find(reference.Replace("-", ""));
        return binding != null || _access!.DecideReference(reference, null) != Access.Unknown;
    }
    private static bool ReferenceAllowed(string reference, User? user)
    {
        var decision = _access!.DecideReference(reference, user);
        return decision == Access.Unknown || decision == Access.Allowed && user != null;
    }
    private static bool JobAllowed(object job, User? requestUser, bool background = false)
    {
        var user = _users!.GetUserById(Number(Get(job, "UserId")));
        if (user == null || user.Policy.IsDisabled || !background && requestUser?.Id != user.Id) return false;
        if (!JobReferences(job).All(reference => ReferenceAllowed(reference, user))) return false;
        var id = Number(Get(job, "Id"));
        var items = id <= 0 ? Array.Empty<object>() : RawJobItems(id);
        if (!items.All(item => ReferenceAllowed(Number(Get(item, "ItemId")).ToString(CultureInfo.InvariantCulture), user))) return false;
        return !JobReferences(job).Any(Private) && !items.Any(item => Private(Number(Get(item, "ItemId")).ToString(CultureInfo.InvariantCulture)))
            || PrivateTargetAllowed(Get(job, "TargetId") as string, user);
    }
    private static object[] RawJobItems(long jobId)
    {
        var query = Activator.CreateInstance(NativeType("Emby.Server.Sync.Model.SyncJobItemQuery"))!;
        Set(query, "JobId", jobId); Set(query, "AddMetadata", false); Set(query, "EnableTotalRecordCount", false);
        var manager = Manager; var repository = manager.GetType().GetField("SyncRepository", All)!.GetValue(manager)!;
        return Items(Bypass(() => repository.GetType().GetMethod("GetJobItems", new[] { query.GetType(), typeof(CancellationToken) })!
            .Invoke(repository, new[] { query, CancellationToken.None })));
    }
    private static bool IdentityAllowed(PersonalYouTubeSyncLedger.Identity identity, User? requester = null)
    {
        var user = _users!.GetUserById(identity.Owner);
        if (user == null || requester != null && requester.Id != identity.Owner || user.Policy.IsDisabled
            || !PrivateTargetAllowed(identity.Target, user)) return false;
        var binding = _bindings!.Find(identity.SourceId.ToString(CultureInfo.InvariantCulture));
        var source = _library!.GetItemById(identity.SourceId);
        var proof = _originals!.Find(identity.SourceId);
        return binding != null && source != null && source.Id == identity.SourceGuid && proof != null
            && binding.OwnerUserId == identity.Owner && binding.CollectionId == identity.Collection && binding.GenerationId == identity.Generation
            && proof.Owner == identity.Owner && proof.Collection == identity.Collection && proof.Generation == identity.Generation
            && proof.SourceGuid == identity.SourceGuid && proof.Sha256 == identity.SourceSha256 && proof.Length == identity.SourceLength
            && Path.GetFullPath(source.Path) == identity.SourcePath && proof.Path == identity.SourcePath
            && _access!.DecideItem(source, user) == Access.Allowed;
    }
    internal static void Install(ILibraryManager library, IAuthorizationContext authorization, string directory, IHttpResultFactory results)
    {
        lock (Gate)
        {
            if (_installed) return;
            try
            {
                _library = library; _authorization = authorization; _directory = directory; _results = results;
                _users = Plugin.ResolveService<IUserManager>() ?? throw new InvalidOperationException();
                _access = new(directory, library); _bindings = new(directory); _originals = new(directory);
                var paths = Plugin.ResolveService<MediaBrowser.Common.Configuration.IApplicationPaths>() ?? throw new InvalidOperationException();
                _ledger = new(directory, Path.Combine(paths.ProgramDataPath, "sync"));
                _assembly = AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == "Emby.Server.Sync");
                // Entire native Sync assembly, including async state machines,
                // repository SQL, expansion, providers and service handlers.
                using (var input = File.OpenRead(_assembly.Location))
                using (var sha = SHA256.Create())
                {
                    var hash = Convert.ToHexString(sha.ComputeHash(input));
                    // Linux 4.10.3.0 adds AssertCanManageUser to GetSyncJobs
                    // and GetSyncTargets. Retain the whole-file pin for each build.
                    if (hash is not ("8656B3BA3F1003303BF1A9DAB71227785CC235E5D4A6FD768EF8EB9161AD8E8D"
                        or "9868510824784509FCE4DA2E8061C00F39AB8E4C0C0A5EA35330ED1A284B79BA")
                        && !(OperatingSystem.IsLinux() && hash is
                            "0897503C8F4C670D2369E666850B82382AB2F7B77C6B38DD1D314CA40F3E5D30"
                            or "5261E7FAAFC3711FA2496FD58C74E8F4ECC0878CEB3BA59D9C7DB209C5BA26A9"))
                        throw new InvalidDataException("Unsupported native Sync assembly.");
                }
                var harmonyAssembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
                _harmony = harmonyAssembly.GetType("HarmonyLib.Harmony", true)!;
                var methodType = harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var instance = Activator.CreateInstance(_harmony, Owner)!;
                object? Callback(string? name)
                {
                    if (name == null) return null;
                    var callback = Activator.CreateInstance(methodType, typeof(PersonalYouTubeSyncGate).GetMethod(name, All)!)!;
                    methodType.GetField("priority")!.SetValue(callback, 800); return callback;
                }
                void Hook(MethodInfo method, string? before, string? after = null, string? finalizer = null)
                {
                    _harmony!.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                        .Invoke(instance, new[] { method, Callback(before), Callback(after), null, Callback(finalizer) });
                    Hooks.Add((method, before, after, finalizer));
                }
                var repository = NativeType("Emby.Server.Sync.SyncRepository");
                Hook(NativeType("Emby.Server.Sync.MediaSync").GetMethods(All).Single(m => m.Name == "SendFile"), nameof(BeforeServerExport));
                Hook(NativeType("Emby.Server.Sync.MediaSync").GetMethods(All).Single(m => m.Name == "TryDeleteFile"), nameof(BeforeServerExportDelete));
                Hook(repository.GetMethods(All).Single(m => m.Name == "GetJobs"), nameof(BeforeJobList));
                Hook(repository.GetMethods(All).Single(m => m.Name == "GetJobItems"), nameof(BeforeItemList));
                // The frozen assembly has exactly two callers of the private
                // generic reader: GetJobItems (above) and GetJobItemIds. Patch
                // those concrete boundaries; shared generic-body detours can
                // bypass callbacks or shift arguments on supported .NET 8.
                Hook(repository.GetMethods(All).Single(m => m.Name == "GetJobItemIds"), nameof(BeforeCoreItemList));
                Hook(repository.GetMethods(All).Single(m => m.Name == "Save"), nameof(BeforeSaveJob));
                Hook(repository.GetMethods(All).Single(m => m.Name == "Create"), nameof(BeforeSaveItem));
                Hook(repository.GetMethods(All).Single(m => m.Name == "Update"), nameof(BeforeSaveItem));
                Hook(repository.GetMethods(All).Single(m => m.Name == "InsertOrUpdate"), nameof(BeforeSaveItem));
                var processor = NativeType("Emby.Server.Sync.SyncJobProcessor");
                Hook(processor.GetMethods(All).Single(m => m.Name == "GetItemIdsForSync" && m.GetParameters().Length == 11), null, nameof(AfterExpansion));
                Hook(processor.GetMethods(All).Single(m => m.Name == "ProcessJobItem"), nameof(BeforeProcess), nameof(AfterProcess), nameof(ProcessFailed));
                Hook(processor.GetMethods(All).Single(m => m.Name == "GetVideoStreamInfo"), null, nameof(AfterVideoInfo));
                var mediaSources = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Server.Implementations.Library.MediaSourceManager")).Single(t => t != null)!;
                var sourceContracts = new Dictionary<int, string> {
                    [5] = "357F5046D98E76790E0DB2785940BA40DADB3AFCDC7A4CED0B120A0ACEAE56EE",
                    [6] = "693303801F849A2FC5972EFB3B3839DB9DC7EBAC229418BE83472B2E0C69365E",
                    [7] = "9D3259D6B1D72487C05AD5BD03D66B8F222F2EAF37D59B747D3617ED0A4C7442",
                    [8] = "DBBCE77B33631AD204DB5875EF5D4DA90AF60C64B486E0AEEBDC9795EB060FA0" };
                foreach (var sourceContract in sourceContracts)
                {
                    var method = mediaSources.GetMethods(All).Single(m => m.Name == "GetPlayackMediaSources" && m.GetParameters().Length == sourceContract.Key);
                    if (PersonalYouTubeNativeContractHash.Canonical(method) != sourceContract.Value)
                        throw new InvalidDataException("Unsupported native encoder source resolver.");
                    Hook(method, nameof(BeforeEncoderSources));
                }
                Hook(processor.GetMethods(All).Single(m => m.Name == "GetPossibleTemporaryPaths"), nameof(BeforeTemporaryPaths));
                var manager = NativeType("Emby.Server.Sync.SyncManager");
                Hook(manager.GetMethods(All).Single(m => m.Name == "GetTargetsWithReadySyncItems"), null, nameof(AfterReadyTargets));
                Hook(manager.GetMethods(All).Single(m => m.Name == "CancelJob"), nameof(BeforeCancelJob), null, nameof(CancelJobFinished));
                Hook(manager.GetMethods(All).Single(m => m.Name == "CancelJobItem" && m.GetParameters().Length == 2
                    && m.GetParameters()[1].ParameterType == typeof(bool)), nameof(BeforeCancelItem));
                Hook(manager.GetMethods(All).Single(m => m.Name == "ReportSyncJobItemTransferred"), nameof(BeforeTransferred));
                // An old process cannot complete or attest its Preparing intent.
                // Revoke those slots before admitting native jobs; never let a
                // retry claim an abandoned converter's partial output set.
                var interrupted = _ledger.Read().Where(entry => entry.State == "Preparing").Select(entry => entry.Identity.JobItemId).ToHashSet();
                if (interrupted.Count > 0)
                { _ledger.Revoke(identity => interrupted.Contains(identity.JobItemId)); Interlocked.Add(ref _recoveredInterrupted, interrupted.Count); }
                _installed = true;
                if (!VerifyHooks()) throw new InvalidOperationException("Sync patch verification failed.");
                _error = "";
                _timer = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            }
            catch (Exception error) { _installed = false; _error = "UnsupportedSyncContract:" + error.GetType().Name; }
        }
    }
    private static bool VerifyHooks()
    {
        if (_harmony == null || Hooks.Count == 0) return false;
        var infoMethod = _harmony.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static)!;
        foreach (var hook in Hooks)
        {
            var info = infoMethod.Invoke(null, new object[] { hook.Method });
            foreach (var (field, name) in new[] { ("Prefixes", hook.Before), ("Postfixes", hook.After), ("Finalizers", hook.Finally) })
                if (name != null && !(info?.GetType().GetField(field)!.GetValue(info) is System.Collections.IEnumerable entries
                    && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                        && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry) == typeof(PersonalYouTubeSyncGate).GetMethod(name, All))))
                { Volatile.Write(ref _verificationFailure, hook.Method.Name + ":" + field); return false; }
        }
        var patched = (System.Collections.IEnumerable)_harmony.GetMethod("GetAllPatchedMethods", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        foreach (var method in patched.Cast<MethodBase>().Where(method => method.DeclaringType?.Assembly == _assembly))
        {
            var info = infoMethod.Invoke(null, new object[] { method });
            foreach (var field in new[] { "Prefixes", "Postfixes", "Transpilers", "Finalizers" })
                if (info?.GetType().GetField(field)!.GetValue(info) is System.Collections.IEnumerable entries
                    && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) != Owner
                        && !PersonalYouTubeEventGate.IsSyncNotificationPatch(method, field, entry)))
                { Volatile.Write(ref _verificationFailure, "CompetingPatch:" + method.DeclaringType!.Name + ":" + method.Name); return false; }
        }
        Volatile.Write(ref _verificationFailure, "");
        return true;
    }
}
