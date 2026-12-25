using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host.Tests;

/// <summary>
/// <c>dbdatakit key rotate</c> without a container platform: each service's store is a real secret store whose key ring is wrapped with the key the
/// host API gives it, served on a socket of the test's own, and a service is "rewrapped" as its <c>secret rewrap-keys</c> does it in a container the
/// rotation serves with the new key and the old one.
/// </summary>
public sealed class HostKeyRotationTests : IDisposable
{
    // short: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("hkr-").FullName;
    private readonly CancellationTokenSource stop = new();

    public void Dispose()
    {
        stop.Cancel();
        Directory.Delete(root, recursive: true);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly string[] Names = ["console", "runner"];

    private static IReadOnlyList<HostedService> Services() =>
    [
        new HostedService(DbDataKit.Hosting.Startup.SuiteServices.Console, "console:1", []),
        new HostedService(DbDataKit.Hosting.Startup.SuiteServices.Runner, "runner:1", []),
    ];

    // a service's store as its container opens it: a key ring wrapped with the key the endpoint gives, a fresh process each time
    private EncryptedFileSecretStore Open(string service, string endpoint)
    {
        var ring = new KeyRing(Path.Combine(root, service, "secrets", "keys"), new HostKeyProtector(endpoint, "purpose"u8));
        ring.EnsureActiveKey();
        return new(Path.Combine(root, service, "secrets"), ring);
    }

    // the host service's own endpoint for each service, as `serve` gives it, and one the rotation's containers get
    private string Serve(HostApi api, string service, string name) => HostApiSocket.Serve(api, service, Path.Combine(root, name + ".sock"), stop.Token);

    private static async Task<string> ReadAsync(EncryptedFileSecretStore store, string name)
    {
        using var value = await store.TryResolveAsync(SecretRef.Parse("secret:" + name));
        return value!.RevealString();
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task After_a_rotation_every_service_reads_its_secrets_a_stop_halfway_leaves_every_ring_readable_and_the_old_key_is_gone()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var master = new HostMasterKey(Path.Combine(root, "host-keys"));
        master.Ensure();
        var serve = new HostApi(master.ServiceKey) { OtherKey = master.OtherServiceKey, MasterKeyRotated = () => master.ReadRotation().LastRotated };
        var rewrapApi = new HostApi(s => master.RewrapKeys(s).Key) { OtherKey = s => master.RewrapKeys(s).Other };
        var endpoints = Names.ToDictionary(n => n, n => Serve(serve, n, n));
        var rewrapEndpoints = Names.ToDictionary(n => n, n => Serve(rewrapApi, n, n + "-rw"));
        foreach (var name in Names)
        {
            using var value = SecretValue.From("value of " + name);
            await Open(name, endpoints[name]).SetAsync(SecretName.Parse($"dbdatakit:{name}:state:one"), value, Cancel);
        }
        var oldId = master.ReadRotation().Running?.From ?? Directory.GetFiles(Path.Combine(root, "host-keys"), "*.key").Select(Path.GetFileNameWithoutExtension).Single()!;

        // the first run rewraps the console and stops at the runner, whose rewrap fails
        var failRunner = true;
        Task<string?> Rewrap(HostedService service, Action rewrapped, CancellationToken cancel)
        {
            if (service.Name == "runner" && failRunner) return Task.FromResult<string?>("`dbdatakit-runner secret rewrap-keys` exited with 2: unknown command 'rewrap-keys'");
            Open(service.Name, rewrapEndpoints[service.Name]).RewrapKeys();
            rewrapped();
            return Task.FromResult<string?>(null);
        }
        var first = await new HostKeyRotation(master, Services(), (_, _) => Task.FromResult(true), Rewrap).RunAsync(Cancel);
        Assert.Null(first.Finished);
        Assert.Equal([true, false], first.Steps.Select(s => s.Rewrapped));
        Assert.Contains("unknown command", first.Steps[1].Note);

        // halfway: each service started again opens its ring and reads its secrets; the console's is under the new key, the runner's under the old
        foreach (var name in Names) Assert.Equal("value of " + name, await ReadAsync(Open(name, endpoints[name]), $"dbdatakit:{name}:state:one"));
        var key = serve.Answer("runner", """{"api":2,"call":"key"}""");
        Assert.NotNull(key["other"]);
        Assert.Equal(Convert.ToBase64String(master.ServiceKey("runner")), key["key"]!.GetValue<string>());
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "host-keys"), "*.key").Length);
        Assert.Throws<HostSettingsException>(() => master.ImportAsync("unused", SecretValue.From("a passphrase long enough"), Cancel).GetAwaiter().GetResult());

        // the next run goes on with the runner only, and finishes
        failRunner = false;
        var second = await new HostKeyRotation(master, Services(), (_, _) => Task.FromResult(true), Rewrap).RunAsync(Cancel);
        Assert.True(second.Resumed);
        Assert.Equal(first.To, second.To);
        Assert.NotNull(second.Finished);

        // every service opens its ring with the new key alone, the old master key is gone, and the date is told to the console's container
        foreach (var name in Names) Assert.Equal("value of " + name, await ReadAsync(Open(name, endpoints[name]), $"dbdatakit:{name}:state:one"));
        Assert.Null(serve.Answer("runner", """{"api":2,"call":"key"}""")["other"]);
        var keys = Directory.GetFiles(Path.Combine(root, "host-keys"), "*.key").Select(Path.GetFileNameWithoutExtension).ToList();
        Assert.Equal([second.To], keys);
        Assert.DoesNotContain(oldId, keys);
        Assert.Equal(second.Finished, master.ReadRotation().LastRotated);
        serve.Statuses = _ => Task.FromResult<IReadOnlyList<ServiceStatus>>([]);
        var health = await serve.AnswerAsync("console", """{"api":2,"call":"health"}""", Cancel);
        Assert.Equal(second.Finished!.Value, DateTimeOffset.Parse(health["master_key"]!["rotated"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null((await serve.AnswerAsync("runner", """{"api":2,"call":"health"}""", Cancel))["master_key"]);

        // a key ring wrapped under the old master key alone no longer opens: what the old key protected is beyond it
        var stale = Open("runner", Serve(new HostApi(_ => (byte[])RandomNumberGenerator.GetBytes(32).Clone()), "runner", "stale"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(stale, "dbdatakit:runner:state:one"));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_service_with_no_container_makes_its_ring_under_the_new_key_and_a_stop_before_the_new_key_was_made_makes_it_at_the_next_run()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var master = new HostMasterKey(Path.Combine(root, "host-keys"));
        master.Ensure();
        var running = master.BeginRotation(DateTimeOffset.UtcNow);
        // a stop after the record was written and before the key was made
        File.Delete(Path.Combine(root, "host-keys", running.To + ".key"));

        var result = await new HostKeyRotation(master, Services(), (_, _) => Task.FromResult(false), (_, _, _) => throw new InvalidOperationException("no container to rewrap")).RunAsync(Cancel);

        Assert.True(result.Resumed);
        Assert.NotNull(result.Finished);
        Assert.All(result.Steps, s => Assert.Contains("no container", s.Note));
        Assert.Equal([running.To], Directory.GetFiles(Path.Combine(root, "host-keys"), "*.key").Select(Path.GetFileNameWithoutExtension));
        Assert.Null(JsonNode.Parse(File.ReadAllText(Path.Combine(root, "host-keys", HostMasterKey.RotationFile)))!["running"]);
    }

    /// <summary>
    /// The signer's key ring is under the master key too: the rotation rewraps it after the services', and does not delete the old master key while
    /// the signer's ring is still under it.
    /// </summary>
    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_rotation_rewraps_the_signer_s_ring_after_the_services_and_waits_for_it()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var master = new HostMasterKey(Path.Combine(root, "host-keys"));
        master.Ensure();
        var signerDone = false;
        HostKeyRotation Rotation() => new(master, Services(), (_, _) => Task.FromResult(true), (_, done, _) => { done(); return Task.FromResult<string?>(null); })
        {
            Others = [new HostKeyRotationPart(HostSigner.Service, _ => Task.FromResult(true), (done, _) =>
            {
                if (!signerDone) return Task.FromResult<string?>("the signer's helper did not start");
                done();
                return Task.FromResult<string?>(null);
            })],
        };

        var first = await Rotation().RunAsync(Cancel);
        Assert.Equal(["console", "runner", "signer"], first.Steps.Select(s => s.Service));
        Assert.Equal([true, true, false], first.Steps.Select(s => s.Rewrapped));
        Assert.Null(first.Finished);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "host-keys"), "*.key").Length);

        signerDone = true;
        var second = await Rotation().RunAsync(Cancel);
        Assert.NotNull(second.Finished);
        Assert.Equal([second.To], Directory.GetFiles(Path.Combine(root, "host-keys"), "*.key").Select(Path.GetFileNameWithoutExtension));
    }
}
