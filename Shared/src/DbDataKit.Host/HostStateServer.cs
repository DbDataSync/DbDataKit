using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Startup;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PostgresDefaults = DbDataKit.Dialect.PostgresDefaults;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host;

/// <summary>
/// The state database of the services the host runs, and each service's login on it. With <c>state.image</c> the host starts the database itself, a
/// PostgreSQL container that shares a network with each service and with no other, makes the database every service keeps its schemas in, and makes
/// each service's login with a password of its own. The password goes straight from the host into the database (as a SCRAM verifier, so the server
/// never sees it) and into the service's own secret store, through the service's <c>secret set</c> in its running container, reading standard input;
/// the host keeps no copy. On an external server the host makes the logins the same way through an administrator's login given for one command
/// (<see cref="StateLogins.OnServer"/>), or the administrator makes them (<see cref="Grants"/> prints the statements) and gives each password once
/// to <see cref="StorePasswordAsync"/>.
/// Design: docs/host-service.md#the-state-database
/// </summary>
public sealed class HostStateServer(HostSettings settings, IServiceContainers platform, ILogger? log = null, TimeProvider? clock = null)
{
    /// <summary>The name the state container carries as its service (<see cref="ServiceContainerSpec.ServiceLabel"/>), and the last part of its name.</summary>
    public const string Service = "state";

    /// <summary>What a person calls the state database: <c>state database</c>.</summary>
    public const string Word = "state database";

    /// <summary>The secret in each service's own store that holds its login's password, as the service's state connection refers to it.</summary>
    public const string PasswordSecret = DbDataKit.Secrets.ServerOwnedSecrets.StatePasswordName;

    /// <summary>
    /// The secret the host writes into the service's store before it changes the login's password, and deletes once the login and
    /// <see cref="PasswordSecret"/> hold the same password (<see cref="SetPasswordAsync(IServiceContainers, IStateLogins, HostedService, string, CancellationToken, bool)"/>).
    /// </summary>
    public const string ChangingSecret = DbDataKit.Secrets.ServerOwnedSecrets.StatePasswordChangingName;

    /// <summary>The database's superuser in the container. It signs in only over the container's own socket, as the container's account (peer).</summary>
    public const string Superuser = PostgresDefaults.Superuser;

    /// <summary>
    /// The variable a PostgreSQL image sets to its major version (<c>PG_MAJOR=17</c>), as PostgreSQL's own images and the images built on them do.
    /// The data files of one major version are read only by that major version, so the host moves the state container only between images of one.
    /// </summary>
    public const string MajorVariable = "PG_MAJOR";

    /// <summary>The major version of PostgreSQL in <paramref name="image"/>, or null when the image does not say (<see cref="MajorVariable"/>).</summary>
    public static string? MajorOf(ServiceImage image) => image.Env.TryGetValue(MajorVariable, out var major) && major.Length > 0 ? major : null;

    private readonly ILogger log = log ?? NullLogger.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>The state container's name: <c>dbdatakit-state</c>.</summary>
    public string ContainerName => $"{settings.Prefix}-{Service}";

    /// <summary>The state container's volume, which holds the database's files: <c>dbdatakit-state</c>.</summary>
    public string VolumeName => VolumeNameOf(settings);

    /// <summary>The name of the state container's volume under <paramref name="settings"/>.</summary>
    public static string VolumeNameOf(HostSettings settings) => $"{settings.Prefix}-{Service}";

    /// <summary>
    /// The network a service shares with the state container and with nothing else: <c>dbdatakit-state-runner</c>, or with the gateway network one
    /// with no route out, <c>dbdatakit-internal-state-runner</c>.
    /// </summary>
    public static string NetworkOf(HostSettings settings, string service) => settings.Network == HostNetwork.Gateway
        ? GatewayNetwork.InternalNetworkOf(settings.Prefix, Service, service)
        : $"{settings.Prefix}-{Service}-{service}";

    /// <summary>
    /// The login of <paramref name="service"/> in a host's container, as the service names it when it writes its <c>state:</c> section: the console's
    /// <c>dbdatakit_console</c>, every other service's with its group: a Runner's the one its entry names (<see cref="HostedService.Group"/>), any other
    /// <c>main</c>.
    /// </summary>
    public static string LoginOf(string service, string? group = null) => service == "console" ? "dbdatakit_console" : $"dbdatakit_{service}_{group ?? ServerGroup.Default}";

