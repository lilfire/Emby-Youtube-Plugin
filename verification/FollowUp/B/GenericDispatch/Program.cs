using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;

var payload = new { ItemsAdded = new[] { "101", "202" }, Stamp = "control" };
var receiver = new Receiver();
var method = typeof(Receiver).GetMethod(nameof(Receiver.SendMessage))!;
var mode = args.FirstOrDefault() ?? "single";
var rows = new List<object>();
async Task Observe(string label, Func<Task> invoke)
{
    receiver.Delivered = false; receiver.Name = ""; Probe.Count = 0; Probe.Correct = false;
    string? error = null;
    try { await invoke(); } catch(Exception exception) { error = exception.GetBaseException().GetType().Name; }
    rows.Add(new { Label = label, Prefix = Probe.Count, CorrectArguments = Probe.Correct, receiver.Delivered, BodyName = receiver.Name, ErrorType = error });
}
void Save()
{
    var report = new { DiagnosticComplete = true, Mode = mode, Harmony = typeof(Harmony).Assembly.GetName().Version?.ToString(),
        Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, Rows = rows, TranspilerInvocations = Probe.Transpiled };
    if(args.Length > 1) File.WriteAllText(args[1], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(JsonSerializer.Serialize(report));
}
if(mode == "transpiler")
{
    var h = new Harmony("b-nongeneric-caller-probe");
    var target = typeof(Probe).GetMethod(nameof(Probe.SendConcrete))!;
    h.Patch(target, transpiler: new HarmonyMethod(typeof(Probe).GetMethod(nameof(Probe.IdentityTyped))!));
    await Observe("non-generic caller with concrete transpiler callback", () => Probe.SendConcrete(receiver, payload));
    Save();
    Environment.ExitCode = Probe.Transpiled == 1 && receiver.Delivered && receiver.Name == "LibraryChanged" ? 0 : 1;
    return;
}
var types = mode == "multiple" ? new[] { typeof(object), typeof(string), payload.GetType(), typeof(Dictionary<string,string>) }
    : mode == "object" ? new[] { typeof(object) } : new[] { payload.GetType() };
var harmony = new Harmony("b-generic-dispatch-repro");
if(mode.Contains("warm")) await receiver.SendMessage("LibraryChanged", "synthetic-message-id", payload, CancellationToken.None);
foreach(var type in types)
    harmony.Patch(method.MakeGenericMethod(type), prefix: new HarmonyMethod(typeof(Probe).GetMethod(nameof(Probe.Before))!));
await Observe("precompiled direct caller", () => receiver.SendMessage("LibraryChanged", "synthetic-message-id", payload, CancellationToken.None));
await Observe("reflective closed generic caller", () => (Task)method.MakeGenericMethod(payload.GetType()).Invoke(receiver,
    new object[] { "LibraryChanged", "synthetic-message-id", payload, CancellationToken.None })!);
await Observe("late compiled generic forwarder", () => Probe.Dispatch(receiver, payload));
Save();

public sealed class Receiver
{
    public bool Delivered; public string Name = "";
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Task SendMessage<T>(string name, string messageId, T data, CancellationToken cancellationToken)
    { Delivered = data != null; Name = name; return Task.CompletedTask; }
}
public static class Probe
{
    public static int Count; public static bool Correct;
    public static int Transpiled;
    public static IEnumerable<CodeInstruction> IdentityTyped(IEnumerable<CodeInstruction> instructions)
    { Transpiled++; foreach(var instruction in instructions) yield return instruction; }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task SendConcrete(Receiver receiver, object payload) => receiver.SendMessage("LibraryChanged", "synthetic-message-id", payload, CancellationToken.None);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task Dispatch<T>(Receiver receiver, T payload) => receiver.SendMessage("LibraryChanged", "synthetic-message-id", payload, CancellationToken.None);
    public static bool Before(object __instance, object[] __args)
    {
        Count++;
        Correct = __instance is Receiver && __args.Length == 4 && __args[0] is string name && name == "LibraryChanged"
            && __args[1] is string messageId && messageId == "synthetic-message-id" && __args[2] != null;
        return true;
    }
}
