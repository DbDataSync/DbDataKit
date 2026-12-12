using DbDataKit.Sandbox.Relay;

// dbdatakit-relay <socket>: started by the host service in a running service container. It listens on the socket and carries each connection made
// to it over its standard input and output, to the host, which answers it as that container's service; it ends when the host closes its standard
// input or the container ends.
if (args.Length != 1)
{
    await Console.Error.WriteLineAsync("usage: dbdatakit-relay <socket path inside the container>");
    return 2;
}

await using var input = Console.OpenStandardInput();
await using var output = Console.OpenStandardOutput();
return await ContainerRelay.RunAsync(args[0], null, input, output, Console.Error, CancellationToken.None);
