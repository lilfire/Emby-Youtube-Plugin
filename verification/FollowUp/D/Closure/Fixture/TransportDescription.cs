using System.Collections.Concurrent;
using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/DescribeTransports", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class DDescribeTransports : IReturn<object> { }

public sealed partial class FixtureService
{
    public object Get(DDescribeTransports request) => DTransportDescription.Snapshot();
    public object Post(DDescribeTransports request) => DTransportDescription.Install();
}

// Observes result shapes only. No result replacement, body consumption,
// authorization decision, encoder substitution or production state mutation.
internal static class DTransportDescription
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly ConcurrentDictionary<string, object> Results = new();
    private static bool Installed;
    internal static object Install()
    {
        if (Installed) return Snapshot();
        var native = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("Emby.Server.Implementations.Services.ServiceController"))
            .Single(type => type != null)!;
        var original = native.GetMethods(Any).Single(method => method.Name == "Execute" && method.GetParameters().Length == 4);
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "0Harmony");
        var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
        var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
        var harmony = Activator.CreateInstance(harmonyType, "followup-d.transport-shape")!;
        var callback = Activator.CreateInstance(methodType, typeof(DTransportDescription).GetMethod(nameof(AfterExecute), Any)!)!;
        harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5)
            .Invoke(harmony, new object?[] { original, null, callback, null, null });
        Installed = true; return Snapshot();
    }
    private static void AfterExecute(object __1, IRequest __2, ref Task<object> __result)
    {
        var name = __1.GetType().FullName ?? "";
        if (__2.Headers["X-D-Describe"] != "true" || !name.StartsWith("Emby.Server.MediaEncoding.Api.")) return;
        __result = Describe(__result, name);
    }
    private static async Task<object> Describe(Task<object> task, string dto)
    {
        try
        {
            var result = await task.ConfigureAwait(false);
            var type = result.GetType();
            var fields = type.GetFields(Any).Where(field => !field.IsStatic).ToArray();
            var content = fields.Select(field => field.GetValue(result)).OfType<StreamHandler>().SingleOrDefault();
            var bytes = fields.SingleOrDefault(field => field.Name == "SourceBytes")?.GetValue(result);
            var options = fields.SingleOrDefault(field => field.Name == "_options")?.GetValue(result) as IDictionary<string, string>;
            long? length = null;
            try { if (content?.Stream?.CanSeek == true) length = content.Stream.Length; } catch { }
            Results[dto] = new { Dto = dto, Result = type.FullName,
                Fields = fields.Select(field => new { field.Name, Type = field.FieldType.FullName,
                    ValueType = field.GetValue(result)?.GetType().FullName }).ToArray(),
                Properties = type.GetProperties(Any).Select(property => new { property.Name, Type = property.PropertyType.FullName }).ToArray(),
                StreamType = content?.Stream?.GetType().FullName, Seekable = content?.Stream?.CanSeek, Length = length,
                InlineBytes = bytes is ReadOnlyMemory<byte> memory ? memory.Length : (int?)null,
                OptionKeys = options?.Keys.ToArray() };
            return result;
        }
        catch (Exception error)
        {
            Results[dto + "|error"] = new { Dto = dto, ErrorType = error.GetBaseException().GetType().FullName,
                Stack = error.GetBaseException().StackTrace?.Split('\n').Take(12).ToArray() };
            throw;
        }
    }
    internal static object Snapshot() => new { Installed, Results = Results.Values.ToArray() };
}
