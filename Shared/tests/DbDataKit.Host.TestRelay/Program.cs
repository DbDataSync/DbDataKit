using DbDataKit.Sandbox.Relay;

// dbdatakit-relay <socket> [<target>]: the relay the host service starts in a run's container, as its own relay program does.
if (args.Length is not (1 or 2))
{
    await Console.Error.WriteLineAsync("usage: dbdatakit-relay <socket path inside the container> [<socket the host's connections go to>]");
    return 2;
}

await using var input = Console.OpenStandardInput();
await using var output = Console.OpenStandardOutput();
return await ContainerRelay.RunAsync(args[0], args.Length == 2 ? args[1] : null, input, output, Console.Error, CancellationToken.None);
