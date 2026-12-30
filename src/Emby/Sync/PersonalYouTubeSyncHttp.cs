using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using MediaBrowser.Model.IO;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeSyncGate
{
    internal sealed class RequestContext
    {
        internal readonly User User;
        internal readonly string Token;
        internal readonly IRequest Request;
        internal readonly RequestContext? Previous;
        internal readonly HashSet<string> Sources = new(StringComparer.Ordinal);
        internal readonly HashSet<long> Jobs = new();
        internal volatile bool Active = true;
        internal bool AllowRemovedJobs;
        internal PersonalYouTubeStaticSourceGate.Scope? FileScope;
        internal PersonalYouTubeSyncLedger.Entry? FileEntry;
        internal RequestContext(User user, string token, IRequest request)
        { User = user; Token = token; Request = request; Previous = RequestScope.Value; }
        internal bool Allowed()
        {
            if (!Installed() || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed || !PersonalYouTubeItemListGate.UserTokenActive(Token, User.InternalId)) return false;
            lock (Sources)
                return Sources.All(reference => ReferenceAllowed(reference, User)) && Jobs.All(id => Job(id) is object job ? JobAllowed(job, User) : AllowRemovedJobs)
                    && (FileEntry == null || IdentityAllowed(FileEntry.Identity, User) && _ledger!.Find(FileEntry.Identity.JobItemId)?.State == "Ready");
        }
        internal void Remember(object job)
        {
            lock (Sources)
            {
                Sources.UnionWith(JobReferences(job));
                var id = Number(Get(job, "Id")); if (id > 0) Jobs.Add(id);
            }
        }
    }
    private static RequestContext? CurrentRequest => RequestScope.Value is { Active: true } context ? context : null;
    internal static bool IsTarget(Type type) => type.Namespace == "Emby.Server.Sync.Api";
    private static void CheckClaim(object dto, User user)
    {
        var property = dto.GetType().GetProperty("UserId");
        if (property?.PropertyType == typeof(long))
        {
            var claim = Number(property.GetValue(dto));
            if (claim != 0 && claim != user.InternalId) throw Missing();
            if (property.CanWrite) property.SetValue(dto, user.InternalId);
            return;
        }
        if (property?.PropertyType != typeof(string)) return;
        if (property.GetValue(dto) is string value && !string.IsNullOrEmpty(value)
            && (!Guid.TryParse(value, out var id) || id != user.Id)) throw Missing();
        if (property.CanWrite) property.SetValue(dto, user.Id.ToString("N"));
    }
    private static void CheckTarget(string? target, User user, bool privateContent = false)
    {
        if (string.IsNullOrEmpty(target)) { if (privateContent) throw Missing(); return; }
        var manager = Manager;
        var targets = Bypass(() => (System.Collections.IEnumerable)manager.GetType().GetMethod("GetSyncTargets",
            new[] { typeof(long), typeof(string[]), typeof(string[]) })!.Invoke(manager,
                new object[] { user.InternalId, Array.Empty<string>(), Array.Empty<string>() })!);
        if (!targets.Cast<object>().Any(value => string.Equals(Get(value, "Id") as string, target, StringComparison.Ordinal))) throw Missing();
        // Private server delivery is supported through authenticated app
        // downloads. Server-side folder/cloud exporters have independent
        // writers and deletion semantics, so they cannot inherit this grant.
        if (privateContent && Bypass(() => manager.GetType().GetMethod("GetSyncProvider", new[] { typeof(string) })!
            .Invoke(manager, new object[] { target }))?.GetType() != NativeType("Emby.Server.Sync.AppSyncProvider")) throw Missing();
    }
    private static bool PrivateTargetAllowed(string? target, User user)
    { try { CheckTarget(target, user, true); return true; } catch { return false; } }
    private static object RequireJob(long id, RequestContext context)
    {
        var job = Job(id) ?? throw Missing();
        if (!JobAllowed(job, context.User)) throw Missing();
        context.Remember(job); return job;
    }
    private static object RequireItem(long id, RequestContext context)
    {
        var item = JobItem(id) ?? throw Missing();
        RequireJob(Number(Get(item, "JobId")), context);
        var source = Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!ReferenceAllowed(source, context.User)) throw Missing();
        lock (context.Sources) context.Sources.Add(source);
        return item;
    }
    internal static bool BeforeExecute(object dto, IRequest request, ref Task<object> result, out object? state)
    {
        state = null;
        try
        {
            if (!Installed() || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed) throw Missing();
            var auth = _authorization!.GetAuthorizationInfo(request);
            var user = auth.User;
            if (user == null || user.Policy.IsDisabled || !PersonalYouTubeItemListGate.UserTokenActive(auth.Token, user.InternalId)) throw Missing();
            var context = new RequestContext(user, auth.Token, request);
            CheckClaim(dto, user);
            var name = dto.GetType().Name;
            context.AllowRemovedJobs = name is "CancelSyncJob" or "CancelSyncJobItem" or "CancelItems";
            foreach (var field in new[] { "ItemIds", "ItemId", "ParentId", "RequestedItemIds", "LocalItemIds" })
            {
                foreach (var reference in References(Get(dto, field)))
                {
                    if (!ReferenceAllowed(reference, user)) throw Missing();
                    context.Sources.Add(reference);
                }
            }
            if (dto is System.Collections.IEnumerable actions && name == "ReportOfflineActions")
                foreach (var action in actions)
                    foreach (var reference in References(Get(action, "ItemId")))
                    {
                        if (!ReferenceAllowed(reference, user)) throw Missing();
                        context.Sources.Add(reference);
                    }
            if (name is "GetSyncJob" or "CancelSyncJob" or "UpdateSyncJob") RequireJob(Number(Get(dto, "Id")), context);
            if (name == "GetSyncJobItems" && Number(Get(dto, "JobId")) is var jobId && jobId > 0) RequireJob(jobId, context);
            if (name is "EnableSyncJobItem" or "MarkJobItemForRemoval" or "UnmarkJobItemForRemoval"
                or "CancelSyncJobItem" or "ReportSyncJobItemTransferred" or "GetSyncJobItemFile" or "GetSyncJobItemAdditionalFile")
            {
                var item = RequireItem(Number(Get(dto, "Id")), context);
                var sourceId = Number(Get(item, "ItemId"));
                if (name is "GetSyncJobItemFile" or "GetSyncJobItemAdditionalFile")
                {
                    var entry = _ledger!.Find(Number(Get(item, "Id")));
                    var nativePaths = NativeOutputPaths(item);
                    var isPrivate = entry != null || Private(sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        || nativePaths.Any(PrivatePath);
                    if (isPrivate && (entry == null || entry.State != "Ready" || !IdentityAllowed(entry.Identity, user)
                        || entry.Identity.SourceId != sourceId || entry.Identity.JobId != Number(Get(item, "JobId")))) throw Missing();
                    context.FileEntry = isPrivate ? entry : null;
                    context.FileScope = PersonalYouTubeStaticSourceGate.Begin(request, path =>
                    {
                        if (!context.Allowed()) return false;
                        PersonalYouTubeSyncLedger.NoLinks(path);
                        return isPrivate ? entry!.Outputs.Any(output => SamePath(output.Path, path))
                            : !PrivatePath(path) && JobItem(Number(Get(item, "Id"))) is object current
                                && NativeOutputPaths(current).Any(value => SamePath(value, path));
                    }, isPrivate ? (path, offset, count, cancel) => OpenFile(context, entry!, path, offset, count, cancel) : null);
                }
            }
            if (Get(dto, "TargetId") is string target) CheckTarget(target, user, context.Sources.Any(Private));
            Interlocked.Increment(ref _checked);
            RequestScope.Value = context; state = context;
            return true;
        }
        catch
        {
            Interlocked.Increment(ref _denied); result = Task.FromException<object>(Missing()); return false;
        }
    }
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string[] NativeOutputPaths(object item) => new[] { Get(item, "OutputPath") as string }
        .Concat(Get(item, "AdditionalFiles") is Array files ? files.Cast<object>().Select(file => Get(file, "Path") as string) : Array.Empty<string?>())
        .Where(path => !string.IsNullOrEmpty(path)).Cast<string>().ToArray();
    private static bool PrivatePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (new PersonalYouTubePublicationJournal(_directory!).IsPrivatePath(full)) return true;
        bool Within(string root) => SamePath(root, full) || full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return _ledger!.Read().Any(entry => Within(entry.Directory) || entry.CleanupPath != null && Within(entry.CleanupPath)
            || SamePath(entry.Identity.SourcePath, full));
    }
    private static Task<StreamHandler> OpenFile(RequestContext context, PersonalYouTubeSyncLedger.Entry entry,
        string path, long offset, long count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var stream = _ledger!.OpenVerified(entry.Identity.JobItemId, path, identity => context.Allowed() && identity == entry.Identity);
        try
        {
            if (offset < 0 || offset > stream.Length) throw Missing();
            var total = stream.Length; var size = count > 0 ? Math.Min(count, total - offset) : total - offset;
            stream.Position = offset;
            return Task.FromResult(new StreamHandler { Stream = new SliceStream(stream, size), Length = size, TotalLength = total });
        }
        catch { stream.Dispose(); throw; }
    }
    internal static Task<object> AfterExecute(Task<object> task, RequestContext context)
    {
        Restore(context); return CompleteRequest(task, context);
    }
    internal static void Restore(RequestContext context)
    { if (ReferenceEquals(RequestScope.Value, context)) RequestScope.Value = context.Previous; }
    internal static void Abort(RequestContext context)
    { Restore(context); context.Active = false; PersonalYouTubeStaticSourceGate.Abort(context.FileScope); PersonalYouTubeStaticSourceGate.End(context.FileScope); }
    private static async Task<object> CompleteRequest(Task<object> task, RequestContext context)
    {
        object? result = null;
        try
        {
            result = await task.ConfigureAwait(false);
            if (!context.Allowed()) throw Missing();
            if (result == null) return null!;
            var native = result.GetType().FullName is "Emby.Server.Implementations.HttpServer.StreamWriter"
                or "Emby.Server.Implementations.HttpServer.FileWriter" or "Emby.Server.Implementations.Services.EmptyHttpResult";
            if (!native) result = _results!.GetResult(context.Request, result, new Dictionary<string, string>());
            var fileAllowed = context.FileScope == null ? null : PersonalYouTubeStaticSourceGate.ProtectResult(context.FileScope, result);
            PersonalYouTubeItemListGate.RegisterWriter(result, context.User.Id,
                () => context.Allowed() && (fileAllowed?.Invoke() ?? true), context.FileScope != null);
            return result;
        }
        catch
        {
            PersonalYouTubeStaticSourceGate.Abort(context.FileScope);
            PersonalYouTubeItemListGate.DiscardPrivateResult(result, context.Request.Response);
            throw Missing();
        }
        finally { context.Active = false; PersonalYouTubeStaticSourceGate.End(context.FileScope); }
    }
    private static object CloneQuery(object query)
    {
        var copy = Activator.CreateInstance(query.GetType())!;
        foreach (var property in query.GetType().GetProperties().Where(property => property.CanRead && property.CanWrite))
            property.SetValue(copy, property.GetValue(query));
        Set(copy, "StartIndex", null); Set(copy, "Limit", null); Set(copy, "EnableTotalRecordCount", true);
        return copy;
    }
    private static object PageResult(object result, object query, object[] allowed)
    {
        var skip = Math.Max(0, (int?)Get(query, "StartIndex") ?? 0);
        var take = (int?)Get(query, "Limit");
        var selected = allowed.Skip(skip).Take(take.HasValue ? Math.Max(0, take.Value) : int.MaxValue).ToArray();
        var property = result.GetType().GetProperty("Items")!;
        var array = Array.CreateInstance(property.PropertyType.GetElementType()!, selected.Length);
        for (var index = 0; index < selected.Length; index++) array.SetValue(selected[index], index);
        property.SetValue(result, array); Set(result, "TotalRecordCount", allowed.Length); return result;
    }
    private static bool BeforeJobList(object __instance, object __0, ref object __result)
    {
        var context = CurrentRequest; if (Internal.Value > 0 || context == null) return true;
        if (!Installed()) throw Missing();
        var query = CloneQuery(__0);
        var raw = Bypass(() => __instance.GetType().GetMethod("GetJobs", new[] { query.GetType(), typeof(CancellationToken) })!
            .Invoke(__instance, new[] { query, context.Request.CancellationToken }))!;
        var allowed = Items(raw).Where(job => JobAllowed(job, context.User)).ToArray();
        __result = PageResult(raw, __0, allowed);
        foreach (var job in allowed) context.Remember(job);
        return false;
    }
    private static bool BeforeItemList(object __instance, object __0, ref object __result)
    {
        var context = CurrentRequest; if (Internal.Value > 0 || context == null) return true;
        if (!Installed()) throw Missing();
        var query = CloneQuery(__0);
        var raw = Bypass(() => __instance.GetType().GetMethod("GetJobItems", new[] { query.GetType(), typeof(CancellationToken) })!
            .Invoke(__instance, new[] { query, context.Request.CancellationToken }))!;
        var allowed = Items(raw).Where(item => Job(Number(Get(item, "JobId"))) is object job && JobAllowed(job, context.User)
            && ReferenceAllowed(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture), context.User)).ToArray();
        __result = PageResult(raw, __0, allowed);
        foreach (var item in allowed)
        {
            var job = Job(Number(Get(item, "JobId")))!; context.Remember(job);
            lock (context.Sources) context.Sources.Add(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return false;
    }
    private static bool BeforeCoreItemList(object __instance, object[] __args, MethodBase __originalMethod, ref object __result)
    {
        var context = CurrentRequest; if (Internal.Value > 0 || context == null) return true;
        if (!Installed()) throw Missing();
        var query = __args[0]; var copy = (object[])__args.Clone(); copy[0] = CloneQuery(query);
        var raw = Bypass(() => __originalMethod.Invoke(__instance, copy))!;
        object? Resolve(object value) => value is long id ? JobItem(id) : value;
        var allowed = Items(raw).Where(value => Resolve(value) is object item && Job(Number(Get(item, "JobId"))) is object job
            && JobAllowed(job, context.User)
            && ReferenceAllowed(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture), context.User)).ToArray();
        __result = PageResult(raw, query, allowed);
        foreach (var value in allowed)
        {
            var item = Resolve(value)!; context.Remember(Job(Number(Get(item, "JobId")))!);
            lock (context.Sources) context.Sources.Add(Number(Get(item, "ItemId")).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return false;
    }
    private sealed class SliceStream : Stream
    {
        private readonly Stream _inner; private readonly long _length; private long _position;
        internal SliceStream(Stream inner, long length) { _inner = inner; _length = length; }
        public override int Read(byte[] buffer, int offset, int count)
        { var read = _inner.Read(buffer, offset, (int)Math.Min(count, _length - _position)); _position += read; return read; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { var read = await _inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _length - _position)], cancellationToken).ConfigureAwait(false); _position += read; return read; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => _length; public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long length) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
