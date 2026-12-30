using Mono.Cecil;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using ModuleDefinition = Mono.Cecil.ModuleDefinition;

if (args.Length is < 2 or > 3 || args.Length == 3 && args[2] != "--all")
    throw new ArgumentException("Native system directory, fresh output and optional --all required.");
var all = args.Length == 3;
var directory = Path.GetFullPath(args[0]);
if (File.Exists(args[1])) throw new IOException("Preserve prior native audit.");
var output = new List<object>();
IEnumerable<Mono.Cecil.TypeDefinition> Flatten(IEnumerable<Mono.Cecil.TypeDefinition> types)
    => types.SelectMany(type => new[] { type }.Concat(Flatten(type.NestedTypes)));
var assemblies = all ? Directory.EnumerateFiles(directory, "*.dll").Select(Path.GetFileName)
    .Where(name => name != null && (name.StartsWith("Emby.", StringComparison.Ordinal)
        || name.StartsWith("MediaBrowser.", StringComparison.Ordinal) || name == "EmbyServer.dll")).Select(name => name!).ToArray()
    : new[] { "Emby.Server.MediaEncoding.dll", "Emby.Server.Implementations.dll", "MediaBrowser.Controller.dll", "Emby.Api.dll" };
foreach (var name in assemblies)
{
    var path = Path.Combine(directory, name);
    using var module = ModuleDefinition.ReadModule(path);
    using var file = File.OpenRead(path);
    using var pe = new PEReader(file);
    var metadata = pe.GetMetadataReader();
    foreach (var type in Flatten(module.Types).Where(type => all || type.FullName.StartsWith("Emby.Server.MediaEncoding.Api.")
        || type.FullName.StartsWith("MediaBrowser.Controller.MediaEncoding.")
        || type.FullName is "MediaBrowser.Controller.Net.StaticResultOptions" or "MediaBrowser.Controller.Net.StaticFileResultOptions"
            or "Emby.Api.Library.GetDownload" or "Emby.Api.Library.LibraryService"
        || type.FullName.StartsWith("Emby.Server.MediaEncoding.Encoder.EncodingJob")
        || type.FullName.StartsWith("Emby.Server.Implementations.ScheduledTasks.PluginUpdateTask")
        || type.FullName.StartsWith("Emby.Server.Implementations.ScheduledTasks.SystemUpdateTask")
        || type.FullName.Contains("HttpResultFactory") || type.FullName.Contains("ProgressiveStreamWriter")
        || type.FullName == "Emby.Server.Implementations.HttpServer.FileWriter" || type.FullName.StartsWith("Emby.Server.Implementations.HttpServer.FileWriter/")))
    {
        output.Add(new { Assembly = name, Type = type.FullName, Base = type.BaseType?.FullName,
            Attributes = type.CustomAttributes.Select(attribute => new {
                Type = attribute.AttributeType.FullName,
                Arguments = attribute.ConstructorArguments.Select(argument => argument.Value?.ToString()).ToArray(),
                Properties = attribute.Properties.Select(property => new { property.Name, Value = property.Argument.Value?.ToString() }).ToArray()
            }).ToArray(),
            Routes = type.CustomAttributes.Where(attribute => attribute.AttributeType.Name == "RouteAttribute")
                .Select(attribute => attribute.ConstructorArguments.Select(argument => argument.Value?.ToString()).ToArray()).ToArray(),
            Properties = type.Properties.Select(property => new { property.Name, Type = property.PropertyType.FullName, Writable = property.SetMethod != null }).ToArray(),
            Fields = type.Fields.Select(field => field.FullName).ToArray() });
        foreach (var method in type.Methods.Where(method => method.HasBody))
        {
            var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken.ToInt32()));
            output.Add(new { Assembly = name, Type = type.FullName, Method = method.FullName,
                Hash = Convert.ToHexString(SHA256.HashData(pe.GetMethodBody(definition.RelativeVirtualAddress).GetILBytes()!)),
                Instructions = method.Body.Instructions.Select(instruction => instruction.ToString()).ToArray(),
                Locals = method.Body.Variables.Select(variable => variable.VariableType.FullName).ToArray(),
                ExceptionHandlers = method.Body.ExceptionHandlers.Select(handler => new {
                    Kind = handler.HandlerType.ToString(), CatchType = handler.CatchType?.FullName,
                    TryStart = handler.TryStart?.Offset, TryEnd = handler.TryEnd?.Offset,
                    HandlerStart = handler.HandlerStart?.Offset, HandlerEnd = handler.HandlerEnd?.Offset,
                    FilterStart = handler.FilterStart?.Offset
                }).ToArray() });
        }
    }
}
File.WriteAllText(args[1], JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Audited {output.Count} native transport contracts; signatures and IL only.");
