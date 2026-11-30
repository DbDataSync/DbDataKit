using System.Text.Json;
using DbDataKit.Sandbox;

// Reads one request from standard input, sends it to the launcher's socket named by the first argument, and writes the result to standard output.
if (args.Length != 1)
{
    Console.Error.WriteLine("usage: DbDataKit.Sandbox.TestCaller <launcher socket>  (the request on standard input)");
    return 2;
}
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var request = JsonSerializer.Deserialize<SandboxRequest>(Console.In.ReadToEnd(), web)!;
var result = await new SandboxClient(args[0]).RunAsync(request, CancellationToken.None);
Console.Out.Write(JsonSerializer.Serialize(result, web));
return 0;
