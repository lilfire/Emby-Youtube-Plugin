using Mono.Cecil;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using TypeDefinition = Mono.Cecil.TypeDefinition;
using ModuleDefinition = Mono.Cecil.ModuleDefinition;

if (args.Length == 2 && args[0] == "--session-shape")
{
    using var module = ModuleDefinition.ReadModule(args[1]);
    var type = module.Types.Single(type => type.FullName == "MediaBrowser.Controller.Session.SessionInfo");
    Console.WriteLine(JsonSerializer.Serialize(type.Properties.Select(p => new { p.Name, Type = p.PropertyType.FullName,
        Setter = p.SetMethod?.IsPublic, Attributes = p.CustomAttributes.Select(a => a.AttributeType.FullName).ToArray() }),
        new JsonSerializerOptions { WriteIndented = true }));
    return;
}
if (args.Length == 3 && args[0] == "--message-forwarders")
{
    static string Key(MethodReference method) => method.DeclaringType.GetElementType().FullName + "::" + method.Name + "/" + method.Parameters.Count;
    var calls = new List<(string Assembly, string CallerKey, string Caller, string TargetKey, string Target, bool Generic)>();
    foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(args[1]), "*.dll").Where(path =>
        Path.GetFileName(path).StartsWith("Emby.") || Path.GetFileName(path).StartsWith("MediaBrowser.")))
    {
        using var module = ModuleDefinition.ReadModule(file);
        foreach (var type in Flatten(module.Types))
            foreach (var method in type.Methods.Where(method => method.HasBody))
                foreach (var call in method.Body.Instructions.Select(instruction => instruction.Operand).OfType<MethodReference>())
                    calls.Add((Path.GetFileName(file), Key(method), method.FullName, Key(call), call.FullName, call is GenericInstanceMethod));
    }
    var reachable = calls.Where(call => call.TargetKey.Contains("SessionManager::SendMessageTo"))
        .Select(call => call.TargetKey).ToHashSet();
    int previous;
    do
    {
        previous = reachable.Count;
        foreach (var call in calls.Where(call => reachable.Contains(call.TargetKey))) reachable.Add(call.CallerKey);
        // Async generic wrappers forward through generated MoveNext methods.
        foreach (var key in reachable.ToArray())
        {
            var marker = key.IndexOf("/<", StringComparison.Ordinal);
            if (marker < 0) continue;
            var end = key.IndexOf('>', marker + 2);
            if (end < 0) continue;
            var typeName = key[..marker]; var methodName = key[(marker + 2)..end];
            foreach (var call in calls.Where(call => call.TargetKey.StartsWith(typeName + "::" + methodName + "/", StringComparison.Ordinal)))
                reachable.Add(call.TargetKey);
        }
    } while (previous != reachable.Count);
    var result = calls.Where(call => call.Generic && reachable.Contains(call.TargetKey)).Select(call =>
        new { call.Assembly, call.Caller, call.Target }).Distinct().ToArray();
    File.WriteAllText(args[2], JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Audited {result.Length} possible generic message-forwarder calls (name/arity graph; conservative report).");
    return;
}
if (args.Length == 3 && args[0] == "--session-instantiations")
{
    var calls = new List<object>();
    foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(args[1]), "*.dll").Where(path =>
        Path.GetFileName(path).StartsWith("Emby.") || Path.GetFileName(path).StartsWith("MediaBrowser.")))
    {
        using var module = ModuleDefinition.ReadModule(file);
        foreach (var type in Flatten(module.Types))
            foreach (var method in type.Methods.Where(method => method.HasBody))
                foreach (var call in method.Body.Instructions.Select(instruction => instruction.Operand).OfType<GenericInstanceMethod>()
                    .Where(call => call.Name.StartsWith("SendMessageTo") && call.DeclaringType.FullName.Contains("Session")))
                    calls.Add(new { Assembly = Path.GetFileName(file), Caller = method.FullName, Target = call.FullName,
                        Types = call.GenericArguments.Select(argument => argument.FullName).ToArray(),
                        Open = call.GenericArguments.Any(argument => argument.ContainsGenericParameter) });
    }
    File.WriteAllText(args[2], JsonSerializer.Serialize(calls, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Audited {calls.Count} generic session-message call sites.");
    return;
}
if (args.Length is < 2 or > 3) throw new ArgumentException("Native server system directory, output JSON and optional plugin directory required.");
var root = Path.GetFullPath(args[0]);
var output = new List<object>();
IEnumerable<TypeDefinition> Flatten(IEnumerable<TypeDefinition> types) =>
    types.SelectMany(type => new[] { type }.Concat(Flatten(type.NestedTypes)));
var files = Directory.EnumerateFiles(root, "*.dll").Concat(args.Length == 3
    ? Directory.EnumerateFiles(Path.GetFullPath(args[2]), "*.dll") : Array.Empty<string>());
foreach (var file in files.Where(path =>
    Path.GetFileName(path).StartsWith("Emby.") || Path.GetFileName(path).StartsWith("MediaBrowser.")))
{
    ModuleDefinition module;
    try { module = ModuleDefinition.ReadModule(file); }
    catch (BadImageFormatException) { continue; }
    using (module)
    using (var stream = File.OpenRead(file))
    using (var pe = new PEReader(stream))
    {
        var metadata = pe.GetMetadataReader();
        foreach (var type in Flatten(module.Types).Where(type =>
            type.Interfaces.Any(contract => contract.InterfaceType.FullName == "MediaBrowser.Controller.Session.ISessionController") ||
            type.FullName.Contains("Sync") || type.FullName.Contains("LiveStream") ||
            type.FullName.Contains("MediaSource") || type.FullName.Contains("MediaInfoService") || type.FullName.Contains("EncodingJobOptions")
            || type.FullName.Contains("EncodingJobFactory") || type.FullName.Contains("MediaEncoder")
            || type.FullName.Contains("EncodingManager") || type.FullName.Contains("FfmpegRunner") || type.FullName.Contains("ProcessRunnerBase")
            || type.FullName.Contains("HttpResultFactory") || type.FullName.Contains("ProgressiveStreamWriterOptions")
            || type.FullName.Contains("Transcod") || type.FullName.Contains("Progressive") || type.FullName.Contains("EncodingJob") || type.FullName.Contains("BaseStreamingService") || type.FullName.EndsWith(".StreamState")
            || type.FullName.Contains("SubtitleOptions") || type.FullName.Contains("FfmpegManager") || type.FullName.Contains("FfmpegValidator") ||
            type.FullName.Contains("WebSocketConnection") || type.FullName.Contains("SessionManager") ||
            type.FullName.Contains("SessionService") || type.FullName.StartsWith("Emby.Api.Session") || type.FullName.StartsWith("MediaBrowser.Model.Session.") || type.FullName.Contains("PlaystateService") ||
            type.FullName.Contains("SessionContext") || type.FullName.EndsWith(".AuthorizationInfo") || type.FullName.Contains("Authentication") ||
            type.FullName.Contains("RecordingNotifier") || type.FullName.Contains("PartyEventNotifier") || type.FullName.Contains("ServerEventNotifier") ||
            type.FullName == "MediaBrowser.Controller.LiveTv.TimerEventInfo" || type.FullName == "MediaBrowser.Model.Events.GenericEventArgs`1" ||
            type.FullName.StartsWith("Emby.Notifications.") || type.FullName.Contains("ActivityManager") || type.FullName.Contains("ActivityLog") || type.FullName.Contains("LibraryChangedNotifier") ||
            type.FullName.Contains("ContentDirectory") || type.FullName.Contains("HardwareDetection") || type.FullName.Contains("CodecManager") || type.FullName.Contains("CodecProvider") || type.FullName.Contains("ScheduledTaskWorker")
            || type.FullName.Contains("SessionController") || type.FullName.Contains("HttpClientManager") || type.FullName == "MediaBrowser.Common.Net.HttpRequestOptions"
            || type.FullName.Contains("EncodingOptions") || type.FullName == "MediaBrowser.Model.Dlna.StreamInfo"
            || type.FullName == "MediaBrowser.Controller.Session.SessionInfo"))
        {
            output.Add(new { Assembly = Path.GetFileName(file), Type = type.FullName,
                Interfaces = type.Interfaces.Select(contract => contract.InterfaceType.FullName).ToArray(),
                Routes = type.CustomAttributes.Where(attribute => attribute.AttributeType.Name == "RouteAttribute")
                    .Select(attribute => attribute.ConstructorArguments.Select(argument => argument.Value?.ToString()).ToArray()).ToArray(),
                Properties = type.Properties.Select(property => property.FullName).ToArray(),
                Fields = type.Fields.Select(field => field.FullName).ToArray(),
                Methods = type.Methods.Select(method => method.FullName).ToArray() });
            foreach (var method in type.Methods.Where(method => method.HasBody))
            {
                var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken.ToInt32()));
                var bytes = pe.GetMethodBody(definition.RelativeVirtualAddress).GetILBytes()!;
                output.Add(new { Assembly = Path.GetFileName(file), Type = type.FullName,
                    Method = method.FullName, Hash = Convert.ToHexString(SHA256.HashData(bytes)),
                    Parameters = method.Parameters.Select(parameter => new { parameter.Name, Type = parameter.ParameterType.FullName }).ToArray(),
                    method.Body.MaxStackSize, method.Body.InitLocals,
                    Locals = method.Body.Variables.Select(variable => variable.VariableType.FullName).ToArray(),
                    Handlers = method.Body.ExceptionHandlers.Select(handler => new { Kind = handler.HandlerType.ToString(),
                        CatchType = handler.CatchType?.FullName, TryStart = handler.TryStart?.Offset, TryEnd = handler.TryEnd?.Offset,
                        HandlerStart = handler.HandlerStart?.Offset, HandlerEnd = handler.HandlerEnd?.Offset, FilterStart = handler.FilterStart?.Offset }).ToArray(),
                    Instructions = method.Body.Instructions.Select(instruction => instruction.ToString()).ToArray() });
            }
        }
    }
}
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
File.WriteAllText(args[1], JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Audited {output.Count} native contracts; output contains IL and signatures only.");
