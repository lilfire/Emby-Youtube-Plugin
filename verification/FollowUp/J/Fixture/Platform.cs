using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpJ/Platform", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class PlatformControl : IReturn<object>
{
    public string Action { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static bool _copyReached;
    private static void ObserveWrite(FileStream __instance)
    {
        if (__instance.Name.EndsWith("D5Fixture01.mp4", StringComparison.Ordinal)
            && __instance.Name.Split(Path.DirectorySeparatorChar).Contains("media")
            && __instance.Position >= 131072 && !Volatile.Read(ref _copyReached))
        {
            Volatile.Write(ref _copyReached, true);
            Thread.Sleep(TimeSpan.FromSeconds(40));
        }
    }
    private static void ObserveDispatch() { }

    public object Get(PlatformControl request) => new { CopyReached = Volatile.Read(ref _copyReached) };

    public async Task<object> Post(PlatformControl request)
    {
        if (File.ReadAllText(Path.Combine(_paths.DataPath, "followup-j.fixture")) != "isolated-j")
            throw new InvalidOperationException("A disposable J server is required.");
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
        var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
        var native = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Emby.Server.Implementations.Services.ServiceController")).Single(t => t != null)!;
        var execute = native.GetMethods(Any).Single(m => m.Name == "Execute" && m.GetParameters().Length == 4);
        if (request.Action == "Contract")
        {
            var contract = Production("PersonalYouTubeNativeContractHash");
            var bytes = execute.GetMethodBody()!.GetILAsByteArray()!;
            var compare = contract.GetMethod("CanonicalBody", Any)!;
            string Digest() => (string)compare.Invoke(null, new object[] { execute, bytes })!;
            const string expected = "8BA7FF537CD85A04E017952B69ED59468D65F557CCC3D62ACB14CBE24EF4F2CA";
            var valid = Digest() == expected;
            // Compare a detached copy. Never change the running server's IL.
            bytes[0] ^= 1;
            return new { Valid = valid, DriftRejected = Digest() != expected
                && Digest() == Convert.ToHexString(SHA256.HashData(bytes)) };
        }
        if (request.Action == "Probe")
        {
            var path = Path.Combine(_paths.ProgramDataPath, "personal-tools");
            var probe = (Task<string>)Production("PersonalYouTubeToolProcess").GetMethod("ProbeAsync", Any)!
                .Invoke(null, new object[] { Personal, Path.Combine(path, "yt-dlp"), Path.Combine(path, "ffmpeg"),
                    Path.Combine(path, "node"), CancellationToken.None })!;
            try { return new { Available = true, Fingerprint = await probe }; }
            catch (Exception e) when (e.GetType().Name == "PersonalYouTubeJobFailure")
            { return new { Available = false }; }
        }
        if (request.Action is not ("Observe" or "Copy")) throw new ArgumentException();
        var copy = request.Action == "Copy";
        var callback = typeof(FixtureService).GetMethod(copy ? nameof(ObserveWrite) : nameof(ObserveDispatch), Any)!;
        var type = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
        var observer = Activator.CreateInstance(type, callback)!;
        type.GetField("priority")!.SetValue(observer, 900);
        var target = copy ? typeof(FileStream).GetMethod("WriteAsync", new[] { typeof(ReadOnlyMemory<byte>), typeof(CancellationToken) })! : execute;
        harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
            .Invoke(Activator.CreateInstance(harmony, "followup-j.observer"), new object?[] { target, observer, null, null, null });
        return new { Installed = true };
    }
}