    /// <summary>The login of <paramref name="service"/> in a host's container (<see cref="LoginOf(string, string?)"/>).</summary>
    public static string LoginOf(HostedService service) => LoginOf(service.Name, service.Group);

    /// <summary>
    /// Starts the state container when the settings ask for one, adopting it when it runs as they ask, and waits until the database answers; then
    /// makes the services' database when it is not there. Returns the container's id, or null when it could not start, with the reason logged.
    /// </summary>
    public async Task<string?> EnsureAsync(CancellationToken cancel)
    {
        if (settings.State?.Image is not { } image) return null;
        try
        {
            var found = await platform.FindAsync(ContainerName, cancel);
            if (found is not null && found.Host != settings.Prefix)
            {
                log.LogError("The host does not start the state database: a container named {Container} is on {Platform} and the host did not make it; remove it or rename it.", ContainerName, platform.Name);
                return null;
            }
            if (await platform.ImageAsync(image, cancel) is null)
            {
                log.LogInformation("The host pulls the state database's image {Image}.", image);
                await platform.PullAsync(image, cancel);
            }
            var pulled = await platform.ImageAsync(image, cancel);
            if (pulled is null || pulled.Volumes.Count != 1)
            {
                log.LogError("The host does not start the state database: its image {Image} {Problem}.", image,
                    pulled is null ? "is not on this machine after the pull" : $"declares {pulled.Volumes.Count} volumes, and the host keeps the database's files in the one volume a PostgreSQL image declares");
                return null;
            }
            var spec = Spec(image, pulled.Volumes[0]);
            if (found is not null && found.Fingerprint != spec.Fingerprint)
            {
                log.LogInformation("The host replaces the state database's container {Container}: the settings changed (image {Image}); its volume {Volume} is kept.", found.Name, image, VolumeName);
                await platform.RemoveAsync(found.Id, cancel);
                found = null;
            }
            var id = found?.Id ?? await platform.CreateAsync(spec, cancel);
            if (found is not { State: ServiceContainerState.Running })
            {
                await platform.StartAsync(id, cancel);
                log.LogInformation("The host started the state database ({Image}) in the container {Container}.", image, ContainerName);
            }
            if (!await ReadyAsync(id, cancel)) return null;
            var made = await PsqlAsync(id, $"SELECT 'CREATE DATABASE {HostStateDatabase.ContainerDatabase}' WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '{HostStateDatabase.ContainerDatabase}')\\gexec\n", cancel);
            if (made.ExitCode != 0)
            {
                log.LogError("The host could not make the database {Database} in the state container: {Problem}", HostStateDatabase.ContainerDatabase, Output(made));
                return null;
            }
            return id;
        }
        catch (InvalidOperationException e)
        {
            // recovery: the caller reports the state database as not started
            log.LogError(e, "The host could not start the state database: {Problem}", e.Message);
            return null;
        }
    }

    /// <summary>The state container as the settings ask for it: its image, its volume at the image's own volume, and one network per service.</summary>
    public StateContainerSpec Spec(string image, string dataPath) =>
        new(ContainerName, image, VolumeName, dataPath, [.. settings.Services.Select(s => NetworkOf(settings, s.Name))], settings.Prefix);

    /// <summary>The logins in the state container <paramref name="state"/>, made by its superuser over the container's own socket.</summary>
    public IStateLogins ContainerLogins(string state) => new PostgresLogins(new PsqlInContainer(platform, state), HostStateDatabase.ContainerDatabase);

    /// <summary>
    /// Makes sure the login of <paramref name="service"/> is in the state container and its password is in the service's own store, in the service's
    /// running container <paramref name="container"/>. When both are there nothing changes. Otherwise the host makes a new password, sets it on the
    /// login (making the login and letting it make its schemas when it is new), then stores it in the service's store. Returns false, with the reason
    /// logged, when a step failed; the host tries again at its next look.
    /// </summary>
    public async Task<bool> EnsureLoginAsync(string state, HostedService service, string container, CancellationToken cancel)
    {
        var login = LoginOf(service);
        var logins = ContainerLogins(state);
        try
        {
            if (await HasLoginAsync(platform, logins, service, container, cancel)) return true;
            var (ok, problem) = await SetPasswordAsync(platform, logins, service, container, cancel);
            if (!ok)
            {
                log.LogWarning("The host could not make the {Service}'s login {Login}: {Problem}", service.Name, login, problem);
                return false;
            }
            log.LogInformation("The host made the {Service}'s login {Login} in the state database and stored its password in the {Service}'s own store.", service.Name, login, service.Name);
            return true;
        }
        catch (InvalidOperationException e)
        {
            // recovery: the caller reports the login as missing
            log.LogWarning(e, "The host could not make the {Service}'s login {Login} in the state database: {Problem}", service.Name, login, e.Message);
            return false;
        }
    }

