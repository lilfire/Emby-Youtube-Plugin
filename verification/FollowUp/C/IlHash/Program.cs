// Prints SHA-256 of IL bodies for methods matching Type::Name in a native DLL.
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using var pe = new PEReader(File.OpenRead(args[0]));
var md = pe.GetMetadataReader();
foreach (var handle in md.TypeDefinitions)
{
    var type = md.GetTypeDefinition(handle);
    var name = md.GetString(type.Namespace) + "." + md.GetString(type.Name);
    if (name != args[1] && !name.StartsWith(args[1] + "+")) continue;
    foreach (var mh in type.GetMethods())
    {
        var method = md.GetMethodDefinition(mh);
        if (md.GetString(method.Name) != args[2] || method.RelativeVirtualAddress == 0) continue;
        var body = pe.GetMethodBody(method.RelativeVirtualAddress);
        Console.WriteLine(name + "::" + args[2] + " " + Convert.ToHexString(SHA256.HashData(body.GetILBytes()!)));
    }
}
