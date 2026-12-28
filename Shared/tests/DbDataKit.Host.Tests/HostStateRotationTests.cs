using System.Text;
using System.Text.RegularExpressions;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Cli;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The four services on a state container while the host's master key is rotated and their logins' passwords are changed. Each service's store is
/// a real secret store in its volume, opened by the real <c>secret</c> command at each command the host runs in a container, with a key ring wrapped
/// by the key the host API gives that container: the host service's endpoint for a service's own container, the command's for a container of its
/// image that a rotation or a reset made. The state container is PostgreSQL's logins in memory, each with the SCRAM verifier the host gave it, so a
/// service opens its state when its store's password matches its login's verifier, as PostgreSQL checks it.
/// </summary>
public sealed partial class HostStateRotationTests : IDisposable
{
    private const string Image = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string StateImage = "postgres@sha256:2222222222222222222222222222222222222222222222222222222222222222";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // short: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("hsr-").FullName;
    private readonly CancellationTokenSource stop = new();

    public void Dispose()
    {
        stop.Cancel();
        Directory.Delete(root, recursive: true);
    }

    private HostSettings Settings() =>
        new("/var/run/docker.sock", root, [.. SuiteServices.All.Select(s => new HostedService(s, Image, []))])
        {
            Prefix = "test",
            WatchSeconds = 5,
            MaxRestartDelaySeconds = 40,
            State = new HostStateDatabase(EngineNames.Postgres, HostStateDatabase.ContainerConnection) { Image = StateImage },
        };

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task After_a_rotation_of_the_master_key_while_the_host_watches_each_of_the_four_services_opens_its_state()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var settings = Settings();
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        var platform = new Platform(this, master, settings);
        var watch = new ServiceHost(settings, platform);
        await watch.StartAsync(Cancel);
        Assert.All(settings.Services, s => Assert.True(platform.OpensState(s), $"the {s.Name} opens its state before the rotation"));
        var helpersRan = 0;
        platform.Hook = async (container, command) =>
        {
            // while a container of the service's image rewraps its key ring, the host service's watch takes its look, as it does every few seconds
            if (container.Helper && command is [_, "secret", "rewrap-keys", ..])
            {
                helpersRan++;
                await watch.CheckAsync(Cancel);
                return null;
            }
            // the rotation stops the service again once its ring is rewrapped: a command the watch runs in the service meanwhile is cut short
            if (!container.Helper && platform.HelperOf(container.Service) is not null && command is [_, "secret", ..])
            {
                platform.Stop(container.Id);
                return (137, "", "");
            }
            return null;
        };

        var result = await new HostKeyRotation(master, settings.Services, new ServiceHost(settings, platform).HasContainerAsync,
            new ServiceHost(settings, platform).RewrapKeysAsync).RunAsync(Cancel);
        await watch.CheckAsync(Cancel);

        Assert.NotNull(result.Finished);
        Assert.Equal(4, helpersRan);
        Assert.All(settings.Services, s => Assert.Equal(ServiceContainerState.Running, platform.StateOf(s)));
        Assert.All(settings.Services, s => Assert.True(platform.OpensState(s), $"the {s.Name}'s login and the password in its store match after the rotation"));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_change_of_a_login_s_password_cut_short_between_the_login_and_the_store_is_made_again_when_the_service_starts_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var settings = Settings();
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        var platform = new Platform(this, master, settings);
        var watch = new ServiceHost(settings, platform);
        await watch.StartAsync(Cancel);
        var runner = settings.Services.Single(s => s.Service == SuiteServices.Runner);
        // a reset whose container is stopped after the login took its new password and before the store took it
        platform.Hook = (container, command) =>
            Task.FromResult<(int, string, string)?>(container.Helper && command is [_, "secret", "set", HostStateServer.PasswordSecret, ..] ? (137, "", "") : null);

        var problem = await new ServiceHost(settings, platform).ResetStateLoginAsync(runner, Cancel);

        Assert.Contains("the login dbdatakit_runner_main has its new password", problem);
        Assert.False(platform.OpensState(runner));
        platform.Hook = null;
        // the Runner stops at its state step, and the watch starts it again and gives its login a password the store holds
        platform.Stop(platform.IdOf(runner));
        await watch.CheckAsync(Cancel);
        Assert.True(platform.OpensState(runner));
        Assert.All(settings.Services, s => Assert.True(platform.OpensState(s), $"the {s.Name} opens its state"));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_watch_leaves_a_service_alone_while_a_command_holds_its_lock()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var settings = Settings();
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        var platform = new Platform(this, master, settings);
        var watch = new ServiceHost(settings, platform);
        await watch.StartAsync(Cancel);
        var runner = settings.Services.Single(s => s.Service == SuiteServices.Runner);
        platform.Stop(platform.IdOf(runner));

