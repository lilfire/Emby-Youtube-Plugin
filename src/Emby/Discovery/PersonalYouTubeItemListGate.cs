using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Security;
using MediaBrowser.Model.Services;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Entities;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Audited item/discovery list families and shared registered-result write boundary.
// Lists exclude private items before native counts/paging and refresh denials
// at result/write entry. Direct-reference services supply their own predicate.
// Not a universal/live byte-revocation proof.
internal static partial class PersonalYouTubeItemListGate
{
    private const string Owner = "emby.youtubeplugin.personal-item-list";
    private static string _lastDiagnostic = "";
    internal static string LastDiagnostic => Volatile.Read(ref _lastDiagnostic);
    private static string _lastSourceFailure = "";
    internal static string LastSourceFailure => Volatile.Read(ref _lastSourceFailure);
    private static readonly object Gate = new();
    private static readonly AsyncLocal<Scope?> Current = new();
    private static readonly AsyncLocal<int> InternalScan = new();
    // Emby Web requests the prefix index and independent filters together.
    private static bool IsFolderFilter(string dto) => dto is "GetGenres" or "GetStudios" or "GetTags"
        or "GetOfficialRatings" or "GetContainers" or "GetYears" or "GetPrefixes";
    // RevocableBody: the body stream rechecks authorization per read (verified
    // private assets), so the owner gate is not held while the body is sent.
    private sealed record WriterContext(Guid Owner, Func<bool> Allowed, Func<IDisposable>? SourceLease, Func<bool>? FinalSourceCheck, bool RevocableBody = false, PendingRead? PreparedRead = null, ListTiming? Timing = null);
    // Preserve a coherent source graph while computing a read-only response.
    // Transfer to the actual writer without a write-admission gap. Abandoned
    // responses release on cancellation or after the bounded preparation time.
    private sealed class PendingRead : IDisposable
    {
        private IDisposable? _reader;
        private readonly CancellationToken _token;
        private readonly System.Threading.Timer _timer;
        private CancellationTokenRegistration _cancellation;
        internal PendingRead(IDisposable reader,CancellationToken token)
        {
            _reader=reader;_token=token;
            _timer=new System.Threading.Timer(_=>Dispose(),null,PersonalYouTubeServiceReferenceGate.LeaseTimeout,Timeout.InfiniteTimeSpan);
            _cancellation=token.Register(Dispose);
        }
        internal IDisposable? Take()
        {
            _token.ThrowIfCancellationRequested();
            var reader=Interlocked.Exchange(ref _reader,null);
            _timer.Dispose();_cancellation.Dispose();return reader;
        }
        internal void Ready()
        {
            // A computed response gets a bounded handoff to the HTTP writer.
            // If that writer stalls before authorization, let native mutations
            // proceed; its later write must reacquire and validate the version.
            if(Volatile.Read(ref _reader)!=null)
                try { _timer.Change(TimeSpan.FromSeconds(1),Timeout.InfiniteTimeSpan); } catch(ObjectDisposedException) { }
        }
        public void Dispose()
        { Interlocked.Exchange(ref _reader,null)?.Dispose();_timer.Dispose();_cancellation.Dispose(); }
    }
    private static readonly ConditionalWeakTable<object, WriterContext> Writers = new();
    // Opt-in, in-process measurements. No request, user or item data is
    // retained by the diagnostic event. Never let a listener break a read.
    private static readonly DiagnosticListener Timings = new("Emby.YouTubePlugin.Lists");
    private sealed class ListTiming
    {
        internal string Route = "";
        internal long Started;
        internal PersonalYouTubeNativeAccess.InventoryTiming Inventory = null!;
        internal double ScanMs, PlaylistMs, MetadataMs;
        internal PersonalYouTubeNativeAccess.PlaylistScan Playlists;
        internal long Prepared, Returned, Writing, QueryGateTicks;
        internal int Excluded;
        private static double Ms(long ticks) => Math.Round(ticks * 1000.0 / Stopwatch.Frequency, 2);
        internal void Complete()
        {
            try
            {
                Timings.Write("List", new {
                    Route, PrepareMs = Ms(Prepared - Started), ScanMs = Math.Round(ScanMs, 2),
                    Inventory.OwnerLeaseMs, Inventory.SourceLeaseMs, Inventory.CaptureWaitMs, Inventory.BuildMs,
                    PlaylistMs = Math.Round(PlaylistMs, 2), PlaylistWaitMs = Playlists.WaitMs, Playlists.Total, Playlists.Detailed, Playlists.Unstable,
                    MetadataMs = Math.Round(MetadataMs, 2), Excluded, QueryGateMs = Ms(QueryGateTicks),
                    NativeMs = Ms(Returned - Prepared), FinalMs = Ms(Writing - Returned),
                    DeliveryMs = Ms(Stopwatch.GetTimestamp() - Writing)
                });
            }
            catch (Exception) { }
        }
    }

