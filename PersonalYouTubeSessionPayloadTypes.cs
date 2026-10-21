using System.Reflection;
using System.Reflection.Emit;

namespace Emby.YouTubePlugin;

// Find concrete generic arguments at IL call sites, including anonymous
// payload types. An object instantiation does not cover every native R2R
// instantiation. Open forwarding methods are covered by their closed callers.
internal static class PersonalYouTubeSessionPayloadTypes
{
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!).ToDictionary(code => code.Value);
    internal static Type[] Discover()
        => DiscoverCallSites().SelectMany(site => site.Target.GetGenericArguments()).Where(type => !type.IsValueType).Distinct().ToArray();
    internal sealed record CallSite(MethodInfo Caller, MethodInfo Target);
    internal static CallSite[] DiscoverCallSites()
    {
        var result = new List<CallSite>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(assembly => !assembly.IsDynamic &&
            (assembly.GetName().Name?.StartsWith("Emby.", StringComparison.Ordinal) == true
                || assembly.GetReferencedAssemblies().Any(reference => reference.Name == "MediaBrowser.Controller"))))
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error) { types = error.Types.Where(type => type != null).Cast<Type>().ToArray(); }
            foreach (var type in types)
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var body = method.GetMethodBody()?.GetILAsByteArray();
                if (body == null) continue;
                for (var i = 0; i < body.Length;)
                {
                    var code = Codes[body[i] == 0xfe ? unchecked((short)(0xfe00 | body[i += 1])) : body[i]];
                    i++;
                    if (code.OperandType == OperandType.InlineMethod)
                    {
                        MethodBase? target;
                        try { target = method.Module.ResolveMethod(BitConverter.ToInt32(body, i), type.GetGenericArguments(), method.GetGenericArguments()); }
                        catch (Exception error) when (error is ArgumentException or TypeLoadException or FileNotFoundException or MissingMethodException) { target = null; }
                        if (target is MethodInfo call && call.IsGenericMethod && !call.ContainsGenericParameters
                            && (call.Name.StartsWith("SendMessageTo", StringComparison.Ordinal)
                                && call.DeclaringType?.FullName?.Contains("Session", StringComparison.Ordinal) == true
                                || IsForwarder(call)))
                            result.Add(new(method, call));
                    }
                    i += code.OperandType switch {
                        OperandType.InlineNone => 0,
                        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                        OperandType.InlineVar => 2,
                        OperandType.InlineI8 or OperandType.InlineR => 8,
                        OperandType.InlineSwitch => 4 + checked(4 * BitConverter.ToInt32(body, i)),
                        _ => 4
                    };
                }
            }
        }
        return result.ToArray();
    }
    private static bool IsForwarder(MethodInfo method) => (method.DeclaringType?.FullName, method.Name) is
        ("Emby.Server.Implementations.EntryPoints.ServerEventNotifier", "SendMessageToAdminSessions" or "SendMessageToUserSession")
        or ("Emby.LiveTV.RecordingNotifier", "SendMessage")
        or ("Emby.Server.Implementations.Session.PartyEventNotifier", "Notify");
}
