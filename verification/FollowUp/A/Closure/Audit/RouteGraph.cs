using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Security.Cryptography;
using System.Text.Json;

// Conservative static call graph. Interface/virtual alternatives are explicit;
// this graph describes potential paths, never claims their runtime execution.
internal static class RouteGraph
{
    internal static void Run(string directory,string output)
    {
        var resolver=new DefaultAssemblyResolver();resolver.AddSearchDirectory(directory);
        var files=new[]{"Emby.Api.dll","Emby.Server.Implementations.dll","MediaBrowser.Controller.dll","Emby.Server.MediaEncoding.dll","MediaBrowser.Model.dll","MediaBrowser.Common.dll","EmbyServer.dll"}
            .Select(f=>Path.Combine(directory,f)).Where(File.Exists).ToArray();
        var modules=files.Select(f=>ModuleDefinition.ReadModule(f,new ReaderParameters{AssemblyResolver=resolver})).ToArray();
        try {
            IEnumerable<TypeDefinition> Flatten(IEnumerable<TypeDefinition> values)=>values.SelectMany(t=>new[]{t}.Concat(Flatten(t.NestedTypes)));
            var types=modules.SelectMany(m=>Flatten(m.Types)).ToArray();
            var methods=types.SelectMany(t=>t.Methods).ToArray();
            var byName=methods.ToLookup(m=>m.Name);
            var knownModules=modules.Select(m=>m.Name).ToHashSet();
            var nodes=new Dictionary<string,object>();
            var pending=new Queue<MethodDefinition>();
            var enqueued=new HashSet<string>();
            string Key(MethodDefinition m)=>m.Module.Name+":"+m.FullName;
            void Enqueue(MethodDefinition method){if(knownModules.Contains(method.Module.Name)&&enqueued.Add(Key(method)))pending.Enqueue(method);}
            MethodDefinition? Resolve(MethodReference method){try{return method.Resolve();}catch(AssemblyResolutionException){return null;}catch(ResolutionException){return null;}}
            bool Subtype(TypeDefinition t,string target,HashSet<string>? seen=null) {
                seen??=new();if(!seen.Add(t.FullName))return false;
                if(t.FullName==target)return true;
                foreach(var reference in t.Interfaces.Select(i=>i.InterfaceType).Concat(t.BaseType==null?Array.Empty<TypeReference>():new[]{t.BaseType})) {
                    if(reference.FullName==target)return true;
                    try{if(reference.Resolve() is TypeDefinition parent && knownModules.Contains(parent.Module.Name)&&Subtype(parent,target,seen))return true;}catch(AssemblyResolutionException){}catch(ResolutionException){}
                }
                return false;
            }
            var subtypeCache=new Dictionary<(string,string),bool>();
            bool IsSubtype(TypeDefinition type,string name){var pair=(type.FullName,name);if(!subtypeCache.TryGetValue(pair,out var value))subtypeCache[pair]=value=Subtype(type,name);return value;}
            var routeRows=new List<object>();
            foreach(var type in types)foreach(var route in type.CustomAttributes.Where(a=>a.AttributeType.Name=="RouteAttribute")) {
                var roots=methods.Where(m=>m.Parameters.Count==1 && m.Parameters[0].ParameterType.FullName==type.FullName && m.Name is "Get" or "Post" or "Delete" or "Put" or "Head" or "Any").ToArray();
                foreach(var root in roots)Enqueue(root);
                routeRows.Add(new{DTO=type.FullName,Route=route.ConstructorArguments.FirstOrDefault().Value?.ToString(),Verbs=route.ConstructorArguments.Skip(1).FirstOrDefault().Value?.ToString(),Handlers=roots.Select(Key).ToArray()});
            }
            // Dispatch and response writing happen outside a route handler's
            // own call tree. Capture those native roots explicitly as well.
            var pipelineTypes=new HashSet<string>{
                "Emby.Server.Implementations.Services.ServiceController",
                "Emby.Server.Implementations.HttpServer.HttpListenerHost",
                "Emby.Server.Implementations.HttpServer.HttpResultFactory",
                "Emby.Server.Implementations.HttpServer.StreamWriter",
                "Emby.Server.Implementations.HttpServer.FileWriter",
                "Emby.Server.Implementations.Services.EmptyHttpResult",
                "Emby.Server.Implementations.HttpServer.KestrelHost.NetCoreResponse"
            };
            var pipeline=methods.Where(m=>pipelineTypes.Contains(m.DeclaringType.FullName)).ToArray();
            foreach(var method in pipeline)Enqueue(method);
            while(pending.Count>0) {
                var method=pending.Dequeue();var calls=new List<object>();
                if(method.HasBody)foreach(var instruction in method.Body.Instructions.Where(i=>i.Operand is MethodReference && i.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn)) {
                    var reference=(MethodReference)instruction.Operand;var definition=Resolve(reference);
                    if(definition!=null)Enqueue(definition);
                    var alternatives=definition!=null && (definition.IsVirtual || definition.DeclaringType.IsInterface)
                        ?byName[definition.Name].Where(m=>!m.IsAbstract && m.Parameters.Select(p=>p.ParameterType.FullName).SequenceEqual(definition.Parameters.Select(p=>p.ParameterType.FullName)) && IsSubtype(m.DeclaringType,definition.DeclaringType.FullName)).ToArray()
                        :Array.Empty<MethodDefinition>();
                    foreach(var alternative in alternatives)Enqueue(alternative);
                    calls.Add(new{instruction.Offset,Opcode=instruction.OpCode.Name,Target=reference.FullName,Resolved=definition==null?null:Key(definition),DispatchCandidates=alternatives.Select(Key).ToArray(),Boundary=definition==null||!knownModules.Contains(definition.Module.Name)});
                }
                var stateMethods=new List<string>();
                foreach(var state in method.CustomAttributes.Where(a=>a.AttributeType.Name is "AsyncStateMachineAttribute" or "IteratorStateMachineAttribute")) {
                    var type=(TypeReference)state.ConstructorArguments[0].Value;
                    var move=type.Resolve().Methods.SingleOrDefault(m=>m.Name=="MoveNext");
                    if(move!=null){Enqueue(move);stateMethods.Add(Key(move));}
                }
                nodes.Add(Key(method),new{Method=method.FullName,Assembly=method.Module.Name,method.HasBody,StateMachines=stateMethods,Calls=calls});
            }
            var report=new{Scope="Conservative transitive native IL graph, including compiler state machines and explicit interface/virtual candidates. PipelineRoots separately capture native dispatcher/factory/writers outside route-handler call trees. External boundaries remain explicit. Runtime source/factory/writer execution requires independent HTTP evidence.",Assemblies=files.ToDictionary(f=>Path.GetFileName(f)!,f=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))),Routes=routeRows,PipelineRoots=pipeline.Select(Key).ToArray(),Nodes=nodes};
            File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine(JsonSerializer.Serialize(new{Routes=routeRows.Count,Nodes=nodes.Count}));
        } finally {foreach(var module in modules)module.Dispose();resolver.Dispose();}
    }
}
