using DbDataKit.Sandbox.Relay;

// dbdatakit-sandbox-relay <socket>: started by the sandbox launcher as the first process of a run's container on wslc. Its standard input and
// output carry the run's connections to the launcher; it ends when the launcher closes its standard input.
if (args.Length != 1)
{
    await Console.Error.WriteLineAsync("usage: dbdatakit-sandbox-relay <socket path inside the container>");
    return 2;
}

await using var input = Console.OpenStandardInput();
await using var output = Console.OpenStandardOutput();
return await ContainerRelay.RunAsync(args[0], input, output, Console.Error, CancellationToken.None);
