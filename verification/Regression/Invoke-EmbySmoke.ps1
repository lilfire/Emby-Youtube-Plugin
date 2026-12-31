# Offline smoke check using the managed assemblies shipped with Emby 4.10.1.0.
# No daemon, HTTP listener, external provider, existing account or server data.
# Authentication and storage services are test adapters, not a live Emby session.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PluginPath,
    [Parameter(Mandatory)][string]$ServerSystem
)
$ErrorActionPreference = 'Stop'
$plugin = (Get-Item -LiteralPath $PluginPath).FullName
$system = (Get-Item -LiteralPath $ServerSystem).FullName
$version = (Get-Item -LiteralPath (Join-Path $system 'EmbyServer.dll')).VersionInfo.FileVersion
if ($version -ne '4.10.1.0') { throw 'This regression targets the Windows Emby 4.10.1.0 server binaries.' }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $plugin).Hash
$parent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'bin'))
$null = [IO.Directory]::CreateDirectory($parent)
if ((Get-Item -LiteralPath $parent).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid smoke output directory.' }
$fixture = Join-Path $parent ('offline-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $fixture
try {
    $candidate = Join-Path $fixture 'Emby.YouTubePlugin.dll'
    Copy-Item -LiteralPath $plugin -Destination $candidate
    foreach ($name in 'MediaBrowser.Common','MediaBrowser.Controller','MediaBrowser.Model','Emby.Server.Implementations') {
        Copy-Item -LiteralPath (Join-Path $system "$name.dll") -Destination $fixture
    }
    if ((Get-FileHash -LiteralPath $candidate).Hash -ne $hash) { throw 'Plugin copy changed.' }

    Set-Content -LiteralPath (Join-Path $fixture 'Smoke.csproj') -Encoding UTF8 -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <Reference Include="MediaBrowser.Common" HintPath="MediaBrowser.Common.dll" />
    <Reference Include="MediaBrowser.Controller" HintPath="MediaBrowser.Controller.dll" />
    <Reference Include="MediaBrowser.Model" HintPath="MediaBrowser.Model.dll" />
    <Reference Include="Emby.Server.Implementations" HintPath="Emby.Server.Implementations.dll" />
    <Reference Include="Emby.YouTubePlugin" HintPath="Emby.YouTubePlugin.dll" />
  </ItemGroup>
</Project>
'@
    Set-Content -LiteralPath (Join-Path $fixture 'Program.cs') -Encoding UTF8 -Value @'
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Emby.YouTubePlugin;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Security;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;

var passed = new List<string>();
void Check(string label, bool ok)
{
    if (!ok) throw new InvalidOperationException(label);
    passed.Add(label);
}

var plugin = typeof(Plugin).Assembly;
var assemblyHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(plugin.Location)));
Check("Candidate hash", assemblyHash == args[0]);
Check("Types load with native Emby dependencies", plugin.GetTypes().Contains(typeof(PluginEntryPoint)));
var pages = ((Plugin)RuntimeHelpers.GetUninitializedObject(typeof(Plugin))).GetPages().ToArray();
Check("Settings menus and controllers", pages.Length == 23 && pages.Count(p => p.EnableInMainMenu) == 1 && pages.Count(p => p.EnableInUserMenu) == 1
    && pages.Select(p => p.Name).Distinct().Count() == pages.Length);
foreach (var page in pages)
{
    using var stream = plugin.GetManifestResourceStream(page.EmbeddedResourcePath);
    if (stream is not { Length: > 0 }) throw new InvalidDataException("Missing embedded page");
}
Check("All page resources embedded", pages.Length > 0);

const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
Type Component(string name) => plugin.GetType("Emby.YouTubePlugin." + name, true)!;
// Exercise the plugin compiled against the older SDK with the Home query
// properties and channel types supplied by the installed server assemblies.
var resumeRoot = Component("PersonalYouTubeItemListGate").GetMethod("ResumeRoot", hidden)!;
var youtube = new Channel { InternalId = 100 };
var channels = Stub.For<IChannelManager>((_, _) => throw new NotSupportedException());
var resumeQuery = new InternalItemsQuery {
    Ancestors = new BaseItem[] { youtube }, IsResumable = true, IsHiddenFromResume = false,
    IncludeItemTypes = new[] { "Movie", "Episode" }, IsNextUpQuery = true
};
object? Resume(bool allowed) => resumeRoot.Invoke(null,
    new object[] { resumeQuery, channels, new Func<Folder, bool>(_ => allowed) });
Check("Continue Watching accepts only an authorized YouTube root", Resume(true) == youtube && Resume(false) == null);
resumeQuery.Ancestors = Array.Empty<BaseItem>();
Check("Continue Watching respects excluded libraries", Resume(true) == null);
var harmony = Component("EmbeddedDependencyLoader").GetMethod("LoadHarmonyAssembly", hidden)!.Invoke(null, null) as Assembly;
Check("Embedded Harmony resolves", harmony?.GetType("HarmonyLib.Harmony") != null);
var server = Assembly.Load("Emby.Server.Implementations");
var controller = server.GetType("Emby.Server.Implementations.Services.ServiceController", true)!;
var execute = controller.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
    .Single(m => m.Name == "Execute" && m.ReturnType == typeof(Task<object>)
        && m.GetParameters() is [{ ParameterType: var hostParameter }, { ParameterType: var dto }, { ParameterType: var request }, { ParameterType: var type }]
        && typeof(IHttpServer).IsAssignableFrom(hostParameter) && dto == typeof(object) && request == typeof(IRequest) && type == typeof(Type));
var canonical = Component("PersonalYouTubeNativeContractHash").GetMethod("Canonical", hidden)!;
Check("Dispatcher signature and native IL", (string?)canonical.Invoke(null, new[] { execute }) ==
    "8BA7FF537CD85A04E017952B69ED59468D65F557CCC3D62ACB14CBE24EF4F2CA");
// Install uses only the host type. Do not construct or start the server.
// This subprocess loads the production prefix but no sibling patches.
var guard = Component("PersonalYouTubeDispatchGuard");
var host = RuntimeHelpers.GetUninitializedObject(execute.GetParameters()[0].ParameterType);
guard.GetMethod("Install", hidden)!.Invoke(null, new[] { host, Path.Combine(AppContext.BaseDirectory, "data") });
var patches = harmony!.GetType("HarmonyLib.Harmony")!.GetMethod("GetPatchInfo")!.Invoke(null, new[] { execute });
var prefixes = (System.Collections.IEnumerable)patches!.GetType().GetField("Prefixes")!.GetValue(patches)!;
Check("Production prefix installed on native dispatcher", prefixes.Cast<object>().Any(p =>
    Equals(p.GetType().GetProperty("PatchMethod")!.GetValue(p), guard.GetMethod("BeforeDispatch", hidden))));
Check("Dispatcher refuses incomplete patch set", guard.GetMethod("CompleteInstallation", hidden)!.Invoke(null, null) is false);

var owner = new User { Id = Guid.NewGuid(), InternalId = 1, Policy = new() };
var other = new User { Id = Guid.NewGuid(), InternalId = 2, Policy = new() };
var session = Guid.NewGuid().ToString("N");
var auth = new AuthorizationInfo();
var active = true;
int status = 0;
byte[]? payload = null;
var service = new PersonalYouTubeService(
    Stub.For<IAuthorizationContext>((method, _) => method.Name == "GetAuthorizationInfo" ? auth : throw new NotSupportedException()),
    Stub.For<IApplicationPaths>((method, _) => method.Name == "get_DataPath" ? Path.Combine(AppContext.BaseDirectory, "data") : throw new NotSupportedException()),
    Stub.For<IHttpResultFactory>((method, arguments) => {
        payload = ((ReadOnlyMemory<byte>)arguments[1]!).ToArray();
        if (((IDictionary<string, string>)arguments[3]!)["Cache-Control"] != "no-store, private")
            throw new InvalidOperationException("Missing private cache directive");
        return null;
    }),
    Stub.For<IUserManager>((method, arguments) => method.Name == "GetUserById"
        ? new[] {owner, other}.Single(u => u.Id == Guid.Parse((string)arguments[0]!)) : throw new NotSupportedException()),
    Stub.For<IAuthenticationRepository>((method, arguments) => {
        var query = (AuthenticationInfoQuery)arguments[0]!;
        if (!active || query.AccessToken != session || query.IsActive != true)
            return new QueryResult<AuthenticationInfo> { Items = Array.Empty<AuthenticationInfo>() };
        return new QueryResult<AuthenticationInfo> {
            Items = new[] { new AuthenticationInfo { AccessToken = session, UserId = owner.InternalId, IsActive = true } }
        };
    }));
var response = Stub.For<IResponse>((method, values) => {
    if (method.Name != "set_StatusCode") throw new NotSupportedException();
    status = (int)values[0]!;
    return null;
});
service.Request = Stub.For<IRequest>((method, _) => method.Name switch {
    "get_Response" => response,
    "get_Headers" => Activator.CreateInstance(method.ReturnType),
    _ => throw new NotSupportedException(method.Name)
});

async Task CheckProfile(string label, int expected)
{
    payload = null;
    status = 0;
    await service.Get(new GetPersonalYouTubeProfile());
    using var doc = JsonDocument.Parse(payload!);
    Check(label, status == expected && (status == 200
        ? doc.RootElement.GetProperty("OwnerUserId").GetGuid() == owner.Id
        : !doc.RootElement.TryGetProperty("OwnerUserId", out _)));
}
await CheckProfile("Anonymous denied", 401);
auth.User = owner;
auth.Token = session;
await CheckProfile("Owner allowed", 200);
await service.Get(new GetPersonalYouTubeServerStatus());
Check("Ordinary user cannot read server diagnostics", status == 403);
owner.Policy.IsAdministrator = true;
await service.Get(new GetPersonalYouTubeServerStatus());
using (var diagnostic = JsonDocument.Parse(payload!))
    Check("Administrator sees the incomplete dispatcher", status == 200
        && !diagnostic.RootElement.GetProperty("DispatchVerified").GetBoolean());
owner.Policy.IsAdministrator = false;
auth.User = other;
await CheckProfile("Foreign session denied", 401);
auth.User = owner;
active = false;
await CheckProfile("Revoked session denied", 401);
Console.WriteLine(JsonSerializer.Serialize(new {
    Mode = "Offline native assemblies and simulated authorization", Server = server.GetName().Version!.ToString(),
    PluginSHA256 = assemblyHash, Pages = pages.Length, Checks = passed
}));

public class Stub : DispatchProxy
{
    public IChannel? GetChannelProvider(Channel channel) => channel.InternalId == 100 ? new YouTubeChannel() : null;
    private Func<MethodInfo, object?[], object?> handler = null!;
    public static T For<T>(Func<MethodInfo, object?[], object?> callback) where T : class
    {
        var proxy = Create<T, Stub>();
        ((Stub)(object)proxy).handler = callback;
        return proxy;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => handler(method!, args!);
}
'@
    $project = Join-Path $fixture 'Smoke.csproj'
    $build = & dotnet build $project --source $fixture -c Release -p:NuGetAudit=false --nologo -v:q
    if ($LASTEXITCODE -ne 0) { $build | Write-Host; throw 'Offline fixture build failed.' }
    $runner = Join-Path $fixture 'bin/Release/net8.0/Smoke.dll'
    $report = & dotnet $runner $hash
    if ($LASTEXITCODE -ne 0) { throw 'Offline native assembly smoke checks failed.' }
    if ((Get-FileHash -LiteralPath $plugin).Hash -ne $hash -or (Get-FileHash -LiteralPath $candidate).Hash -ne $hash) {
        throw 'Plugin changed during smoke checks.'
    }
} finally {
    $item = Get-Item -LiteralPath $fixture
    if ($item.Parent.FullName -ne $parent -or $item.Name -notmatch '^offline-[a-f0-9]{32}$' -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $item.FullName -Recurse -Attributes ReparsePoint)) {
        throw 'Unexpected smoke path, refusing cleanup.'
    }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
$report
