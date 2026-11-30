using System.Text.Json;
using DbDataKit.Sandbox;

// Reads one request from standard input and runs it through the launcher's socket, as a service in a container does: it writes in.txt into the
// run's folder before the start, then prints the result, the run's out.txt, and whether the folder is gone a while after the run is closed.
if (args.Length != 2)
{
    Console.Error.WriteLine("usage: DbDataKit.Sandbox.TestCaller <launcher socket> <launcher root>  (the request on standard input)");
    return 2;
}
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var request = JsonSerializer.Deserialize<SandboxRequest>(Console.In.ReadToEnd(), web)!;
string folder;
await using (var run = await new SandboxClient(args[0], args[1]).CreateRunAsync(request, CancellationToken.None))
{
    folder = run.Folder;
    File.WriteAllText(Path.Combine(folder, "in.txt"), " and the input");
    var result = await run.StartAsync(CancellationToken.None);
    Console.Out.WriteLine(JsonSerializer.Serialize(result, web));
    Console.Out.WriteLine(File.ReadAllText(Path.Combine(folder, "out.txt")));
}
for (var i = 0; i < 100 && Directory.Exists(folder); i++) await Task.Delay(100);
Console.Out.WriteLine(Directory.Exists(folder) ? "kept" : "deleted");
return 0;
