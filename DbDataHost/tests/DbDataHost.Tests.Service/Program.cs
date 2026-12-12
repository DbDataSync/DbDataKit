using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Secrets.Windows;

// host-test-service serve: opens the secret store in /volume with the key protection a service chooses, stores the secret `probe` when it is not
//   there, reads it back and writes the result to /volume/probe.result (`ok <value>` or `error <why>`), then waits until it is stopped.
// host-test-service key [<service>]: asks the host's endpoint for a key (this container's own, or the one named) and prints `key <bytes>` or the
//   refusal (exit 1).
// host-test-service open <folder>: opens the secret store in <folder> and prints the secret `probe`, or why it cannot (exit 1).
var purpose = "DbDataHostTest"u8.ToArray();
var name = SecretName.Parse("dbdatakit:test:probe:value");
switch (args)
{
    case ["serve"]:
        string result;
        try
        {
            result = "ok " + await Probe.OpenAndReadAsync("/volume", purpose, name, write: true);
        }
        catch (Exception e)
        {
            result = $"error {e.GetType().Name}: {e.Message} {e.InnerException?.Message}";
        }
        await File.WriteAllTextAsync("/volume/probe.result", result);
        using (var stop = new CancellationTokenSource())
        {
            using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c =>
            {
                c.Cancel = true;
                stop.Cancel();
            });
            try
            {
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
        return 0;
    case ["key", ..]:
        try
        {
            var endpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) ?? throw new InvalidOperationException($"{HostApiProtocol.VariableName} is not set");
            var key = HostApiProtocol.GetKey(endpoint, args.Length > 1 ? args[1] : null, TimeSpan.FromSeconds(10));
            Console.WriteLine($"key {key.Length}");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    case ["open", var folder]:
        try
        {
            Console.WriteLine("ok " + await Probe.OpenAndReadAsync(folder, purpose, name, write: false));
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine($"error {e.GetType().Name}: {e.Message}");
            return 1;
        }
    default:
        Console.Error.WriteLine("usage: host-test-service serve | key [<service>] | open <folder>");
        return 2;
}

internal static class Probe
{
    public static async Task<string> OpenAndReadAsync(string folder, byte[] purpose, SecretName name, bool write)
    {
        var store = new EncryptedFileSecretStore(SecretKeys.StoreDirectory(folder), SecretKeys.Open(folder, new SecretKeyOptions(), KeyProtectors.ForService(purpose)));
        if (write && !await store.ExistsAsync(name)) await store.SetAsync(name, SecretValue.From("stored-" + DateTime.UtcNow.Ticks));
        using var value = await store.TryResolveAsync(SecretRef.Parse("secret:" + name)) ?? throw new InvalidOperationException("the secret is not in the store");
        return value.RevealString();
    }
}