    private sealed class Scope
    {
        internal ListTiming? Timing;
        // Null only for a verified server API key: no account, so every
        // personal item is denied exactly as for Guid.Empty ownership.
        internal readonly User? User;
        internal readonly string? ServiceToken;
        internal readonly string Dto;
        internal readonly long[] Forbidden;
        internal PersonalYouTubeQueryCoverage Coverage;
        internal IReadOnlySet<long>? OmittedPersons;
        internal IEnumerable<long> AllForbidden => OmittedPersons == null ? Forbidden : Forbidden.Concat(OmittedPersons);
        internal readonly IRequest Request;
        internal readonly bool Suggestions;
        internal readonly bool Tags;
        internal readonly bool Libraries;
        internal Func<bool>? TagSourceStable;
        internal Func<bool, bool>? SourceStable;
        internal Func<bool>? FinalTopologyCurrent;
        internal Func<string,bool>? ReferenceAllowed;
        internal Func<QueryResult<BaseItemDto>, QueryResult<BaseItemDto>>? FilterSection;
        internal ILookup<long, long>? LatestYouTubeParents;
        internal PersonalLatestPage? PersonalLatest;
        internal ContinueWatchingPage? ContinueWatching;
        internal MediaBrowser.Controller.Channels.Channel? DefaultLatestRoot;
        internal PersonalRootPage? PersonalRoot;
        internal Func<BaseItem, bool>? HomeItemAllowed;
        internal long[]? HomeRootIds;
        internal PendingRead? PreparationRead;
        internal Func<Folder, bool>? ViewSourceAllowed;
        internal Func<BaseItem, bool>? SimilarSeedAllowed;
        internal long? SourceVersion;
        // Denied Genre/Studio/Tag index IDs (a subset of Forbidden) and the
        // inventory's Tag index records for the Tags route.
        internal HashSet<long> ForbiddenMetadata = new();
        internal HashSet<long>? UnavailablePersonIds;
        internal BaseItem[] TagItems = Array.Empty<BaseItem>();
        internal Dictionary<long, long> MetadataWitnesses = new();
        internal volatile bool Active = true;
        internal Scope(User? user, string? serviceToken, string dto, long[] forbidden, IRequest request, bool suggestions, bool tags = false, bool libraries = false) { User = user; ServiceToken = serviceToken; Dto = dto; Forbidden = forbidden; Coverage = new(forbidden); Request = request; Suggestions = suggestions; Tags = tags; Libraries = libraries; }
    }
    private sealed record Saved(Scope? Previous, Scope Created);
    private static ILibraryManager? _library;
    private static PersonalYouTubeNativeAccess? _access;
    private static IAuthorizationContext? _authorization;
    private static IAuthenticationRepository? _authentications;
    // Lease/writer owner for server-API-key results. Never a native user ID.
    private static readonly Guid ServiceKeyOwner = new("7c0e2a54-5f3b-4d2e-9b61-0c4a8f1d2e93");
    private static readonly ConcurrentDictionary<string, long> DiagnosticTimes = new();
    private static IHttpResultFactory? _results;
    private static PropertyInfo? _countsParent;
    private static Type? _tagResultType;
    private static MethodInfo? _tagFactory;
    private static Dictionary<Type, PropertyInfo?> _subjectDtos = new();
    private static string? _directory;
    private static PersonalYouTubeStore? _preferences;
    internal static bool HidesShorts(User user)
    {
        try { return user.Id != Guid.Empty && _preferences?.HidesShorts(user.Id) == true; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // A broken preference must not make ordinary Emby libraries unavailable.
            return false;
        }
    }
    private static bool _installed;
    private static Func<bool>? _verifyCurrent;
    private static FieldInfo? _streamContent, _fileContent;
    private static FieldInfo? _nativeResponse;
    private static PropertyInfo? _nativeHeaders;
    private static MethodInfo? _clearNativeHeaders;
    private static string _error = "NotInitialized";
    private static long _requests, _queries, _writes, _writesDenied, _viewSources, _countParentsDenied;
    internal sealed record State(bool Installed, string Error, long Requests, long Queries, long Writes, long WritesDenied, int AuditedDtoCount = 0, long ViewSources = 0, long CountParentsDenied = 0,
        bool SourceBarrierInstalled = false, long SourceInventoryBuilds = 0, long SourceInventoryHits = 0, string SourceBarrierError = "",
        long PersonGraphBuilds = 0, long PersonGraphHits = 0, string InventoryFailure = "", string PersonGraphFailure = "",
        long SourceInventoryWaits = 0);
    internal static State Snapshot()
    {
        lock (Gate)
        {
            var installed = _installed; var error = _error;
            if (installed)
            {
                try { if (_verifyCurrent?.Invoke() != true) { installed = false; error = "PatchLost"; } }
                catch (Exception) { installed = false; error = "PatchVerificationFailed"; }
            }
            var barrier = PersonalYouTubeNativeSourceBarrier.Snapshot();
            return new(installed, error, Interlocked.Read(ref _requests), Interlocked.Read(ref _queries), Interlocked.Read(ref _writes), Interlocked.Read(ref _writesDenied), installed ? _subjectDtos.Count : 0, Interlocked.Read(ref _viewSources), Interlocked.Read(ref _countParentsDenied),
                barrier.Installed, _access?.InventoryBuilds ?? 0, _access?.InventoryHits ?? 0, barrier.Error,
                _access?.PersonGraphBuilds ?? 0, _access?.PersonGraphHits ?? 0, _access?.InventoryFailure ?? "", _access?.PersonGraphFailure ?? "",
                _access?.InventoryWaits ?? 0);
        }
    }
    internal static State Install(IHttpServer server, ILibraryManager library, IAuthorizationContext authorization, string directory, IHttpResultFactory results, IAuthenticationRepository authentications)
    {
        lock (Gate)
        {
            if (_installed) return Snapshot();
            try
            {
                var controller = server.GetType().Assembly.GetType("Emby.Server.Implementations.Services.ServiceController", true)!;
                var service = controller.GetMethod("Execute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { server.GetType(), typeof(object), typeof(IRequest), typeof(Type) }, null)!;
                var writerType = server.GetType().Assembly.GetType("Emby.Server.Implementations.HttpServer.StreamWriter", true)!;
                var write = writerType.GetMethod("WriteToAsync", new[] { typeof(IResponse), typeof(CancellationToken) })!;
                var fileType = server.GetType().Assembly.GetType("Emby.Server.Implementations.HttpServer.FileWriter", true)!;
                var fileWrite = fileType.GetMethod("WriteToAsync", new[] { typeof(IResponse), typeof(CancellationToken) })!;
                var emptyType = server.GetType().Assembly.GetType("Emby.Server.Implementations.Services.EmptyHttpResult", true)!;
                var emptyWrite = emptyType.GetMethod("WriteToAsync", new[] { typeof(IResponse), typeof(CancellationToken) })!;
                var writes = new[] { write, fileWrite, emptyWrite };
                _streamContent = writerType.GetField("SourceStream", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _fileContent = fileType.GetField("_initialContent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var responseType = AppDomain.CurrentDomain.GetAssemblies()
                    .Single(loaded => loaded.GetName().Name == "EmbyServer")
                    .GetType("Emby.Server.Implementations.HttpServer.KestrelHost.NetCoreResponse", true)!;
                _nativeResponse = responseType.GetField("response", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _nativeHeaders = _nativeResponse?.FieldType.GetProperty("Headers");
                _clearNativeHeaders = _nativeHeaders?.PropertyType.GetInterfaces()
                    .Single(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ICollection<>)).GetMethod("Clear");
                string Hash(MethodInfo method) => PersonalYouTubeNativeContractHash.Canonical(method);
                var expected = new HashSet<string> {
                    "D71774B7167ACDE9957CEBE9B50E8C5698A03BB8E5E2DD857EB5FAF8CB7CF8C9",
                    "698C33DC52F00396870987F62F4FE854751A45094395D1015FE8D0A43E7A75BE",
                    "CC938A5A84E90031AB2CEBD2AFE9C6F2278C39FDE23DD3C4A4390C547717C9F2",
                    "4E4FC9A569C68970A8616F1B7CADBB564C18709DBE95748B8B08FEC0F56D3FFB", "FD5A95C974B2E735682142BF65C1C827BA95A79D29B9B38E94B89C6FCE81ECBE",
                    "9743414BD403372893AF90D309A035DDC7DE0E7BD2D30970078A4BBC1D0A3EAE", "105EDD92145B8A4A3883ECC833EB59D50EA418FD03C8728C120A075DDF32251D",
                    "251E983E97E666ABB59FA35C2B18E7F1C6650D1447AB1724B361FA5FEB0BD752", "8E64EC37B04F6D9712A5EB68FF0F2C281C3CC96C141BAA2491303954306F069E",
                    "9F29F152CDC7F80F51CF66B059E0B4CF81168604DC5E7DFAB200193A6B3277A7", "828A667BDD6F3D07D5799552211F3C332D5E1EE2D4E4F91CF6FE295588CD4D5A",
                    "2B8D25A2AC5D86A3C8E3D43745EB7BC717160FFE0D7B2989C1239549284E3C7E", "9DA0A1592BD855346743AF16D75D077C915D6C86BD1B83E0E49D84F8343CBF67",
                    "52A9D6B1C97182F788FB2B25BAB8488222653D737C9738F4963F9F91828ED050", "7D72C7A67A44D6E5834C5A1033E8E48F470476CD09CE64BFDEBEA504816F574E",
                    "DEC60207871102AFD013D71872EECEA2959D3E42BC3B7A1465A8FF10081943EC", "6699BD63996CAEF1D99D4CCBD046C270A9E4B3AFE458795F7AD317B77DEF1E7D"
                };
                var methods = library.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(method => method.Name is "GetItemList" or "GetItemIds" or "GetItemsResult" or "GetGenres" or "GetAllGenres" or "GetStudios" or "GetTags" or "GetPeopleItems" or "GetNameIdPairs" or "GetArtists" or "GetMusicGenres")
                    .Where(method => method.GetParameters().FirstOrDefault()?.ParameterType == typeof(InternalItemsQuery)).ToArray();
                if (server.GetType().FullName != "Emby.Server.Implementations.HttpServer.HttpListenerHost"
                    || library.GetType().FullName != "Emby.Server.Implementations.Library.LibraryManager"
                    || Hash(service) != "8BA7FF537CD85A04E017952B69ED59468D65F557CCC3D62ACB14CBE24EF4F2CA"
                    || write.ReturnType != typeof(Task) || Hash(write) != "6958BC6F05CD86EC1762FAF3AC2D12967D5C92C413A02E9A111A3374A9BA1C35"
                    || fileWrite.ReturnType != typeof(Task) || Hash(fileWrite) != "C727A5F81B37C15D6DFAB13492CCA85C01F8055AD7E4828C7FF0EDA9AE875F8C"
                    || emptyWrite.ReturnType != typeof(Task) || Hash(emptyWrite) != "78E5066A9C7F4D3FAB5C9C6A7E275F7048B50F4A8713D28ADFC851183FA5F454"
                    || _streamContent?.FieldType != typeof(StreamHandler) || _fileContent?.FieldType != typeof(StreamHandler)
                    || _nativeResponse?.FieldType.FullName != "Microsoft.AspNetCore.Http.HttpResponse"
                    || _nativeHeaders?.PropertyType.FullName != "Microsoft.AspNetCore.Http.IHeaderDictionary" || _clearNativeHeaders == null
                    || methods.Length != expected.Count || methods.Select(Hash).ToHashSet().SetEquals(expected) == false)
                    throw new InvalidOperationException();
                var subjects = new Dictionary<Type, PropertyInfo?>();
                foreach(var name in new[] { "Emby.Api.UserLibrary.GetItems", "Emby.Api.UserLibrary.GetLatestMedia", "Emby.Api.UserLibrary.GetUserViews", "Emby.Api.GetSuggestedItems", "Emby.Api.Library.GetItemCounts", "Emby.Api.UserLibrary.GetGenres", "Emby.Api.UserLibrary.GetStudios", "Emby.Api.UserLibrary.GetTags", "Emby.Api.Library.GetVirtualFoldersResult", "Emby.Api.Library.GetSimilarItems", "Emby.Api.Movies.GetMovieRecommendations", "Emby.Api.UserLibrary.GetYears", "Emby.Api.UserLibrary.GetOfficialRatings", "Emby.Api.UserLibrary.GetPersons", "Emby.Api.UserLibrary.GetArtists", "Emby.Api.UserLibrary.GetAlbumArtists", "Emby.Api.UserLibrary.GetMusicGenres", "Emby.Api.UserLibrary.GetArtistPrefixes", "Emby.Api.GetPlaylistItems" })
                {
                    var dto = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(name)).Single(type => type != null)!;
                    var subject = dto.GetProperty("UserId")!;
                    var expectedSubject = name is "Emby.Api.GetPlaylistItems" or "Emby.Api.UserLibrary.GetArtists" or "Emby.Api.UserLibrary.GetAlbumArtists" or "Emby.Api.UserLibrary.GetMusicGenres" or "Emby.Api.UserLibrary.GetArtistPrefixes" or "Emby.Api.UserLibrary.GetYears" or "Emby.Api.UserLibrary.GetOfficialRatings" or "Emby.Api.UserLibrary.GetPersons" or "Emby.Api.Library.GetSimilarItems" or "Emby.Api.UserLibrary.GetItems" or "Emby.Api.GetSuggestedItems" or "Emby.Api.UserLibrary.GetGenres" or "Emby.Api.UserLibrary.GetStudios" or "Emby.Api.UserLibrary.GetTags" ? typeof(Guid) : typeof(string);
                    if(subject.PropertyType != expectedSubject || !subject.CanWrite) throw new InvalidOperationException();
                    subjects.Add(dto, subject);
                }
                var libraryQueryDto = subjects.Keys.Single(type => type.FullName == "Emby.Api.Library.GetVirtualFoldersResult");
                var libraryListDto = libraryQueryDto.Assembly.GetType("Emby.Api.Library.GetVirtualFolders", true)!;
                subjects.Add(libraryListDto, null);
                var libraryService = libraryQueryDto.Assembly.GetType("Emby.Api.Library.LibraryStructureService", true)!;
                if(Hash(libraryService.GetMethod("Get", new[] { libraryQueryDto })!) != "1CB16F47752B4418AF677DC394DE78011FDB0E551F7BCA76BAD7924DB30BD2A0"
                    || Hash(libraryService.GetMethod("Get", new[] { libraryListDto })!) != "A130FD218887AD79D44F17B0D5E20D13EF38CB6DF187C44B2549DAF08EE0DFA7") throw new InvalidOperationException();
                var librarySource = library.GetType().GetMethod("GetVirtualFolders", new[] { typeof(User), typeof(bool), typeof(CancellationToken) })!;
                if(librarySource.ReturnType != typeof(List<VirtualFolderInfo>)
                    || Hash(librarySource) != "E13F2F1B97A829D9C1C54902741CFEE96AAC04C8E08FFC598554614DAF8E1EAB") throw new InvalidOperationException();
                var similarDto = subjects.Keys.Single(type => type.FullName == "Emby.Api.Library.GetSimilarItems");
                var similarService = similarDto.Assembly.GetType("Emby.Api.Library.LibraryService", true)!;
                var similarSource = similarService.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(method => method.Name == "GetSimilarItemsResult");
                if (similarDto.GetProperty("Id")?.PropertyType != typeof(string)
                    || Hash(similarService.GetMethod("Get", new[] { similarDto })!) != "0400230C308E1B7CAB29D8AEBE805809308502069BA78811E919219CB1D9C384"
                    || Hash(similarSource) != "77E63EC06CEC64CC9979E4F2B65B843854E1665A8582F5484CA7D2039380FE63")
                    throw new InvalidOperationException();
                PersonalYouTubeDiscoveryContract.Verify(similarDto.Assembly);
                _subjectDtos = subjects;
                var tagItem = subjects.Keys.Single(type => type.FullName == "Emby.Api.UserLibrary.GetTags").Assembly.GetType("Emby.Api.UserLibrary.TagItem", true)!;
                if(tagItem.GetProperty("Name")?.PropertyType != typeof(string)) throw new InvalidOperationException();
                _tagResultType = typeof(QueryResult<>).MakeGenericType(tagItem);
                _tagFactory = typeof(IHttpResultFactory).GetMethods().Single(method => method.Name == "GetResult"
                    && method.IsGenericMethodDefinition && method.GetParameters().Length == 3).MakeGenericMethod(_tagResultType);
                var repository = library.GetType().GetProperty("ItemRepository", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(library)!;
                var itemPeople = library.GetType().GetMethod("GetItemPeople", new[] { typeof(InternalPeopleQuery) })!;
                var peopleRows = repository.GetType().GetMethod("GetItemPeople", new[] { typeof(InternalPeopleQuery), typeof(CancellationToken) })!;
                var personRow = repository.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(method => method.Name == "GetPerson" && method.GetParameters().Length == 2 && method.GetParameters()[1].ParameterType == typeof(InternalPeopleQuery));
                if (Hash(itemPeople) != "F7D30CAC3AAF8340CC016E6F4C85EC0645907FB6163E36C0B628AB16069459C9"
                    // Windows/Linux have identical decoded instructions, locals and
                    // exception regions; only metadata-token operands differ.
                    || Hash(peopleRows) is not ("BAA85053787FA28538DD5867262871563B03A33103990FC11CA3A23719F6F7DA" or "9E65AC91DD0D3372F5D31ADDA340A435D20287ADB5DCB6AB14F2C29BB4BFEEEC")
                    || Hash(personRow) != "99862706325DB974035DA969CE11B36BA814985863FCA30F70BA3CEE002945CD")
                    throw new InvalidOperationException("Unverified person link topology.");
                var nativeTags = repository.GetType().GetMethod("GetTags", new[] { typeof(InternalItemsQuery), typeof(CancellationToken) })!;
                if(repository.GetType().FullName != "Emby.Server.Implementations.Data.SqliteItemRepository"
                    || Hash(nativeTags) != "10E642254294B22BEC2B7D4F69954DE5BF39582D9D20806404D411C2D1F18334")
                    throw new InvalidOperationException();
                var countsDto = subjects.Keys.Single(type => type.FullName == "Emby.Api.Library.GetItemCounts");
                _countsParent = countsDto.GetProperty("ParentId");
                var countsService = countsDto.Assembly.GetType("Emby.Api.Library.LibraryService", true)!;
                var countsGet = countsService.GetMethod("Get", new[] { countsDto })!;
                var countsSource = countsService.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .Single(method => method.Name == "GetCount");
                if(_countsParent?.PropertyType != typeof(string) || !_countsParent.CanRead
                    || Hash(countsGet) != "729899A945BB781FF40674A0C908941941FB4D23A646F4BFFC63EAA86FF2B4C7"
                    || Hash(countsSource) != "697454884000CCDA0FBFDEBF3FB0129B139C73E6CD481C135F977028C4A7BAD4")
                    throw new InvalidOperationException();
                var viewsType = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("Emby.Server.Implementations.Library.UserViewManager")).Single(type => type != null)!;
                var views = viewsType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(method => method.Name == "GetUserViews" && method.GetParameters().Length == 5);
                if(views.ReturnType != typeof(Folder[]) || !views.GetParameters().Select(parameter => parameter.ParameterType.FullName).SequenceEqual(new[] {
                    "MediaBrowser.Model.Library.UserViewQuery", typeof(User).FullName, typeof(Folder[]).FullName, "MediaBrowser.Model.Data.IDataContext", typeof(CancellationToken).FullName })
                    || Hash(views) != "BC63BE59DFC9A0DB61A41FC202EF808C878B13449CA40B825D2F1981D8159CF9") throw new InvalidOperationException();
                _library = library; _access = new(directory, library); _authorization = authorization; _authentications = authentications; _directory = directory; _results = results;
                _preferences = new(directory);
                PersonalYouTubeNativeSourceBarrier.Install(library);
                var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
                var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
                var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var harmony = Activator.CreateInstance(harmonyType, Owner)!;
                var patch = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
                object PatchMethod(string name) {
                    var result = Activator.CreateInstance(methodType, typeof(PersonalYouTubeItemListGate).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!)!;
                    methodType.GetField("priority")!.SetValue(result, 800); return result;
                }
                foreach (var method in methods) patch.Invoke(harmony, new object?[] { method, PatchMethod(nameof(BeforeQuery)), null, null, null });
                var itemsDto = subjects.Keys.Single(t => t.FullName == "Emby.Api.UserLibrary.GetItems");
                var readItems = itemsDto.Assembly.GetType("Emby.Api.UserLibrary.ItemsService", true)!
                    .GetMethod("GetItems", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                        null, new[] { itemsDto }, null)!;
                if (readItems.ReturnType != typeof(QueryResult<BaseItemDto>)) throw new InvalidOperationException();
                patch.Invoke(harmony, new object?[] { readItems, null, PatchMethod(nameof(AddPersonalFolders)), null, null });
                var verifyFolders=InstallFolderDiscovery(harmony,harmonyType,methodType,patch,subjects);
                patch.Invoke(harmony, new object?[] { views, PatchMethod(nameof(BeforeViewSources)), null, null, null });
                patch.Invoke(harmony, new object?[] { librarySource, PatchMethod(nameof(BeforeLibrarySources)), PatchMethod(nameof(AfterLibrarySources)), null, null });
                foreach (var nativeWrite in writes)
                    patch.Invoke(harmony, new object?[] { nativeWrite, PatchMethod(nameof(BeforeWrite)), PatchMethod(nameof(AfterWrite)), null, PatchMethod(nameof(WriteFailed)) });
                patch.Invoke(harmony, new object?[] { service, PatchMethod(nameof(BeforeService)), PatchMethod(nameof(AfterService)), null, PatchMethod(nameof(ServiceFailed)) });
                bool Verified(MethodInfo original, string field, string name) {
                    var info = harmonyType.GetMethod("GetPatchInfo", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, new object[] { original });
                    var entries = info?.GetType().GetField(field)!.GetValue(info) as System.Collections.IEnumerable;
                    return entries != null && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                        && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry)
                            == typeof(PersonalYouTubeItemListGate).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
                }
                if (methods.Any(method => !Verified(method, "Prefixes", nameof(BeforeQuery)))
                    || !Verified(librarySource, "Prefixes", nameof(BeforeLibrarySources)) || !Verified(librarySource, "Postfixes", nameof(AfterLibrarySources))
                    || !Verified(views, "Prefixes", nameof(BeforeViewSources))
                    || writes.Any(nativeWrite => !Verified(nativeWrite, "Prefixes", nameof(BeforeWrite))
                        || !Verified(nativeWrite, "Postfixes", nameof(AfterWrite)) || !Verified(nativeWrite, "Finalizers", nameof(WriteFailed)))
                    || !Verified(service, "Prefixes", nameof(BeforeService)) || !Verified(service, "Postfixes", nameof(AfterService))
                    || !Verified(service, "Finalizers", nameof(ServiceFailed))) throw new InvalidOperationException();
                if (!Verified(readItems, "Postfixes", nameof(AddPersonalFolders))) throw new InvalidOperationException();
                _verifyCurrent = () => verifyFolders() && methods.All(method => Verified(method, "Prefixes", nameof(BeforeQuery)))
                    && Verified(librarySource, "Prefixes", nameof(BeforeLibrarySources)) && Verified(librarySource, "Postfixes", nameof(AfterLibrarySources))
                    && Verified(views, "Prefixes", nameof(BeforeViewSources))
                    && writes.All(nativeWrite => Verified(nativeWrite, "Prefixes", nameof(BeforeWrite))
                        && Verified(nativeWrite, "Postfixes", nameof(AfterWrite)) && Verified(nativeWrite, "Finalizers", nameof(WriteFailed)))
                    && Verified(service, "Prefixes", nameof(BeforeService)) && Verified(service, "Postfixes", nameof(AfterService))
                    && Verified(service, "Finalizers", nameof(ServiceFailed));
                _installed = true; _error = "";
                if (PersonalYouTubeNativeSourceBarrier.Snapshot().Installed)
                {
                    PersonalYouTubeNativeSourceBarrier.InventoryChanged = _access.ScheduleSourceInventory;
                    _access.ScheduleSourceInventory();
                }
            }
            catch (Exception) { _installed = false; _error = "UnverifiedListContract"; }
            return Snapshot();
        }
    }
    private static bool BeforeService(object __1, IRequest __2, ref Task<object> __result, out object? __state)
    {
        __state = null;
        if (PersonalYouTubeJobs.Current?.Remote is { } remote && TryPersonalItem(remote, __1, __2, ref __result))
            return false;
        if (!_subjectDtos.TryGetValue(__1.GetType(), out var subject)) return true;
        var dto = __1.GetType().Name;
        var auth = "none"; var phase = "authorize"; var started = Stopwatch.GetTimestamp(); var scanned = -1; var deniedCount = -1;
        PendingRead? preparationRead=null;
        IDisposable? preparationOwner=null;
        try
        {
            var info = _authorization!.GetAuthorizationInfo(__2);
            var user = info.User;
            string? serviceToken = info.Token;
            if (user == null)
            {
                // Null User alone is not proof of a server key: confirm the
                // token is an active, account-less native API key.
                if (!IsVerifiedServerKey(info.Token)) throw new ResourceNotFoundException("Items not found.");
                serviceToken = info.Token; auth = "serverkey";
            }
            else
            {
                auth = "user";
                if (user.Policy.IsDisabled) throw new ResourceNotFoundException("Items not found.");
            }
            var libraries = __1.GetType().FullName is "Emby.Api.Library.GetVirtualFolders" or "Emby.Api.Library.GetVirtualFoldersResult";
            // These are also the server administrator's library-management
            // routes. Keep that inventory available for management/cleanup;
            // ordinary account discovery always uses the authenticated user.
            // A server key has no account and gets the filtered inventory.
            if(user?.Policy.IsAdministrator == true && libraries) return true;
            Interlocked.Increment(ref _requests);
            phase = "counts-parent";
            if(__1.GetType().FullName == "Emby.Api.Library.GetItemCounts"
                && _countsParent!.GetValue(__1) is string parent && !string.IsNullOrWhiteSpace(parent)
                && _access!.DecideReference(parent, user) == Access.Denied)
            {
                Interlocked.Increment(ref _countParentsDenied);
                throw new ResourceNotFoundException("Items not found.");
            }
            if (__1.GetType().FullName is "Emby.Api.Movies.GetMovieRecommendations" or "Emby.Api.UserLibrary.GetYears" or "Emby.Api.UserLibrary.GetOfficialRatings" or "Emby.Api.UserLibrary.GetPersons"
                && __1.GetType().GetProperty("ParentId")?.GetValue(__1) is string discoveryParent && !string.IsNullOrWhiteSpace(discoveryParent)
                && _access!.DecideReference(discoveryParent, user) == Access.Denied)
                throw new ResourceNotFoundException("Items not found.");
            var playlistRead = __1.GetType().FullName == "Emby.Api.GetPlaylistItems";
            if(__1.GetType().FullName=="Emby.Api.Library.GetAncestors" &&
                _access!.DecideReference((string?)__1.GetType().GetProperty("Id")!.GetValue(__1)??"",user)==Access.Denied)
                throw new ResourceNotFoundException("Items not found.");
            var playlistReference = playlistRead ? __1.GetType().GetProperty("Id")!.GetValue(__1) as string : null;
            if (playlistRead && (string.IsNullOrWhiteSpace(playlistReference) || !_access!.ReferenceExists(playlistReference)
                || _access.DecideReference(playlistReference, user) == Access.Denied))
                throw new ResourceNotFoundException("Items not found.");
            var similar = __1.GetType().FullName == "Emby.Api.Library.GetSimilarItems";
            var seedReference = similar ? __1.GetType().GetProperty("Id")!.GetValue(__1) as string : null;
            if (similar && (string.IsNullOrWhiteSpace(seedReference) || _access!.DecideReference(seedReference, user) == Access.Denied))
                throw new ResourceNotFoundException("Items not found.");
            // The native root Years path enumerates view folders when
            // recursion is omitted, then dereferences their absent years.
            // A root year index is an aggregate over visible content. Use
            // the audited SQL path, including its year/source filters.
            if (__1.GetType().FullName == "Emby.Api.UserLibrary.GetYears"
                && string.IsNullOrEmpty(__1.GetType().GetProperty("ParentId")?.GetValue(__1) as string))
                __1.GetType().GetProperty("Recursive")!.SetValue(__1, true);
            phase = "native-playlists";
            var playlistStart = Stopwatch.GetTimestamp();
            var playlists = _access!.ClassifyNativePlaylists(user, __2.CancellationToken);
            var playlistMs = ElapsedMs(playlistStart);
            phase = "scan";
            var homeFoldersOnly = dto is "GetHomeSections" or "GetUserViews";
            var homeTiles = dto is "GetItems" or "GetSectionItems" or "GetLatestMedia" or "GetResumeItems";
            var requirePersonGraph = dto == "GetPersons" || (user != null && dto == "GetItems"
                && __1.GetType().GetProperty("IncludeItemTypes")?.GetValue(__1) is string types
                && types.Split(',', StringSplitOptions.TrimEntries).Contains("Person", StringComparer.OrdinalIgnoreCase));
            // Keep the owner -> source order through writer handoff. Home
            // requests can share their owner lease while mutations stay exclusive.
            var owner = user?.Id ?? ServiceKeyOwner;
            var leaseTimeout = PersonalYouTubeServiceReferenceGate.LeaseTimeout;
            IDisposable EnterOwner() => (homeFoldersOnly || homeTiles || IsFolderFilter(dto)
                ? PersonalYouTubeTransferLease.TryEnterListRead(_directory!, owner, leaseTimeout, __2.CancellationToken)
                : PersonalYouTubeTransferLease.TryEnterCancellable(_directory!, owner, leaseTimeout, __2.CancellationToken))
                ?? throw new ResourceNotFoundException("Items not found.");
            var inventoryTiming = new PersonalYouTubeNativeAccess.InventoryTiming();
            var (sourceInventory, sourceReader, sourceVersion, sourceExclusions) = _access!.AcquireSourceInventory(
                __2.CancellationToken, EnterOwner, allowExclusions: homeTiles, homeFoldersOnly: homeFoldersOnly,
                requirePersonGraph: requirePersonGraph, timing: inventoryTiming);
            preparationOwner = sourceReader;
            preparationRead = new PendingRead(preparationOwner!, __2.CancellationToken);
            preparationOwner = null;
            BaseItem[] inventory;
            InternalScan.Value++;
            try { inventory = sourceInventory?.Items ?? _library!.GetItemList(new InternalItemsQuery { Recursive = true }); }
            finally { InternalScan.Value--; }
            scanned = inventory.Length;
            var scanMs = ElapsedMs(started);
            phase = "decide";
            // Same per-item rule as PersonalYouTubeNativeAccess.DecideItem, with
            // storage and virtual folders read once for this request.
            IReadOnlyDictionary<long, BaseItem> byId;
            if (sourceInventory != null) byId = sourceInventory.ById;
            else
            {
                var scannedById = new Dictionary<long, BaseItem>(inventory.Length);
                foreach (var item in inventory) scannedById.TryAdd(item.InternalId, item);
                byId = scannedById;
            }
            var context = sourceInventory == null ? _access!.CreateListContext(user, byId)
                : _access!.CreateListContext(user, sourceInventory, sourceExclusions);
            var deniedIds = new HashSet<long>();
            var channelPage = dto == "GetItems" && IsChannelPage(__1, byId);
            var omitPersons = sourceInventory != null && (homeTiles || IsFolderFilter(dto))
                && (channelPage || sourceInventory.PersonGraphPending) && sourceInventory.PersonIds.Count != 0;
            IReadOnlyList<BaseItem> metadata;
            if (sourceInventory != null)
            {
                metadata = omitPersons ? sourceInventory.OtherMetadata : sourceInventory.Metadata;
                deniedIds = context.DeniedSourceIds();
            }
            else
            {
                metadata = inventory.Where(PersonalYouTubeNativeAccess.ListContext.IsMetadata).ToArray();
                foreach (var item in inventory)
                    if (!PersonalYouTubeNativeAccess.ListContext.IsMetadata(item) && context.DecideOrdinary(item) == Access.Denied)
                        deniedIds.Add(item.InternalId);
            }
            var ordinaryMs = ElapsedMs(started) - scanMs;
            phase = "metadata";
            var witnesses = new Dictionary<long, long>();
            var deniedMetadata = context.DeniedMetadata(metadata, __2.CancellationToken, witnesses,
                preferredWitnesses: _access.MetadataHints(user), excludePersons: channelPage, collectPersonWitnesses: false);
            // Person sources already have their versioned topology. Spending
            // bounded link-search hints on those witnesses evicts the Genre/
            // Studio/Tag witnesses and needlessly repeats their full searches.
            _access.RememberMetadataHints(user, witnesses);
            deniedIds.UnionWith(deniedMetadata);
            if (sourceExclusions != null) deniedIds.UnionWith(sourceExclusions);
            // Only a full capture contains the descendants. Never infer
            // emptiness from the shallow home/view snapshot.
            if (homeTiles && sourceInventory != null)
                deniedIds.UnionWith(sourceInventory.EmptyChannelFolders);
            // Apply the signed-in viewer's preference before native paging,
            // including accounts with no personal channels or remote tree.
            if (user != null && (homeTiles || playlistRead || similar || dto is "GetSuggestedItems" or "GetItemCounts"))
            {
                var shorts = sourceInventory?.SharedShortsExclusions ?? YouTubeChannel.SharedShortsExclusions(inventory, byId);
                if (shorts.Length != 0 && HidesShorts(user))
                    deniedIds.UnionWith(shorts);
            }
            var metadataMs = ElapsedMs(started) - scanMs - ordinaryMs;
            // Folder and home sources also have to exclude retired IDs absent
            // from the current inventory. Capture them before filtering so
            // the writer can still reject any later change in authority.
            if (homeFoldersOnly || dto is "GetSectionItems" or "GetMediaFolders"
                or "GetSelectableMediaFolders" or "GetRootFolder" or "GetAncestors")
                deniedIds.UnionWith(_access.DeniedRegisteredIds(user));
            // A dirty source may have been inserted after the capture. Preserve
            // its exclusion even though it has no entry in the snapshot.
            var denied = deniedIds.ToArray();
            deniedCount = denied.Length;
            var scope = new Scope(user, serviceToken, dto, denied, __2, (__1.GetType().FullName == "Emby.Api.GetSuggestedItems" || similar), __1.GetType().FullName == "Emby.Api.UserLibrary.GetTags", libraries);
            if (dto == "GetItems" && user != null && PersonalYouTubeJobs.Current?.Remote is { } catalog)
            {
                scope.PersonalRoot = PreparePersonalRoot(catalog, user, __1, __2, byId, deniedIds);
                if (scope.PersonalRoot != null) __2.Response.AddHeader("Cache-Control", "no-store, private");
            }
            if (omitPersons)
            {
                scope.OmittedPersons = sourceInventory!.PersonIds;
                scope.Coverage = new(denied, scope.OmittedPersons);
                deniedCount += scope.OmittedPersons.Count;
            }
            scope.PreparationRead=preparationRead;
            scope.ForbiddenMetadata = deniedMetadata;
            scope.UnavailablePersonIds = context.UnavailablePersonIds;
            scope.ReferenceAllowed = reference => ReferenceInInventory(reference, byId, deniedIds, scope.OmittedPersons);
            if (dto == "GetSectionItems")
            {
                if (Plugin.Instance?.Options.ShowYouTubeInContinueWatching == true && user != null
                    && __1 is MediaBrowser.Controller.Api.BaseItemsRequest row
                    && (row.UserId == Guid.Empty || row.UserId == user.Id)
                    && RequestMatchesPrincipal(__2, user.Id, user.InternalId, info.Token)
                    && __1.GetType().GetProperty("SectionId")?.GetValue(__1) is string sectionId)
                    scope.ContinueWatching = new ContinueWatchingPage(sectionId, user, byId);
                if (string.Equals(__1.GetType().GetProperty("SectionId")?.GetValue(__1) as string,
                    HomeSectionLayout.CombinedId, StringComparison.OrdinalIgnoreCase))
                {
                    scope.LatestYouTubeParents = YouTubeChannel.LatestVideoParents(inventory, byId, deniedIds);
                    if (__1 is MediaBrowser.Controller.Api.BaseItemsRequest query && user != null
                        && Plugin.Instance?.Options.ShowLatestYouTubeOnHome == true
                        && PersonalYouTubeJobs.Current?.Remote is { } remoteCatalog
                        && remoteCatalog.For(user.Id) is { } tree)
                    {
                        if ((query.UserId != Guid.Empty && query.UserId != user.Id)
                            || !RequestMatchesPrincipal(__2, user.Id, user.InternalId, info.Token))
                            throw new ResourceNotFoundException("Items not found.");
                        scope.PersonalLatest = new PersonalLatestPage(query, remoteCatalog, tree, user, byId);
                    }
                }
                scope.FilterSection = page => FilterSectionPage(page, context,
                    scope.OmittedPersons == null ? deniedIds : scope.AllForbidden.ToHashSet());
            }
            scope.MetadataWitnesses = witnesses;
            scope.SourceStable = _ => context.AuthorityCurrent();
            // GetUserViews can run inside a native read data context. Resolve
            // ownership before that context is held: opening another pooled
            // connection there can deadlock behind a writer draining readers.
            // Match copied identity/source fields, never just an allowed ID.
            var viewSources = inventory.OfType<Folder>().GroupBy(folder => folder.InternalId)
                .Where(group => group.Count() == 1 && !deniedIds.Contains(group.Key))
                .ToDictionary(group => group.Key, group => ViewSource.Capture(group.Single()));
            scope.ViewSourceAllowed = folder => viewSources.TryGetValue(folder.InternalId, out var source) && source.Matches(folder);
            if (sourceInventory != null)
            {
                scope.SourceStable = readFolders => {
                    var current = sourceExclusions == null ? sourceInventory.EpochCurrent(_access!, readFolders)
                        : sourceInventory.CurrentExcept(_access!, sourceVersion, sourceExclusions, readFolders, checkObjects: false);
                    if (!current) { Volatile.Write(ref _lastSourceFailure, "InventoryChanged"); return false; }
                    if(!context.AuthorityCurrent()) { Volatile.Write(ref _lastSourceFailure,"AuthorityChanged"); return false; }
                    return true;
                };
                // Every native object sentinel is still checked immediately
                // before writing, after the source reader lease is acquired.
                // Avoid repeating that whole graph for each intermediate SQL
                // hook while decisions use the inventory's immutable copies.
                scope.FinalTopologyCurrent = () => sourceExclusions == null ? sourceInventory.Current(_access!, false)
                    : sourceInventory.CurrentExcept(_access!, sourceVersion, sourceExclusions, readFolders: false, checkObjects: true);
                scope.SourceVersion = sourceVersion;
            }
            if (homeFoldersOnly)
                scope.HomeRootIds = viewSources.Keys.ToArray();
            if (dto == "GetHomeSections")
            {
                var rootsByGuid = inventory.ToDictionary(item => item.Id, item => item.InternalId);
                // Configured sections can refer to an item outside the root
                // views. Resolve just those references under the source lease.
                var references = new Dictionary<string, (BaseItem Item, ViewSource Source)?>(StringComparer.OrdinalIgnoreCase);
                (BaseItem Item, ViewSource Source)? ResolveHomeReference(string reference)
                {
                    if (references.TryGetValue(reference, out var known)) return known;
                    var item = _access!.AuthorizedHomeReference(reference, user);
                    return references[reference] = item == null ? null : (item, ViewSource.Capture(item));
                }
                scope.ReferenceAllowed = reference => {
                    if (long.TryParse(reference, out var number) && byId.ContainsKey(number)) return !deniedIds.Contains(number);
                    if (Guid.TryParse(reference, out var guid) && rootsByGuid.TryGetValue(guid, out number)) return !deniedIds.Contains(number);
                    return ResolveHomeReference(reference) is { } found && !deniedIds.Contains(found.Item.InternalId);
                };
                scope.HomeItemAllowed = item => {
                    if (deniedIds.Contains(item.InternalId)) return false;
                    if (viewSources.TryGetValue(item.InternalId, out var root)) return root.Matches(item);
                    return ResolveHomeReference(item.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } found
                        && found.Source.Matches(item);
                };
                var sourceStable = scope.SourceStable;
                scope.SourceStable = readFolders => sourceStable(readFolders) && (!readFolders
                    || references.All(pair => pair.Value == null || (_access!.AuthorizedHomeReference(pair.Key, user) is { } latest
                        && pair.Value.Value.Source.Matches(latest))));
                var finalTopology = scope.FinalTopologyCurrent;
                scope.FinalTopologyCurrent = () => finalTopology?.Invoke() != false
                    && references.Values.All(found => found == null || found.Value.Source.Matches(found.Value.Item));
            }
            // Resolve the user's external views before Emby opens its section
            // read transaction. Implicit layouts may omit channels entirely.
            if (user != null && (dto == "GetHomeSections" || scope.LatestYouTubeParents != null)
                && Plugin.Instance?.Options is { ShowLatestYouTubeOnHome: true } homeConfig
                && (YouTubeChannel.HasConfiguredSavedChannels(homeConfig.SavedItems)
                    || PersonalYouTubeJobs.Current?.Remote?.For(user.Id) != null)
                && __1.GetType().GetProperty("IsEditMode")?.GetValue(__1) is not true)
                scope.DefaultLatestRoot = PluginEntryPoint.DefaultLatestRoot(user, __2.CancellationToken);
            if (similar)
            {
                // Artist/album aggregations have separate source/link contracts.
                // Until those are audited, reject these seeds before native DTO creation.
                var seed = inventory.SingleOrDefault(item => item.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture) == seedReference
                    || Guid.TryParse(seedReference, out var guid) && item.Id == guid);
                if (seed == null || seed.GetType().FullName is "MediaBrowser.Controller.Entities.Audio.MusicArtist" or "MediaBrowser.Controller.Entities.Audio.MusicAlbum")
                    throw new ResourceNotFoundException("Items not found.");
                var seedId = seed.InternalId; var seedGuid = seed.Id; var seedType = seed.GetType();
                var seedParent = seed.ParentId; var seedPath = seed.Path;
                scope.SimilarSeedAllowed = actual => actual.InternalId == seedId && actual.Id == seedGuid
                    && actual.GetType() == seedType && actual.ParentId == seedParent && actual.Path == seedPath;
                var stable = scope.SourceStable;
                scope.SourceStable = readFolders => stable(readFolders)
                    && (!readFolders || _access!.DecideReference(seedReference!, user) != Access.Denied);
            }
            if (playlistRead)
            {
                var stable = scope.SourceStable;
                scope.SourceStable = readFolders => {
                    if(!stable(readFolders)) return false;
                    if(readFolders && _access!.DecideReference(playlistReference!,user)==Access.Denied) { Volatile.Write(ref _lastSourceFailure,"PlaylistDenied"); return false; }
                    return true;
                };
            }
            if (!scope.SourceStable(true)) throw new ResourceNotFoundException("Items not found.");
            if(scope.Tags) scope.TagItems = metadata.Where(item => item.GetType().FullName == "MediaBrowser.Controller.Entities.Tag").ToArray();
            __state = new Saved(Current.Value, scope); Current.Value = scope;
            // A server key keeps the request's own subject: native applies its
            // normal key semantics while the exclusions above still apply.
            if(user != null) subject?.SetValue(__1, scope.Libraries ? "" : subject.PropertyType == typeof(Guid) ? (object)user.Id : user.Id.ToString("N"));
            else if(scope.Libraries) subject?.SetValue(__1, "");
            var elapsed = ElapsedMs(started);
            if(elapsed > 1000) Diagnose(dto, "slow-prefix", auth, null, elapsed, scanned, deniedCount,
                FormattableString.Invariant($" scanMs={scanMs:0} ownerLeaseMs={inventoryTiming.OwnerLeaseMs:0} sourceLeaseMs={inventoryTiming.SourceLeaseMs:0} captureWaitMs={inventoryTiming.CaptureWaitMs:0} inventoryBuildMs={inventoryTiming.BuildMs:0} playlistMs={playlistMs:0} playlistWaitMs={playlists.WaitMs} playlists={playlists.Total} detailed={playlists.Detailed} unstable={playlists.Unstable} ordinaryMs={ordinaryMs:0} metadataMs={metadataMs:0} metadataItems={metadata.Count} metadataQueryMs={context.MetadataQueryMs:0} metadataLinkMs={context.MetadataLinkMs:0} metadataSources={context.MetadataSources} metadataLinkReads={context.MetadataLinkReads}"));
            if (Timings.IsEnabled())
                scope.Timing = new ListTiming { Inventory = inventoryTiming, Route = dto, Started = started, ScanMs = scanMs, PlaylistMs = playlistMs, Playlists = playlists,
                    MetadataMs = metadataMs, Prepared = Stopwatch.GetTimestamp() };
            preparationRead=null;
            return true;
        }
        catch (Exception error)
        {
            preparationRead?.Dispose();
            preparationOwner?.Dispose();
            Diagnose(dto, phase, auth, error, ElapsedMs(started), scanned, deniedCount);
            __result = Task.FromException<object>(new ResourceNotFoundException("Items not found.")); return false;
        }
    }
    private static double ElapsedMs(long started) => (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
    private static bool IsVerifiedServerKey(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || _authentications == null) return false;
        var matches = _authentications.Get(new AuthenticationInfoQuery { AccessToken = token, HasUser = false, IsActive = true })?.Items;
        return matches?.Length == 1 && matches[0].UserId == 0 && matches[0].IsActive
            && string.Equals(matches[0].AccessToken, token, StringComparison.Ordinal);
    }
    internal static bool ServerTokenActive(string? token) => IsVerifiedServerKey(token);
    // Sanitized, rate-limited diagnostics: route DTO, phase, auth kind,
    // exception type, timing and counts. Never tokens, IDs, names, paths or
    // exception messages. Gate-generated denials are "denied", others "failed".
    private static void Diagnose(string dto, string phase, string auth, Exception? error, double elapsedMs, int scanned = -1, int denied = -1, string timing = "")
    {
        Volatile.Write(ref _lastDiagnostic,dto+":"+phase+":"+(error?.GetType().Name??"none"));
        try
        {
            var outcome = error == null ? "info" : error is ResourceNotFoundException ? "denied" : "failed";
            var key = dto + "|" + phase + "|" + auth + "|" + outcome + "|" + error?.GetType().Name;
            var now = Stopwatch.GetTimestamp();
            var last = DiagnosticTimes.GetOrAdd(key, 0);
            if (last != 0 && now - last < Stopwatch.Frequency * 60) return;
            DiagnosticTimes[key] = now;
            PluginLog.Write(FormattableString.Invariant(
                $"[YT] Item-list gate {outcome}: dto={dto} phase={phase} auth={auth} error={error?.GetType().Name ?? "-"} elapsedMs={elapsedMs:0} scanned={scanned} denied={denied}{timing}"));
        }
        catch (Exception) { }
    }
    internal static T NativeRead<T>(Func<T> read)
    {
        InternalScan.Value++;
        try { return read(); }
        finally { InternalScan.Value--; }
    }
    internal static BaseItem[] NativeScan(ILibraryManager library, InternalItemsQuery query)
    {
        InternalScan.Value++;
        try { return library.GetItemList(query); }
        finally { InternalScan.Value--; }
    }
    // Tag IDs with a currently visible, non-denied source that links them:
    // the same Genre/Studio/Tag source rule as the prefix. The query uses the
    // prefix result; the result and writer rechecks use a fresh storage
    // snapshot and native parent lookups, never the prefix's decisions.
    private static HashSet<long> VisibleTagIds(Scope scope, bool fresh, HashSet<long>? required = null)
    {
        var tags = required == null ? scope.TagItems : scope.TagItems.Where(item => required.Contains(item.InternalId)).ToArray();
        var all = tags.Select(item => item.InternalId).ToHashSet();
        if (!fresh) { all.ExceptWith(scope.ForbiddenMetadata); return all; }
        InternalScan.Value++;
        var started = Stopwatch.GetTimestamp();
        try
        {
            var hints = all.Where(scope.MetadataWitnesses.ContainsKey).Select(id => scope.MetadataWitnesses[id]).Distinct().ToArray();
            all.ExceptWith(_access!.CreateListContext(scope.User, NoInventory).DeniedMetadata(tags, scope.Request.CancellationToken, preferredSources: hints));
            return all;
        }
        finally
        {
            InternalScan.Value--;
            var elapsed = ElapsedMs(started);
            if(elapsed > 500) Diagnose(scope.Dto, "slow-visible-tags", AuthKind(scope), null, elapsed, scope.TagItems.Length);
        }
    }
    private static readonly IReadOnlyDictionary<long, BaseItem> NoInventory = new Dictionary<long, BaseItem>();
    // Concrete media item types. A query restricted to these cannot return a
    // Genre, Studio or Tag index record, so those IDs are excluded by the
    // query's own type filter and need not be repeated as SQL exclusions.
    private static readonly HashSet<string> MediaTypes = new(StringComparer.Ordinal) {
        "Movie", "Episode", "Series", "Season", "MusicAlbum", "Audio", "AudioBook", "MusicVideo", "Book",
        "Video", "BoxSet", "Trailer", "Photo", "PhotoAlbum", "Playlist" };
    private static void BeforeQuery(InternalItemsQuery __0, MethodBase __originalMethod)
    {
        if (InternalScan.Value == 0 && DeviceCurrent.Value is { } device)
        {
            device.RequireCurrent();
            __0.ExcludeItemIds = (__0.ExcludeItemIds ?? Array.Empty<long>()).Concat(device.Denied).Distinct().ToArray();
        }
        var scope = Current.Value;
        if (scope == null || scope.Libraries || InternalScan.Value != 0) return;
        var gateStart = scope.Timing == null ? 0 : Stopwatch.GetTimestamp();
        if (!scope.Active) throw new ResourceNotFoundException("Expired item-list context.");
        if (scope.SourceStable?.Invoke(false) == false) throw new ResourceNotFoundException("Native sources changed.");
        if (scope.SimilarSeedAllowed != null && (__0.SimilarTo == null || !scope.SimilarSeedAllowed(__0.SimilarTo)))
            throw new ResourceNotFoundException("Items not found.");
        if (scope.User != null) __0.User = scope.User;
        if (__originalMethod.Name == "GetItemsResult")
            scope.ContinueWatching?.BindQuery(__0, scope);
        if (scope.LatestYouTubeParents is { } parents)
            YouTubeChannel.RestrictLatestVideos(__0, parents);
        if (scope.HomeRootIds is { } roots)
        {
            var ids = __0.ItemIds is { Length: > 0 } requested ? requested.Intersect(roots).ToArray() : roots;
            __0.ItemIds = ids.Length == 0 ? new long[] { -1 } : ids;
        }
        // Only plain item queries; Genre/Studio/Tag aggregations return the
        // index records themselves whatever their source type filter is.
        var plainItems = __originalMethod.Name is "GetItemList" or "GetItemIds" or "GetItemsResult";
        var typeExcludesMetadata = plainItems && (scope.ForbiddenMetadata.Count > 0 || scope.OmittedPersons != null)
            && __0.IncludeItemTypes is { Length: > 0 } types && types.All(MediaTypes.Contains);
        IEnumerable<long> forbidden = scope.Forbidden;
        HashSet<long>? excludedByType = null;
        IReadOnlySet<long>? coveredPersons = null;
        if (typeExcludesMetadata)
        {
            coveredPersons = scope.OmittedPersons;
            excludedByType = scope.ForbiddenMetadata;
        }
        else if ((scope.OmittedPersons ?? scope.UnavailablePersonIds) is { Count: > 0 }
            && (plainItems || (IsFolderFilter(scope.Dto)
                && __originalMethod.Name is "GetGenres" or "GetAllGenres" or "GetStudios" or "GetTags" or "GetNameIdPairs")))
        {
            // Without a verified person graph or an authenticated user all
            // people are denied. Exclude that type before counting to avoid
            // sending tens of thousands of IDs to SQL. Keep all denied
            // genres, studios, tags and media as explicit exclusions.
            // Emby gives IncludeItemTypes precedence over ExcludeItemTypes.
            // Preserve every other requested type. An emptied include list
            // means all types to Emby, so force an empty ID selection instead.
            if (__0.IncludeItemTypes is { Length: > 0 } included
                && included.Contains("Person", StringComparer.OrdinalIgnoreCase))
            {
                var remaining = included.Where(t => !string.Equals(t, "Person", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (remaining.Length == 0) __0.ItemIds = new long[] { -1 };
                else __0.IncludeItemTypes = remaining;
            }
            __0.ExcludeItemTypes = (__0.ExcludeItemTypes ?? Array.Empty<string>()).Append("Person").Distinct().ToArray();
            coveredPersons = scope.OmittedPersons;
            excludedByType = scope.UnavailablePersonIds;
        }
        else if (scope.OmittedPersons != null)
        {
            // Aggregations without verified type filtering need the IDs.
            forbidden = scope.AllForbidden;
        }
        if (excludedByType != null) forbidden = forbidden.Where(id => !excludedByType.Contains(id));
        __0.ExcludeItemIds = (__0.ExcludeItemIds ?? Array.Empty<long>()).Concat(forbidden)
            .Concat(_access!.DeniedRegisteredIds(scope.User)).Distinct().ToArray();
        if(scope.Tags && __originalMethod.Name == "GetTags")
        {
            // Native tags are global index records: excluding video IDs
            // does not exclude their tag IDs. Bind the actual metadata query
            // to links from currently visible, authorized native sources.
            var allowed = VisibleTagIds(scope, false);
            var existing = __0.ItemIds;
            if(existing?.Length > 0) allowed.IntersectWith(existing);
            __0.ItemIds = allowed.Count == 0 ? new long[] { -1 } : allowed.ToArray();
            if(scope.TagSourceStable != null) throw new ResourceNotFoundException("Items not found.");
            var query = __0;
            var applied = query.ItemIds.ToArray();
            scope.TagSourceStable = () => query.ItemIds?.SequenceEqual(applied) == true
                && allowed.IsSubsetOf(VisibleTagIds(scope, true, allowed));
        }
        scope.Coverage.RecordWithType(excludedByType == null ? __0.ExcludeItemIds : __0.ExcludeItemIds.Concat(excludedByType),
            coveredPersons);
        if (scope.Timing is { } timing)
        {
            timing.Excluded = Math.Max(timing.Excluded, __0.ExcludeItemIds.Length);
            Interlocked.Add(ref timing.QueryGateTicks, Stopwatch.GetTimestamp() - gateStart);
        }
        Interlocked.Increment(ref _queries);
    }
    private static void BeforeViewSources(ref User __1, ref Folder[] __2)
    {
        if (InternalScan.Value == 0 && DeviceCurrent.Value is { } device)
        {
            device.RequireCurrent();
            __2 = __2.Where(folder => !device.Denied.Contains(folder.InternalId)).ToArray();
        }
        var scope = Current.Value;
        if(scope == null || InternalScan.Value != 0) return;
        if(!scope.Active || __2 == null || scope.SourceStable?.Invoke(false) != true || scope.ViewSourceAllowed == null)
            throw new ResourceNotFoundException("Items not found.");
        if(scope.User != null) __1 = scope.User;
        // Filter the actual source array before view grouping/counts/DTOs.
        // Query exclusions alone do not cover this cached root-folder input.
        var exclusions = scope.AllForbidden.Concat(_access!.DeniedRegisteredIds(scope.User)).ToHashSet();
        // Record exactly the exclusions applied to this source. A newer
        // denial read after filtering must not bless an already-kept folder.
        __2 = __2.Where(folder => !exclusions.Contains(folder.InternalId)
            && scope.ViewSourceAllowed(folder)).ToArray();
        if (scope.SourceStable(false) != true) throw new ResourceNotFoundException("Items not found.");
        scope.Coverage.Record(exclusions);
        Interlocked.Increment(ref _viewSources);
    }
    private sealed record ViewSource(Type Type, Guid Id, long Number, long ParentId, string? Path, string? Name)
    {
        internal static ViewSource Capture(BaseItem item) => new(item.GetType(), item.Id, item.InternalId, item.ParentId, item.Path, item.Name);
        internal bool Matches(BaseItem item) => item.GetType() == Type && item.Id == Id && item.InternalId == Number && item.ParentId == ParentId
            && item.Path == Path && item.Name == Name;
    }
    private static void BeforeLibrarySources(ref User __0)
    {
        var scope = Current.Value;
        if(scope?.Libraries != true || InternalScan.Value != 0) return;
        if(!scope.Active) throw new ResourceNotFoundException("Items not found.");
        // Native user visibility consults this same library inventory. Read
        // the inventory once without that recursive user query, then apply
        // the authenticated account filter to the actual returned sources.
        __0 = null!;
    }
    private static void AfterLibrarySources(ref List<VirtualFolderInfo> __result)
    {
        if (InternalScan.Value == 0 && DeviceCurrent.Value is { } device)
        {
            device.RequireCurrent();
            __result = __result.Where(folder => !long.TryParse(folder.ItemId, out var number) || !device.Denied.Contains(number)).ToList();
        }
        var scope = Current.Value;
        if(scope?.Libraries != true || InternalScan.Value != 0) return;
        if(!scope.Active || __result == null) throw new ResourceNotFoundException("Items not found.");
        var exclusions = scope.AllForbidden.Concat(_access!.DeniedRegisteredIds(scope.User)).ToHashSet();
        // This runs before the service computes total counts and pages. Return
        // a new list so filtering never changes a shared native collection.
        // Access resolution itself reads the native library inventory. Those
        // internal reads must not re-enter this response-source filter.
        InternalScan.Value++;
        try
        {
            __result = __result.Where(folder => !string.IsNullOrWhiteSpace(folder.ItemId)
                && (!long.TryParse(folder.ItemId, out var id) || !exclusions.Contains(id))
                && _access.DecideReference(folder.ItemId, scope.User) != Access.Denied).ToList();
        }
        finally { InternalScan.Value--; }
        scope.Coverage.Record(exclusions);
    }
    private static void AfterService(ref Task<object> __result, object? __state)
    {
        if (__state is not Saved saved) return;
        Current.Value = saved.Previous;
        __result = Finish(__result, saved.Created);
    }
    private static Exception? ServiceFailed(Exception? __exception, object? __state)
    {
        if(__exception == null || __state is not Saved saved) return __exception;
        Diagnose(saved.Created.Dto, "service", AuthKind(saved.Created), __exception, 0);
        if(ReferenceEquals(Current.Value, saved.Created)) Current.Value = saved.Previous;
        saved.Created.Active = false;
        saved.Created.PreparationRead?.Dispose();
        return new ResourceNotFoundException("Items not found.");
    }
    private static string AuthKind(Scope scope) => scope.User != null ? "user" : "serverkey";
    // A server-key result is re-verified so a revoked key cannot finish.
    private static bool StillAuthorized(Scope scope) => scope.User != null
        ? scope.PersonalRoot?.Allowed() != false && scope.PersonalLatest?.Allowed() != false
            && scope.ContinueWatching?.Allowed() != false
            && !scope.User.Policy.IsDisabled && UserTokenActive(scope.ServiceToken,scope.User.InternalId)
        : IsVerifiedServerKey(scope.ServiceToken);
    private static async Task<object> Finish(Task<object> result, Scope scope)
    {
        var phase = "native-result";
        try
        {
            var completed = await result.ConfigureAwait(false);
            if (scope.Timing != null) scope.Timing.Returned = Stopwatch.GetTimestamp();
            // An extension can serve a typed section directly, without
            // invoking any native query. Inspect the actual page, even if
            // the provider also made unrelated library calls.
            if (scope.FilterSection != null && completed is QueryResult<BaseItemDto> page)
            {
                phase = "section-page";
                var visible = scope.FilterSection(page);
                completed = scope.PersonalLatest?.Merge(visible, scope.Request) ?? visible;
                if (scope.ContinueWatching is { Bound: true } resume)
                    completed = resume.Merge(visible, scope);
                scope.Coverage.RecordWithType(scope.Forbidden, scope.OmittedPersons);
            }
            phase = "coverage";
            try
            {
                if (!StillAuthorized(scope) || scope.SourceStable?.Invoke(true) == false || !scope.Coverage.Covers(_access!.DeniedRegisteredIds(scope.User))
                    || scope.Tags && scope.TagSourceStable?.Invoke() != true)
                    throw new ResourceNotFoundException("Items not found.");
            }
            catch (Exception) { throw new ResourceNotFoundException("Items not found."); }
            phase = "writer";
            // Suggestions returns its typed DTO rather than a native writer.
            // Serialize through the native factory before registering the
            // same final writer check used by the other audited list routes.
            if(completed is NameValuePair[] pairs)
                completed = _results!.GetResult(scope.Request, pairs, new Dictionary<string, string>());
            if(completed is QueryResult<BaseItemDto> suggestions)
                completed = _results!.GetResult(scope.Request, suggestions, new Dictionary<string, string>());
            if(scope.Dto is "GetHomeSections" or "GetSelectableMediaFolders" && completed is Array)
                completed=OptimizeFolderArray(scope.Request,completed);
            if(AdditionalQueryDtos.Contains(scope.Dto)&&completed.GetType().FullName!="Emby.Server.Implementations.HttpServer.StreamWriter")
                completed=OptimizeFolderArray(scope.Request,completed);
            if(completed is not null && completed.GetType() == _tagResultType)
                completed = _tagFactory!.Invoke(_results, new object[] { scope.Request, completed, new Dictionary<string, string>() })
                    ?? throw new ResourceNotFoundException("Items not found.");
            if(scope.Libraries && completed is QueryResult<VirtualFolderInfo> libraries)
                completed = _results!.GetResult(scope.Request, libraries, new Dictionary<string, string>());
            else if(scope.Libraries && completed is VirtualFolderInfo[] libraryList)
                completed = _results!.GetResult(scope.Request, libraryList, new Dictionary<string, string>());
            if(completed is null) throw new ResourceNotFoundException("Items not found.");
            RegisterWriterWithSource(completed, scope.User?.Id ?? ServiceKeyOwner, () => StillAuthorized(scope)
                && scope.SourceStable?.Invoke(true) != false
                && scope.Coverage.Covers(_access!.DeniedRegisteredIds(scope.User))
                && (!scope.Tags || scope.TagSourceStable?.Invoke() == true),
                scope.SourceVersion.HasValue ? () => PersonalYouTubeNativeSourceBarrier.EnterRead(scope.SourceVersion.Value) : null,
                scope.SourceStable == null ? null : () => scope.SourceStable(false) && scope.FinalTopologyCurrent?.Invoke()!=false,
                preparedRead:scope.PreparationRead, timing:scope.Timing);
            scope.PreparationRead?.Ready();scope.PreparationRead=null;
            return completed;
        }
        catch (Exception error) { Diagnose(scope.Dto, phase, AuthKind(scope), error, 0); throw; }
        finally { scope.Active = false;scope.PreparationRead?.Dispose(); }
    }
    // Audited direct-reference metadata/download services share the verified
    // native writers and owner lease, with their own access predicate.
    internal static void RegisterWriter(object writer, Guid owner, Func<bool> allowed, bool revocableBody = false)
        => RegisterWriterWithSource(writer, owner, allowed, null, null, revocableBody);
    // Active, non-expired access token of this account (revocation, logout and
    // account deletion all deactivate it).
    // Some native stream DTOs do not expose UserId or DeviceId. A principal
    // authenticated by Emby must still match claims sent on the wire.
    internal static bool RequestMatchesPrincipal(IRequest request, Guid user, long number, string? token)
    {
        var subject = request.QueryString["UserId"];
        if (subject != null && (!Guid.TryParse(subject, out var parsed) || parsed != user)) return false;
        var device = request.QueryString["DeviceId"];
        if (device != null && device != ActiveTokenDevice(token, number)) return false;
        foreach (var name in new[] { "api_key", "X-Emby-Token" })
            if (request.QueryString[name] is string value && value != token) return false;
        var header = request.Headers.Get("X-Emby-Token");
        return header == null || header == token;
    }
    internal static bool UserTokenActive(string? token, long userInternalId)
    {
        if (string.IsNullOrWhiteSpace(token) || _authentications == null || userInternalId <= 0) return false;
        var matches = _authentications.Get(new AuthenticationInfoQuery { AccessToken = token, IsActive = true })?.Items;
        return matches?.Length == 1 && matches[0].IsActive && matches[0].UserId == userInternalId
            && string.Equals(matches[0].AccessToken, token, StringComparison.Ordinal);
    }
    internal static bool UserDeviceTokenActive(string? token, long userInternalId, long deviceId, string reportedDeviceId)
    {
        if (string.IsNullOrWhiteSpace(token) || _authentications == null || userInternalId <= 0 || deviceId <= 0) return false;
        var matches = _authentications.Get(new AuthenticationInfoQuery { AccessToken = token, IsActive = true })?.Items;
        return matches?.Length == 1 && matches[0].IsActive && matches[0].UserId == userInternalId
            && matches[0].DeviceId == deviceId && matches[0].ReportedDeviceId == reportedDeviceId
            && string.Equals(matches[0].AccessToken, token, StringComparison.Ordinal);
    }
    internal static string? ActiveTokenDevice(string? token, long userInternalId)
    {
        if (string.IsNullOrWhiteSpace(token) || _authentications == null || userInternalId <= 0) return null;
        var matches = _authentications.Get(new AuthenticationInfoQuery { AccessToken = token, IsActive = true })?.Items;
        return matches?.Length == 1 && matches[0].IsActive && matches[0].UserId == userInternalId
            && matches[0].DeviceId > 0 && matches[0].AccessToken == token && !string.IsNullOrWhiteSpace(matches[0].ReportedDeviceId)
                ? matches[0].ReportedDeviceId : null;
    }
    private static void RegisterWriterWithSource(object writer, Guid owner, Func<bool> allowed, Func<IDisposable>? sourceLease, Func<bool>? finalSourceCheck, bool revocableBody = false, PendingRead? preparedRead = null, ListTiming? timing = null)
    {
        if (owner == Guid.Empty || writer?.GetType().FullName is not ("Emby.Server.Implementations.HttpServer.StreamWriter" or "Emby.Server.Implementations.HttpServer.FileWriter" or "Emby.Server.Implementations.Services.EmptyHttpResult")
            || !Snapshot().Installed) throw new ResourceNotFoundException("Items not found.");
        var context = new WriterContext(owner, allowed, sourceLease, finalSourceCheck, revocableBody,preparedRead, timing);
        if (!ReferenceEquals(Writers.GetValue(writer, _ => context), context))
            throw new ResourceNotFoundException("Items not found.");
    }
    private static bool BeforeWrite(object __instance, IResponse __0, CancellationToken __1, ref Task __result, out object? __state)
    {
        __state = null;
        if (!Writers.TryGetValue(__instance, out var scope)) return true;
        Interlocked.Increment(ref _writes);
        IDisposable? lease = null;
        try
        {
            lease=scope.PreparedRead?.Take();
            var prepared=lease!=null;
            lease ??= PersonalYouTubeTransferLease.TryEnterCancellable(_directory!, scope.Owner, PersonalYouTubeServiceReferenceGate.LeaseTimeout,__1)
                ?? throw new ResourceNotFoundException("Items not found.");
            if (scope.RevocableBody && scope.SourceLease == null && scope.FinalSourceCheck == null)
            {
                // Check under the owner gate, then release it: a stalled client
                // must not hold back profile deletion; the body stops instead.
                var allowed = scope.Allowed();
                lease.Dispose(); lease = null;
                if (allowed) return true;
            }
            else if (scope.Allowed())
            {
                // Native source validation may perform lazy repository writes.
                // Complete it before taking the source reader lease; then
                // atomically verify its version and repeat only the memory/
                // authority checks, with no native I/O under that lease.
                var reader=prepared?null:scope.SourceLease?.Invoke();
                if(reader!=null) lease=PersonalYouTubeNativeSourceBarrier.Combine(lease,reader);
                if (scope.FinalSourceCheck?.Invoke() != false)
                {
                    if (scope.Timing != null) scope.Timing.Writing = Stopwatch.GetTimestamp();
                    __state = lease;
                    return true;
                }
            }
            Diagnose(__instance.GetType().Name, "write", scope.Owner == ServiceKeyOwner ? "serverkey" : "user", new ResourceNotFoundException("Items not found."), 0);
        }
        catch (Exception error) { Diagnose(__instance.GetType().Name, "write", scope.Owner == ServiceKeyOwner ? "serverkey" : "user", error, 0); }
        scope.PreparedRead?.Dispose();lease?.Dispose();
        Interlocked.Increment(ref _writesDenied);
        DiscardPrivateResult(__instance, __0);
        __result = Task.FromException(new ResourceNotFoundException("Items not found."));
        return false;
    }
    internal static void DiscardPrivateResult(object? result, IResponse? response)
    {
        // Native writers normally dispose their content after writing. A
        // rejected writer never runs; release any already-open source here.
        try
        {
            PersonalYouTubeStaticSourceGate.Discard(result);
            var content = result?.GetType().FullName switch {
                "Emby.Server.Implementations.HttpServer.FileWriter" => _fileContent,
                "Emby.Server.Implementations.HttpServer.StreamWriter" => _streamContent,
                _ => null
            };
            if (content?.GetValue(result) is StreamHandler opened)
            { content.SetValue(result, null); opened.Dispose(); }
        }
        catch (Exception) { }
        // The native handler copies result headers before invoking the writer.
        // Its error path changes the body/status but retains those headers;
        // discard them so an expired result cannot disclose its filename,
        // validators, ranges, or other entity metadata in the denial response.
        // NetCoreResponse exposes a snapshot through Headers and its
        // AddHeader does not remove existing entries. Clear the verified
        // backing HttpResponse header dictionary instead.
        if (response == null) return; // A late result no longer owns the HTTP response.
        var nativeResponse = _nativeResponse!.GetValue(response)!;
        _clearNativeHeaders!.Invoke(_nativeHeaders!.GetValue(nativeResponse), null);
    }
    private static void AfterWrite(object __instance, ref Task __result, object? __state)
    {
        if (__state is IDisposable lease) __result = PersonalYouTubeTransferLease.Complete(__result, lease);
        __result = PersonalYouTubeStaticSourceGate.CompleteWriter(__result, __instance);
        if (Writers.TryGetValue(__instance, out var writer) && writer.Timing is { Writing: > 0 } timing)
            _ = __result.ContinueWith(_ => timing.Complete(), CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private static Exception? WriteFailed(object __instance, Exception? __exception, object? __state)
    {
        if (__exception != null && __state is IDisposable lease) lease.Dispose();
        if (__exception != null) PersonalYouTubeStaticSourceGate.Discard(__instance);
        return __exception;
    }
}
