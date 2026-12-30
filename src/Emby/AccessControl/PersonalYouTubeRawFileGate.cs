using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeServiceReferenceGate
{
    private const string RawFileDto = "Emby.Server.MediaEncoding.Api.Progressive.GetFile";
    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongRawPath(string path, StringBuilder expanded, uint length);

    private static string CanonicalRawPath(string supplied)
    {
        if (OperatingSystem.IsWindows())
        {
            // Device prefixes and DOS short names must not turn a private root
            // into an apparently unrelated public path. Never admit arbitrary
            // device namespaces through this filesystem endpoint.
            if (supplied.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) supplied = @"\\" + supplied[8..];
            else if (supplied.StartsWith(@"\\?\", StringComparison.Ordinal) && supplied.Length >= 7
                && ((supplied[4] >= 'A' && supplied[4] <= 'Z') || (supplied[4] >= 'a' && supplied[4] <= 'z'))
                && supplied[5] == ':' && supplied[6] == '\\') supplied = supplied[4..];
            else if (supplied.StartsWith(@"\\?\", StringComparison.Ordinal) || supplied.StartsWith(@"\\.\", StringComparison.Ordinal))
                throw new InvalidDataException("Unsupported raw-file namespace.");
        }
        if (!Path.IsPathFullyQualified(supplied)) throw new InvalidDataException();
        var canonical = Path.GetFullPath(supplied);
        PersonalYouTubeSyncLedger.NoLinks(canonical);
        if (OperatingSystem.IsWindows())
        {
            var expanded = new StringBuilder(32768);
            var length = GetLongRawPath(canonical, expanded, (uint)expanded.Capacity);
            if (length == 0 || length >= expanded.Capacity) throw new IOException("Raw-file path cannot be resolved.");
            canonical = Path.GetFullPath(expanded.ToString());
            PersonalYouTubeSyncLedger.NoLinks(canonical);
        }
        return canonical;
    }
    private static void VerifyRawFileContract()
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetType(RawFileDto) != null);
        var dto = assembly.GetType(RawFileDto)!;
        var service = assembly.GetType("Emby.Server.MediaEncoding.Api.Progressive.VideoService", true)!;
        var method = service.GetMethod("Get", new[] { dto });
        if (dto.GetProperty("Id")?.PropertyType != typeof(string) || method?.ReturnType != typeof(Task<object>)
            || method.GetMethodBody()?.GetILAsByteArray() is not byte[]
            || PersonalYouTubeNativeContractHash.Canonical(method) != "E44E79FCB4D6DFE8A713627B913B8B96DEC1C742EF7253B4AAC17AC384F40F64")
            throw new InvalidDataException("Unsupported raw-file contract.");
    }

    private static bool BeforeRawFile(object dto, IRequest request, ref Task<object> result, out object? state)
    {
        state = null; IDisposable? lease = null; PersonalYouTubeStaticSourceGate.Scope? scope = null;
        Interlocked.Increment(ref _checked);
        try
        {
            var supplied = (string?)dto.GetType().GetProperty("Id")!.GetValue(dto) ?? "";
            var path = CanonicalRawPath(supplied);
            // A raw path has no native item authorization. Identify protected
            // roots, issued cache assets and relocated registered native items
            // before allowing the ordinary public-file implementation to run.
            PersonalYouTubeSyncLedger.NoLinks(path);
            var journal = new PersonalYouTubePublicationJournal(_directory!);
            var original = new PersonalYouTubeSourceAttestations(_directory!).FindPath(path);
            var reference = original?.SourceId.ToString(CultureInfo.InvariantCulture) ?? _access!.FileReference(path);
            var protectedPath = original != null || journal.IsPrivatePath(path) || journal.IsInternalCachePath(path)
                || new PersonalYouTubeAssetAttestations(_directory!).Find(path) != null
                || _access!.DecideReference(reference, null) != Access.Unknown;
            if (!protectedPath) return true;

            // An arbitrary sidecar/cache path cannot establish content trust.
            // Registered subtitle/image endpoints retain their recipe-bound
            // readers. Raw originals use the same attested snapshot as download.
            if (original == null) throw new ResourceNotFoundException("Item not found.");
            var auth = _authorization!.GetAuthorizationInfo(request);
            var user = auth.User ?? throw new ResourceNotFoundException("Item not found.");
            if (!PersonalYouTubeItemListGate.RequestMatchesPrincipal(request, user.Id, user.InternalId, auth.Token))
                throw new ResourceNotFoundException("Item not found.");
            bool Allowed() => PersonalYouTubeItemListGate.UserTokenActive(auth.Token, user.InternalId)
                && _access!.DecideStaticVideoSource(reference, user, true, "", "") == Access.Allowed
                && _access.StaticVideoPathAllowed(reference, user, "", path);
            if (!Allowed()) throw new ResourceNotFoundException("Item not found.");
            lease = PersonalYouTubeTransferLease.TryEnterCancellable(_directory!, user.Id, LeaseTimeout, request.CancellationToken)
                ?? throw new ResourceNotFoundException("Item not found.");
            if (!Allowed()) throw new ResourceNotFoundException("Item not found.");
            scope = PersonalYouTubeStaticSourceGate.Begin(request,
                candidate => Allowed() && string.Equals(Path.GetFullPath(candidate), path,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
                resolve: candidate => PersonalYouTubeVideoSource.Freeze(_directory!, user.Id, original.SourceId,
                    candidate, Allowed, request.CancellationToken, request));
            // Go directly through the audited static factory: native FindIdByPath
            // visibility differs by platform and must not define authorization.
            result = _results!.GetStaticFileResult(request, new StaticFileResultOptions {
                Path = path, AllowCacheTransform = false, AllowPublicCache = false
            });
            lease.Dispose();
            state = new RequestContext(user, reference, lease, true, request, Allowed, scope, null);
            return false;
        }
        catch (Exception)
        {
            PersonalYouTubeStaticSourceGate.Abort(scope); lease?.Dispose();
            PersonalYouTubeItemListGate.DiscardPrivateResult(null, request.Response);
            Interlocked.Increment(ref _denied);
            result = Task.FromException<object>(new ResourceNotFoundException("Item not found."));
            return false;
        }
    }
}
