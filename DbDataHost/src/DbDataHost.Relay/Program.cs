using DbDataKit.Sandbox.Relay;

// dbdatakit-relay <socket> [<target>]: started by the host service in a running container. It listens on the socket and carries each connection made
// to it over its standard input and output to the host, which answers it as that container's service. With a target, it connects each connection
// the host opens to that socket in the container: where the host carries the connections of the service's sandboxed runs, and in the signer's
// container the console's calls to the signer. In a run's own container it is started with no target. It ends when the host closes its standard input or the container ends.
if (args.Length is not (1 or 2))
{
    await Console.Error.WriteLineAsync("usage: dbdatakit-relay <socket path inside the container> [<socket the host's connections go to>]");
    return 2;
}

await using var input = Console.OpenStandardInput();
await using var output = Console.OpenStandardOutput();
return await ContainerRelay.RunAsync(args[0], args.Length == 2 ? args[1] : null, input, output, Console.Error, CancellationToken.None);
