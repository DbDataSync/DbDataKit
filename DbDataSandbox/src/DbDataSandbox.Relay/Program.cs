using DbDataKit.Sandbox.Relay;

// dbdatakit-sandbox-relay <socket> [<target socket>]: started by the sandbox launcher as the first process of a run's container on wslc. Its
// standard input and output carry the run's connections to the launcher, and with a target the connections the launcher opens to that socket in
// the container; it ends when the launcher closes its standard input.
if (args.Length is not (1 or 2))
{
    await Console.Error.WriteLineAsync("usage: dbdatakit-sandbox-relay <socket path inside the container> [<socket path the starter's connections go to>]");
    return 2;
}

await using var input = Console.OpenStandardInput();
await using var output = Console.OpenStandardOutput();
return await ContainerRelay.RunAsync(args[0], args.Length == 2 ? args[1] : null, input, output, Console.Error, CancellationToken.None);