    /// <summary>
    /// Whether the login of <paramref name="service"/> is on the server and the service's store, in its running container
    /// <paramref name="container"/>, holds its password with no change of it left unfinished (<see cref="ChangingSecret"/>): then the two were given
    /// the same password and nothing needs to change.
    /// </summary>
    public static async Task<bool> HasLoginAsync(IServiceContainers platform, IStateLogins logins, HostedService service, string container, CancellationToken cancel)
    {
        if (!await logins.ExistsAsync(LoginOf(service), cancel)) return false;
        // one listing shows both names, as the mark's name starts with the password's
        var listed = await platform.ExecAsync(container, [service.Service.Program, "secret", "list", PasswordSecret], cancel);
        if (listed.ExitCode != 0) return false;
        var names = listed.Stdout.Split('\n').Select(line => line.Split(' ', 2)[0].Trim()).ToHashSet(StringComparer.Ordinal);
        return names.Contains(PasswordSecret) && !names.Contains(ChangingSecret);
    }

    /// <summary>
    /// Gives the login of <paramref name="service"/> in the state container <paramref name="state"/> a new password and stores it in the service's
    /// own store, in the container <paramref name="container"/> that runs the service's program (<see cref="SetPasswordAsync(IServiceContainers, IStateLogins, HostedService, string, CancellationToken, bool)"/>).
    /// </summary>
    public Task<(bool Ok, string? Problem)> SetPasswordAsync(string state, HostedService service, string container, CancellationToken cancel) =>
        SetPasswordAsync(platform, ContainerLogins(state), service, container, cancel);

    /// <summary>
    /// Gives the login of <paramref name="service"/> a new password and stores it in the service's own store, in the container
    /// <paramref name="container"/> that runs the service's program. The login and the store are two writes that cannot be made at once, so the
    /// host first writes the mark <see cref="ChangingSecret"/> into the store, then sets the password on the login (making the login, which may make
    /// its schemas, when it is missing), stores the password, and deletes the mark. A step that fails or is cut short (the container stopped, the
    /// host stopped) leaves the mark, and <see cref="HasLoginAsync"/> then says the two do not match, so the next look makes the change again with a
    /// new password; a mark that could not be written changes nothing on the login. Returns the step that failed, if one did. The password is kept
    /// nowhere else. With <paramref name="recovery"/> the container runs nothing of the service (a container of its image), so each command opens the
    /// store's files itself, with <c>--recovery</c>; otherwise the container runs the service, and each command is a call to it on its local channel.
    /// Design: docs/host-service.md#a-state-container-the-host-starts
    /// </summary>
    public static async Task<(bool Ok, string? Problem)> SetPasswordAsync(IServiceContainers platform, IStateLogins logins, HostedService service, string container, CancellationToken cancel, bool recovery = false)
    {
        var login = LoginOf(service);
        var program = service.Service.Program;
        var marked = await platform.ExecAsync(container, [program, "secret", "set", ChangingSecret, .. Recovery(recovery)], Encoding.UTF8.GetBytes($"the host gives {login} a new password\n"), cancel);
        if (marked.ExitCode != 0)
            return (false, $"the host could not write to the {service.Name}'s store, so the login {login} keeps its password: `{program} secret set` exited with {marked.ExitCode}: {Output(marked)}");
        var password = NewPassword();
        try
        {
            await logins.SetPasswordAsync(login, password, cancel);
        }
        catch (InvalidOperationException e)
        {
            return (false, $"the login {login} could not be given its password: {e.Message}");
        }
        var (ok, problem) = await StorePasswordAsync(platform, container, service, password, cancel, recovery);
        if (!ok) return (false, $"the login {login} has its new password, and the host could not store its password in the {service.Name}'s store: {problem}");
        var cleared = await platform.ExecAsync(container, [program, "secret", "delete", ChangingSecret, .. Recovery(recovery)], cancel);
        return cleared.ExitCode == 0 ? (true, null)
            : (false, $"the login {login} and the {service.Name}'s store have the new password, and the host could not delete {ChangingSecret}, so it gives the login a new password again: `{program} secret delete` exited with {cleared.ExitCode}: {Output(cleared)}");
    }

