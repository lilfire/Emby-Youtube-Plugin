using HarmonyLib;
using System.Reflection;
using System.Reflection.Emit;

namespace Emby.YouTubePlugin.RuntimeAdapters;

// Only the audited fMP4 branch unconditionally reads a video-encoder property
// for a pure audio job. Other callers and the rest of the command builder keep
// their original call, including the normal null exception outside this scope.
public static class AudioHlsAdapter
{
    public static Func<object, bool>? PrivateAudio;
    public static bool CanSkipVideo(object state) => PrivateAudio?.Invoke(state) == true;

    public static IEnumerable<CodeInstruction> GuardAudio(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int index = Enumerable.Range(0, code.Count).Single(i =>
            code[i].opcode == OpCodes.Callvirt && code[i].operand is MethodInfo method
            && method.Name == "get_Codec"
            && method.DeclaringType?.FullName == "Emby.Server.MediaEncoding.Codecs.Common.Types.ConfiguredVideoEncoder");
        if (index < 2 || index + 1 >= code.Count || code[index - 2].opcode != OpCodes.Ldarg_2
            || code[index - 1].opcode != OpCodes.Ldloc_3 || code[index + 1].opcode != OpCodes.Isinst
            || (code[index + 1].operand as Type)?.FullName != "Emby.Server.MediaEncoding.Codecs.VideoCodecs.Encoders.VideoEncoderStreamCopy")
            throw new InvalidOperationException("Unexpected native HLS video codec test.");
        var normal = generator.DefineLabel();
        var check = generator.DefineLabel();
        code[index].labels.Add(normal);
        code[index + 1].labels.Add(check);
        code.InsertRange(index, new[] {
            new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Brtrue, normal),
            new CodeInstruction(OpCodes.Ldarg_2),
            new CodeInstruction(OpCodes.Call, typeof(AudioHlsAdapter).GetMethod(nameof(CanSkipVideo))!),
            new CodeInstruction(OpCodes.Brfalse, normal),
            new CodeInstruction(OpCodes.Pop), new CodeInstruction(OpCodes.Ldnull),
            new CodeInstruction(OpCodes.Br, check)
        });
        return code;
    }
}
