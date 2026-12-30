using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Emby.YouTubePlugin.RuntimeAdapters;

// Loaded from the plugin's embedded resource after Harmony is resolved.
// A concrete callback signature also survives Harmony patch readback/rebuild.
public static class EventAdapter
{
    public static Func<MethodInfo, MethodInfo?>? Redirect;
    public static Func<MethodInfo, MethodInfo?>? SessionRedirect;
    public static Func<MethodInfo, MethodInfo?>? GlobalRedirect;
    public static Func<MethodInfo, MethodInfo?>? LiveRedirect;
    public static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        if (Redirect == null && SessionRedirect == null && GlobalRedirect == null && LiveRedirect == null)
            throw new InvalidOperationException("Event adapter not initialized.");
        foreach (var instruction in instructions)
        {
            if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt)
                && instruction.operand is MethodInfo target && (Redirect?.Invoke(target) ?? SessionRedirect?.Invoke(target) ?? GlobalRedirect?.Invoke(target) ?? LiveRedirect?.Invoke(target)) is MethodInfo replacement)
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }
            yield return instruction;
        }
    }
}