    /// <summary>
    /// Stores <paramref name="password"/> as <see cref="PasswordSecret"/> in the store of <paramref name="service"/>, by running the service's own
    /// <c>secret set</c> in its container <paramref name="container"/>, with the password on its standard input. <paramref name="recovery"/> is as for
    /// <see cref="SetPasswordAsync(IServiceContainers, IStateLogins, HostedService, string, CancellationToken, bool)"/>.
    /// </summary>
    public static async Task<(bool Ok, string? Problem)> StorePasswordAsync(IServiceContainers platform, string container, HostedService service, string password, CancellationToken cancel, bool recovery = false)
    {
        var result = await platform.ExecAsync(container, [service.Service.Program, "secret", "set", PasswordSecret, .. Recovery(recovery)], Encoding.UTF8.GetBytes(password + "\n"), cancel);
        return result.ExitCode == 0 ? (true, null) : (false, $"`{service.Service.Program} secret set` exited with {result.ExitCode}: {Output(result)}");
    }

    /// <summary>The switch a service's secret command takes in a container that runs nothing of the service: it opens the store's files itself.</summary>
    public static IReadOnlyList<string> Recovery(bool recovery) => recovery ? [DbDataKit.Secrets.Cli.SecretNoun.RecoveryFlag] : [];

    /// <summary>
    /// The statements an administrator runs on an external server for <paramref name="service"/>'s login: make it, give it a password, and let it make
    /// its own schemas in the database the host's connection names. The password is never in them: PostgreSQL's <c>\password</c> asks for it, and
    /// SQL Server's statement holds a place for it.
    /// </summary>
    public static IReadOnlyList<string> Grants(HostStateDatabase state, string service, string? group = null)
    {
        var login = LoginOf(service, group);
        var database = DatabaseOf(state.Connection);
        return state.Engine == EngineNames.SqlServer
            ?
            [
                $"-- the {service}'s login {login}: make it with a password of its own, then store that password with `dbdatakit state password {service}`",
                $"CREATE LOGIN [{login}] WITH PASSWORD = N'<the {service}''s password>';",
                $"USE [{database}];",
                $"CREATE USER [{login}] FOR LOGIN [{login}];",
                .. SqlServerGrants(login).Select(g => g + ";"),
            ]
            :
            [
                $"-- the {service}'s login {login}: make it with a password of its own, then store that password with `dbdatakit state password {service}`",
                $"CREATE ROLE {login} LOGIN;",
                $"\\password {login}",
                $"GRANT CREATE ON DATABASE {database} TO {login};",
            ];
    }

    /// <summary>The rights a service's user has in a SQL Server state database: to make its schemas and its tables, which it then owns.</summary>
    public static IReadOnlyList<string> SqlServerGrants(string login) => [$"GRANT CREATE SCHEMA, CREATE TABLE TO [{login.Replace("]", "]]", StringComparison.Ordinal)}]"];

    /// <summary>The database a connection names (<c>Database</c> or <c>Initial Catalog</c>), or <c>dbdatakit</c> when it names none.</summary>
    public static string DatabaseOf(string connection)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connection };
        foreach (var key in new[] { "database", "initial catalog" })
            if (builder.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } name) return name;
        return HostStateDatabase.ContainerDatabase;
    }

    /// <summary>
    /// A new password: 32 random bytes, in the URL-safe base64 alphabet, so it needs no quoting in a connection. It always has an upper-case and a
    /// lower-case letter and a digit, which SQL Server's password policy asks of a login on a server that checks it.
    /// </summary>
    public static string NewPassword()
    {
        while (true)
        {
            var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (password.Any(char.IsAsciiLetterUpper) && password.Any(char.IsAsciiLetterLower) && password.Any(char.IsAsciiDigit)) return password;
        }
    }

    /// <summary>
    /// The SCRAM-SHA-256 verifier PostgreSQL keeps for <paramref name="password"/> (RFC 5802 and 7677, with 4096 iterations, PostgreSQL's own default):
    /// <c>SCRAM-SHA-256$&lt;iterations&gt;:&lt;salt&gt;$&lt;StoredKey&gt;:&lt;ServerKey&gt;</c>. Given to <c>ALTER ROLE ... PASSWORD</c>, the server keeps it
    /// as it is, so the password itself never reaches the server or its log.
    /// </summary>
    public static string ScramVerifier(string password, byte[] salt, int iterations = 4096)
    {
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = SHA256.HashData(clientKey);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        CryptographicOperations.ZeroMemory(salted);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }

    // waits until the database answers on the container's own socket, for up to the host's join wait; a container that stops ends the wait
    private async Task<bool> ReadyAsync(string id, CancellationToken cancel)
    {
        var until = clock.GetUtcNow().AddSeconds(settings.JoinWaitSeconds);
        (int ExitCode, string Stdout, string Stderr) last = (0, "", "");
        while (true)
        {
            var found = await platform.FindAsync(id, cancel);
            if (found is { State: ServiceContainerState.Running })
            {
                last = await platform.ExecAsync(id, ["pg_isready", "-q", "-U", Superuser], cancel);
                if (last.ExitCode == 0) return true;
            }
            if (found is not { State: ServiceContainerState.Running } || clock.GetUtcNow() >= until)
            {
                log.LogError("The state database did not answer within {Seconds} seconds (its container is {State}); the host tries again at its next look. {Problem}",
                    settings.JoinWaitSeconds, found?.State.ToString().ToLowerInvariant() ?? "gone", Output(last));
                return false;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), clock, cancel);
        }
    }

    // runs SQL as the superuser over the container's own socket, with the statements on standard input
    private Task<(int ExitCode, string Stdout, string Stderr)> PsqlAsync(string id, string sql, CancellationToken cancel) =>
        platform.ExecAsync(id, ["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", Superuser, "-d", PostgresDefaults.Database], Encoding.UTF8.GetBytes(sql), cancel);

    private static string Output((int ExitCode, string Stdout, string Stderr) result) =>
        (result.Stderr.Trim() + " " + result.Stdout.Trim()).Trim() is { Length: > 400 } longer ? longer[..400] + "..." : (result.Stderr.Trim() + " " + result.Stdout.Trim()).Trim();
}