        using (var held = ServiceLock.TryTake(settings.Folders, runner.Name))
        {
            Assert.NotNull(held);
            Assert.Null(ServiceLock.TryTake(settings.Folders, runner.Name));
            await watch.CheckAsync(Cancel);
            Assert.Equal(ServiceContainerState.Exited, platform.StateOf(runner));
        }

        await watch.CheckAsync(Cancel);
        Assert.Equal(ServiceContainerState.Running, platform.StateOf(runner));
    }

    /// <summary>A container of the fake platform: its spec, or the state container's, and whether it runs.</summary>
    private sealed record Container(string Id, string Name, string Service, string? Volume, bool Helper, IReadOnlyDictionary<string, string> Labels)
    {
        public ServiceContainerState State { get; set; } = ServiceContainerState.Created;
    }

    /// <summary>
    /// A container platform in memory whose commands run for real: a service's <c>secret</c> command on the store in its volume, and the state
    /// container's <c>psql</c> on logins kept with their verifiers.
    /// </summary>
    private sealed partial class Platform(HostStateRotationTests test, HostMasterKey master, HostSettings settings) : IServiceContainers
    {
        private readonly Dictionary<string, Container> containers = [];
        private readonly Dictionary<string, string> logins = [];
        private readonly Dictionary<string, string> endpoints = [];
        private int next;

        /// <summary>Runs before each command in a container: a result in place of the command's, or null to run it.</summary>
        public Func<Container, IReadOnlyList<string>, Task<(int, string, string)?>>? Hook { get; set; }

        public string Name => "fake";

        public void Stop(string id) => containers[id].State = ServiceContainerState.Exited;

        public string IdOf(HostedService service) => containers.Values.Single(c => c.Name == $"{settings.Prefix}-{service.Name}").Id;

        public ServiceContainerState StateOf(HostedService service) => containers[IdOf(service)].State;

        public Container? HelperOf(string service) => containers.Values.FirstOrDefault(c => c.Helper && c.Service == service + "-" + ServiceHost.StateResetSuffix);

        /// <summary>Whether the service, started now, reads a password from its store that its login takes.</summary>
        public bool OpensState(HostedService service)
        {
            var container = containers[IdOf(service)];
            using var store = Store(container);
            using var password = store.TryResolveAsync(SecretRef.Parse("secret:" + HostStateServer.PasswordSecret), Cancel).AsTask().GetAwaiter().GetResult();
            if (password is null || !logins.TryGetValue(HostStateServer.LoginOf(service), out var verifier)) return false;
            var salt = Convert.FromBase64String(verifier.Split('$')[1].Split(':')[1]);
            return HostStateServer.ScramVerifier(password.RevealString(), salt) == verifier;
        }

        // the service's store as a new process in the container opens it: its key ring wrapped with the key the container's endpoint gives
        private EncryptedFileSecretStore Store(Container container)
        {
            var folder = Path.Combine(test.root, "volumes", container.Volume!);
            var ring = new KeyRing(Path.Combine(folder, "secrets", "keys"), new HostKeyProtector(Endpoint(container), Encoding.UTF8.GetBytes(container.Volume!)));
            ring.EnsureActiveKey();
            return new EncryptedFileSecretStore(Path.Combine(folder, "secrets"), ring);
        }

        // the host service's endpoint for a service's own container; for a container of its image a command made, the command's own: while a
        // rotation runs the new master key's key and the old one's, as `key rotate` gives, and otherwise the service's key, as `state reset` gives
        private string Endpoint(Container container)
        {
            var service = container.Helper ? container.Service[..^(ServiceHost.StateResetSuffix.Length + 1)] : container.Service;
            var name = container.Helper ? service + "-rw" : service;
            if (endpoints.TryGetValue(name, out var endpoint)) return endpoint;
            var api = container.Helper
                ? new HostApi(s => Rotating ? master.RewrapKeys(s).Key : master.ServiceKey(s)) { OtherKey = s => Rotating ? master.RewrapKeys(s).Other : master.OtherServiceKey(s) }
                : new HostApi(master.ServiceKey) { OtherKey = master.OtherServiceKey };
            return endpoints[name] = HostApiSocket.Serve(api, service, Path.Combine(test.root, name + ".sock"), test.stop.Token);
        }

        private bool Rotating => master.ReadRotation().Running is not null;

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) =>
            Task.FromResult<ServiceImage?>(new ServiceImage(image, TestAccount.User(test.root)) { Volumes = image == StateImage ? ["/var/lib/postgresql/data"] : [] });

        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ServiceContainer>>([.. containers.Values.Select(Describe).Where(c => c.Host == host)]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) =>
            Task.FromResult(containers.Values.FirstOrDefault(c => c.Name == name || c.Id == name) is { } found ? Describe(found) : null);

        private static ServiceContainer Describe(Container c) => new(c.Id, c.Name, c.Labels, c.State, null, c.State == ServiceContainerState.Exited ? 1 : 0);

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel)
        {
            var id = $"c{++next}";
            containers[id] = new Container(id, spec.Name, spec.Service, spec.Volume, spec.Service.EndsWith("-" + ServiceHost.StateResetSuffix, StringComparison.Ordinal), spec.Labels);
            return Task.FromResult(id);
        }

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel)
        {
            var id = $"c{++next}";
            containers[id] = new Container(id, spec.Name, HostStateServer.Service, null, false, spec.Labels);
            return Task.FromResult(id);
        }

        public Task StartAsync(string id, CancellationToken cancel)
        {
            containers[id].State = ServiceContainerState.Running;
            return Task.CompletedTask;
        }

        public Task StopAsync(string id, int seconds, CancellationToken cancel)
        {
            Stop(id);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken cancel)
        {
            containers.Remove(id);
            return Task.CompletedTask;
        }

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) =>
            ExecAsync(id, command, ReadOnlyMemory<byte>.Empty, cancel);

        public async Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel)
        {
            // Docker refuses a command in a container that does not run
            if (!containers.TryGetValue(id, out var container) || container.State != ServiceContainerState.Running)
                throw new InvalidOperationException($"Container {id} is not running");
            if (Hook is { } hook && await hook(container, command) is { } instead) return instead;
            var text = Encoding.UTF8.GetString(input.Span);
            if (container.Service == HostStateServer.Service) return Psql(command, text);
            if (command is not [_, "secret", ..]) return (127, "", "no such command");
            // a container of the service's image runs nothing of it, so its commands open the files with --recovery; the service's own container answers
            // them on its local channel, where --recovery is refused
            var recovery = command.Contains(SecretNoun.RecoveryFlag);
            if (container.Helper != recovery)
                return (1, "", container.Helper ? "The service is not running: nothing answered on its local channel." : "The service is running, so --recovery would change its store under it.");
            using var store = Store(container);
            var console = new CapturedConsole(input.IsEmpty ? null : text);
            var exit = await new SecretCli(new StoreResolver(store), store, store).ExecuteAsync([.. command.Skip(2).Where(w => w != SecretNoun.RecoveryFlag)], console, cancel);
            return (exit, console.Output.ToString(), console.Errors.ToString());
        }

        // PostgreSQL's logins as psql changes them: each with the verifier its password was set as
        private (int, string, string) Psql(IReadOnlyList<string> command, string input)
        {
            if (command[0] == "pg_isready") return (0, "", "");
            if (command[0] != "psql") return (127, "", "no such command");
            if (input.StartsWith(PsqlInContainer.Limits, StringComparison.Ordinal)) input = input[PsqlInContainer.Limits.Length..];
            var asked = Role().Match(input);
            if (asked.Success) return (0, logins.ContainsKey(asked.Groups[1].Value) ? "present\n" : "", "");
            if (input.StartsWith("SELECT 'present' FROM pg_database", StringComparison.Ordinal)) return (0, "present\n", "");
            foreach (Match set in Password().Matches(input)) logins[set.Groups[1].Value] = set.Groups[2].Value;
            return (0, "", "");
        }

        [GeneratedRegex("^SELECT 'present' FROM pg_roles WHERE rolname = '([a-z_]+)';")]
        private static partial Regex Role();

        [GeneratedRegex("ALTER ROLE ([a-z_]+) LOGIN PASSWORD '([^']+)'")]
        private static partial Regex Password();
    }

    /// <summary>Resolves a reference from the one store, as <c>secret check</c> would.</summary>
    private sealed class StoreResolver(EncryptedFileSecretStore store) : ISecretResolver
    {
        public async ValueTask<SecretValue> ResolveAsync(SecretRef reference, CancellationToken ct = default) =>
            await store.TryResolveAsync(reference, ct) ?? throw new InvalidOperationException($"{reference} is not in the store.");
    }

    /// <summary>The console of a command run in a container: what it printed, and its standard input when something was piped in.</summary>
    private sealed class CapturedConsole(string? input) : IConsole
    {
        public StringBuilder Output { get; } = new();
        public StringBuilder Errors { get; } = new();

        public void WriteLine(string text) => Output.AppendLine(text);

        public void WriteError(string text) => Errors.AppendLine(text);

        public bool IsInputRedirected => input is not null;

        public string ReadStdin() => input ?? "";

        public string? ReadSecret(string prompt) => null;
    }
}
