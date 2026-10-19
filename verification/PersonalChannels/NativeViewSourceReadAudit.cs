using System.Reflection;
using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace PersonalChannelsFixture;

[Route("/PersonalChannelsFixture/NativeViewSourceReadAudit", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class NativeViewSourceReadAudit : IReturn<object>
{
    public long RootKey { get; set; }
    public string ReplaceField { get; set; } = "";
}

public sealed partial class FixtureService
{
    public object Get(NativeViewSourceReadAudit request) => ViewSourceReadAudit.Snapshot();
    public object Post(NativeViewSourceReadAudit request)
    {
        if (request.ReplaceField.Length != 0 && (_library.GetItemById(request.RootKey)?.Name != "Private Native Fixture a"
            || request.ReplaceField is not ("Id" or "ParentId" or "Path" or "Name" or "InternalId")))
            throw new ArgumentException("Only synthetic A view-source substitution is permitted");
        return ViewSourceReadAudit.Install(_library, request.RootKey, request.ReplaceField);
    }
}

// Fail deterministically if the production filter opens another native read
// inside GetUserViews' existing context. Never bypass native I/O or authorize
// any item. Priorities bracket only the production prefix (800), not the native
// method body. The normal server context and HTTP writer still run.
internal static class ViewSourceReadAudit
{
    [ThreadStatic] private static bool Watching;
    [ThreadStatic] private static Folder? Injected;
    private static bool Installed;
    private static long Calls, NestedReads;
    private static long RootKey, Substitutions;
    private static string ReplaceField = "";
    private static bool LastSubstitutionFiltered;
    private static bool LastFieldChanged;
    private static Func<bool>? ProductionFilterActive;
    private static readonly object Gate = new();
    internal static object Install(ILibraryManager library, long rootKey, string replaceField)
    {
        lock (Gate)
        {
            RootKey = rootKey; ReplaceField = replaceField;
            if (Installed) return Snapshot();
            var production = AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == "Emby.YouTubePlugin")
                .GetType("Emby.YouTubePlugin.PersonalYouTubeItemListGate", true)!;
            var current = production.GetField("Current", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var internalScan = production.GetField("InternalScan", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            ProductionFilterActive = () => current.GetType().GetProperty("Value")!.GetValue(current) != null
                && (int)internalScan.GetType().GetProperty("Value")!.GetValue(internalScan)! == 0;
            var viewType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("Emby.Server.Implementations.Library.UserViewManager"))
                .Single(type => type != null)!;
            var views = viewType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(method => method.Name == "GetUserViews" && method.GetParameters().Length == 5);
            var harmony = new Harmony("isolated-view-source-read-audit");
            harmony.Patch(views, prefix: new HarmonyMethod(typeof(ViewSourceReadAudit), nameof(Start)) { priority = 900 },
                finalizer: new HarmonyMethod(typeof(ViewSourceReadAudit), nameof(FinalizeWindow)));
            harmony.Patch(views, prefix: new HarmonyMethod(typeof(ViewSourceReadAudit), nameof(End)) { priority = 700 });
            foreach (var method in library.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(method => method.Name is "GetItemById" or "GetVirtualFolders" or "GetCollectionFolders"))
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(ViewSourceReadAudit), nameof(NativeRead)) { priority = 1000 });
            Installed = true;
            return Snapshot();
        }
    }
    private static void Start(ref Folder[] __2, out bool __state)
    {
        __state = Watching;
        if (ProductionFilterActive?.Invoke() != true) return;
        lock (Gate)
        {
            if (ReplaceField.Length != 0 && __2.Any(folder => folder.InternalId == RootKey))
            {
                __2 = __2.Select(folder => {
                    if (folder.InternalId != RootKey) return folder;
                    var copy = (Folder)Activator.CreateInstance(folder.GetType())!;
                    copy.InternalId = folder.InternalId; copy.Id = folder.Id; copy.ParentId = folder.ParentId;
                    copy.Path = folder.Path; copy.Name = folder.Name;
                    switch (ReplaceField)
                    {
                        case "Id": copy.Id = Guid.NewGuid(); break;
                        case "ParentId": copy.ParentId = long.MaxValue; break;
                        case "Path": copy.Path += ".isolated-substitution"; break;
                        case "Name": copy.Name = "IsolatedSubstitutedPrivateRoot"; break;
                        case "InternalId": copy.InternalId = long.MaxValue; break;
                    }
                    LastFieldChanged = ReplaceField switch {
                        "Id" => copy.Id != folder.Id, "ParentId" => copy.ParentId != folder.ParentId,
                        "Path" => copy.Path != folder.Path, "Name" => copy.Name != folder.Name,
                        "InternalId" => copy.InternalId != folder.InternalId, _ => false };
                    Injected = copy;
                    return copy;
                }).ToArray();
                ReplaceField = "";
                Interlocked.Increment(ref Substitutions);
            }
        }
        Watching = true;
        Interlocked.Increment(ref Calls);
    }
    private static void End(Folder[] __2)
    {
        if (Injected != null) LastSubstitutionFiltered = !__2.Any(folder => ReferenceEquals(folder, Injected));
        Watching = false;
    }
    private static Exception? FinalizeWindow(Exception? __exception, bool __state)
    {
        Watching = __state;
        Injected = null;
        return __exception;
    }
    private static void NativeRead()
    {
        if (!Watching) return;
        Interlocked.Increment(ref NestedReads);
        throw new InvalidOperationException("Nested native read in isolated view-source audit");
    }
    internal static object Snapshot() => new { Installed, Calls = Interlocked.Read(ref Calls), NestedReads = Interlocked.Read(ref NestedReads), Substitutions = Interlocked.Read(ref Substitutions), LastSubstitutionFiltered, LastFieldChanged };
}