/// <summary>
/// The state database's container as the host asks for it. Its options are fixed like a service's: the image's account <c>postgres</c>, every
/// capability dropped, <c>no-new-privileges</c>, a read-only root with an in-memory <c>/tmp</c> and socket folder, no port published, its own volume
/// at the image's volume, and one network per service it serves, where that service reaches it as <c>state</c>. Its first start makes the
/// database's files with no password for any account: the superuser signs in only over the container's own socket, and every other login over the
/// network with its password (<see cref="InitScript"/>).
/// </summary>
/// <param name="Name">The container's name (<c>dbdatakit-state</c>).</param>
/// <param name="Image">The pinned image.</param>
/// <param name="Volume">The volume that holds the database's files.</param>
/// <param name="DataPath">Where the volume is mounted: the one volume the image declares.</param>
/// <param name="Networks">The networks it joins, one per service.</param>
/// <param name="Host">The host's prefix, the value of its label.</param>
public sealed record StateContainerSpec(string Name, string Image, string Volume, string DataPath, IReadOnlyList<string> Networks, string Host)
{
    /// <summary>The image's own account, which owns the database's files and signs in as the superuser over the container's socket.</summary>
    public const string User = PostgresDefaults.Superuser;

    /// <summary>
    /// The container's command, run by the image's entrypoint: at its first start, <c>initdb</c> makes the files with the superuser signing in over
    /// the socket only (peer) and every login over the network with its SCRAM password, then the image's own start runs the server, which finds the
    /// files made and asks for no password.
    /// </summary>
    public const string InitScript =
        "set -e; if [ ! -s \"$PGDATA/PG_VERSION\" ]; then " +
        "initdb --username=postgres --auth-local=peer --auth-host=scram-sha-256 --encoding=UTF8 >&2; " +
        "echo 'host all all all scram-sha-256' >> \"$PGDATA/pg_hba.conf\"; fi; " +
        "exec docker-entrypoint.sh postgres";

    /// <summary>The labels the container carries: the host's mark, the service <c>state</c> and the fingerprint.</summary>
    public IReadOnlyDictionary<string, string> Labels => new Dictionary<string, string>
    {
        [ServiceContainerSpec.HostLabel] = Host,
        [ServiceContainerSpec.ServiceLabel] = HostStateServer.Service,
        [ServiceContainerSpec.FingerprintLabel] = Fingerprint,
    };

    /// <summary>A hash of everything the spec asks for; a container of another fingerprint is replaced, and its volume kept.</summary>
    public string Fingerprint =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize<object[]>([Name, Image, Volume, DataPath, Networks, Host, InitScript]))))[..32];
}
