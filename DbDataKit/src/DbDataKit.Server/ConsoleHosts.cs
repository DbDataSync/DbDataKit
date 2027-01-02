using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The <c>hosts</c> module of the console's state: the services each machine's token lets it join, and the machines that joined, each by the public key
/// of its host service, which signs the host's later requests for a service's join token.
/// </summary>
public static class HostsModule
{
    public const string Name = "hosts";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Install,
        [
            """
            -- The services a machine's join token lets it join, by the token's id (the token itself is a row of trust.join_token, product host). grants is
            -- JSON: [{"service": "runner", "group": "eu", "roles": ["admin"]}].
            CREATE TABLE {table:host_token} (
                token_id  {{key}} PRIMARY KEY,
                grants    {{text}} NOT NULL
            );

            -- A machine that joined with such a token: the name the console calls its services at, the host service's public key (base64url Ed25519), the
            -- services it may join, the token it spent and who made that token.
            CREATE TABLE {table:joined_host} (
                id            {{key}} PRIMARY KEY,
                machine       {{text}} NOT NULL,
                public_key    {{key}} NOT NULL,
                grants        {{text}} NOT NULL,
                token_id      {{key}} NOT NULL,
                made_by       {{text}} NOT NULL,
                made_by_name  {{text}} NULL,
                joined_at     {{time}} NOT NULL
            );
            CREATE UNIQUE INDEX {index:joined_host_by_key} ON {table:joined_host}(public_key);
            """,
            """
            -- The machine a machine's token joins, as the person named it when making the token: the joining host must state this name, and its
            -- certificate carries it. A token made before this column names none, and its join is refused.
            ALTER TABLE {table:host_token} {{addcolumn}} machine {{text}} NULL;
            """,
        ]);
}

/// <summary>A machine that joined the console through its host service.</summary>
public sealed record JoinedHost(string Id, string Machine, string PublicKey, IReadOnlyList<HostGrant> Grants, string TokenId, string MadeBy, string? MadeByName, DateTimeOffset JoinedAt);

/// <summary>How a machine's join or a host's request for a service token ended: <see cref="Told"/> is what the host is told, <see cref="Reason"/> the audit's words.</summary>
public sealed record HostOutcome<T>(int Status, T? Answer, string? Reason, string? Told) where T : class;

/// <summary>
/// Machines joining the console through their host service. A person makes one single-use token for a machine (<c>setup invite host</c>, the Add a server
/// screen's "Services on a machine"), naming the machine and each service it may join with its group and the console's role ceiling there. The host
/// spends it with <c>dbdatakit join</c> (<see cref="JoinAsync"/>): the console checks the proof, the token, that the host joins as the machine the token
/// names and that every service the host's settings name is one the token names, then records the machine with the host's own public key. From then on the host asks for a single-use token for each of those services
/// whenever one is to join (<see cref="TokenAsync"/>), signed with its key, and writes the service's join request itself, so a service added to the host's
/// settings later joins with no command. Every refusal names why and is audited; a refused try counts against the machine's token as a server's does.
/// Design: docs/install.md#joining-the-console
/// </summary>
public sealed partial class ConsoleHosts(StateDatabase state, ConsoleJoins joins, InstanceRegistry? registry = null, TimeProvider? clock = null, ConsoleSuiteTrust? trust = null)
{
    /// <summary>The product a machine's token is recorded under among the console's join tokens.</summary>
    public const string Product = HostJoinPaths.Product;

    /// <summary>The services a machine's host service runs and joins to the console.</summary>
    public static readonly IReadOnlyList<SuiteService> Services = [SuiteServices.Gateway, SuiteServices.Runner, SuiteServices.Workspace];

    /// <summary>The services that join a group, which a machine's token may name a group for.</summary>
    public static readonly IReadOnlyList<SuiteService> GroupServices = [SuiteServices.Gateway, SuiteServices.Runner];

    /// <summary>How long a service's token made for a host works; the host replaces a request older than this.</summary>
    public static readonly TimeSpan ServiceTokenLifetime = TimeSpan.FromMinutes(15);

    public const string JoinVerb = "host.join";
    public const string TokenVerb = "host.token";
    public const string ForgetVerb = "host.forget";

    private const string Module = HostsModule.Name;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The services as a sentence lists them: "gateway, runner or workspace".</summary>
    public static string ServiceList => string.Join(", ", Services.SkipLast(1).Select(s => s.ShortName)) + " or " + Services[^1].ShortName;

    /// <summary>
    /// The grants a person asked for, checked: each a service of <see cref="Services"/> once, a group only for a Gateway or a Runner, a ceiling that names a
    /// role. No grant at all is a machine whose host joins for its own suite certificate only: a machine that holds a zone's vault node and runs no
    /// service, or the console's own machine, whose services join it with no token of the machine's. Throws <see cref="ArgumentException"/> naming
    /// what is wrong.
    /// </summary>
    public static IReadOnlyList<HostGrant> Check(IReadOnlyList<HostGrant> grants)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            var service = Services.FirstOrDefault(s => s.ShortName == grant.Service)
                ?? throw new ArgumentException($"'{grant.Service}' is not a service a machine's host joins: {ServiceList}.");
            if (!seen.Add(grant.Service)) throw new ArgumentException($"The {grant.Service} is named twice.");
            if (grant.Group is { } group)
            {
                if (!GroupServices.Contains(service)) throw new ArgumentException($"The {grant.Service} joins no group; name a group for the gateway or the runner only.");
                if (ServerGroup.Problem(group) is { } problem) throw new ArgumentException($"The {grant.Service}'s group: {problem}.");
            }
            if (!ServerRoles.TryParse(grant.Roles, out var ceiling) || ceiling == ServerRole.None)
                throw new ArgumentException($"'{string.Join(',', grant.Roles)}' is not a role ceiling: give roles from {string.Join(", ", JoinChoices.Current.Roles)}.");
        }
        return grants;
    }

    /// <summary>
    /// Makes a token for the machine <paramref name="machine"/> and its <paramref name="grants"/> (checked with <see cref="Check"/>), recorded among the
    /// console's join tokens as product <see cref="Product"/> with the machine and the grants beside it, recorded with the signer with the machine, and
    /// audited as <c>server.invite</c> when <paramref name="audited"/>. Throws <see cref="ArgumentException"/> when the machine's name is not a name.
    /// </summary>
    public async Task<MintedJoinToken> MintAsync(string machine, IReadOnlyList<HostGrant> grants, string madeBy, string? madeByName, TimeSpan? lifetime = null,
        string actorKind = "person", bool audited = true, CancellationToken ct = default)
    {
        machine = CheckMachine(machine);
        Check(grants);
        // a token that names no service gives the console no role on the machine; the token's record still names one, the lowest
        var ceiling = grants.Count == 0 ? ServerRole.Viewer : grants.Aggregate(ServerRole.None, (all, g) => ServerRoles.TryParse(g.Roles, out var c) ? all | c : all);
        var minted = await joins.MintAsync(new JoinScope(Product, ceiling), madeBy, madeByName, lifetime, actorKind, audited, ct, machine);
        state.Retry(() =>
        {
            using var connection = state.OpenConnection();
            using var cmd = state.Command(Module, connection, "INSERT INTO {table:host_token} (token_id, grants, machine) VALUES ($id, $grants, $machine);");
            cmd.Bind(state, "id", minted.Record.Id).Bind(state, "grants", JsonSerializer.Serialize(grants, Json)).Bind(state, "machine", machine).ExecuteNonQuery();
        });
        return minted;
    }

    /// <summary>The machine's name as a token names it, trimmed; throws <see cref="ArgumentException"/> when it is not a DNS name or an address.</summary>
    public static string CheckMachine(string? machine)
    {
        var trimmed = machine?.Trim() ?? "";
        if (trimmed.Length == 0) throw new ArgumentException("Name the machine the token joins: the name or address the console calls its services at, such as runner-1.example.com.");
        if (!MachineName.Is(trimmed)) throw new ArgumentException($"'{trimmed}' is not a machine's name: a DNS name or an address, letters, digits, dots and hyphens.");
        return trimmed;
    }

    /// <summary>The machine a machine's token names; null for a token that names none or is not a machine's.</summary>
    public string? MachineOf(string tokenId) => state.Retry(() =>
    {
        using var connection = state.OpenConnection();
        using var cmd = state.Command(Module, connection, "SELECT machine FROM {table:host_token} WHERE token_id = $id;");
        return cmd.Bind(state, "id", tokenId).ExecuteScalar() as string;
    });

    /// <summary>
    /// The command a person runs on the machine: <c>sudo dbdatakit join --console https://console:7802 --token ... --suite-root sha256:... --machine
    /// runner-1.example.com</c>. It names the machine the token names, so the host joins under that name.
    /// </summary>
    public static string Command(Uri console, string token, string rootFingerprint, string machine) =>
        $"sudo dbdatakit join --console {console.GetLeftPart(UriPartial.Authority)} --token {token} --suite-root {Thumbprints.Format(rootFingerprint)} --machine {machine}";

    /// <summary>The grants a machine's token names; null for a token that is not a machine's.</summary>
    public IReadOnlyList<HostGrant>? GrantsOf(string tokenId) => state.Retry(() =>
    {
        using var connection = state.OpenConnection();
        using var cmd = state.Command(Module, connection, "SELECT grants FROM {table:host_token} WHERE token_id = $id;");
        return cmd.Bind(state, "id", tokenId).ExecuteScalar() is string text ? ReadGrants(text) : null;
    });

    /// <summary>The machines that joined, oldest first.</summary>
    public IReadOnlyList<JoinedHost> List() => state.Retry(() =>
    {
        using var connection = state.OpenConnection();
        using var cmd = state.Command(Module, connection, "SELECT " + HostColumns + " FROM {table:joined_host} ORDER BY joined_at, id;");
        using var reader = cmd.ExecuteReader();
        var found = new List<JoinedHost>();
        while (reader.Read()) found.Add(ReadHost(reader));
        return (IReadOnlyList<JoinedHost>)found;
    });

    /// <summary>
    /// Forgets the machine with this id or name, so its host gets no more tokens and its suite certificate is revoked: the services that joined stay listed until they are removed on the
    /// Servers page. Null when there is none; throws <see cref="ArgumentException"/> when a name fits more than one.
    /// </summary>
    public async Task<JoinedHost?> ForgetAsync(string idOrMachine, string by, string actorKind, CancellationToken ct = default)
    {
        var matches = List().Where(h => h.Id == idOrMachine || string.Equals(h.Machine, idOrMachine, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1) throw new ArgumentException($"{matches.Count} machines are named {idOrMachine}; forget one by its id ({string.Join(", ", matches.Select(h => h.Id))}).");
        if (matches.FirstOrDefault() is not { } host) return null;
        state.Retry(() =>
        {
            using var connection = state.OpenConnection();
            using var cmd = state.Command(Module, connection, "DELETE FROM {table:joined_host} WHERE id = $id;");
            cmd.Bind(state, "id", host.Id).ExecuteNonQuery();
        });
        // the host's suite certificate goes on the revocation list the peers hold
        if (trust is not null) await trust.RevokeAsync(host.Id, ct);
        Audit(actorKind, by, ForgetVerb, AuditEvent.Ok, host.Machine, new() { ["host"] = host.Id });
        return host;
    }

    /// <summary>
    /// A machine's join: the token is found by its verifier and checked (proof, unused, not ended, not cancelled, made for a machine), every service the
    /// host names must be one the token names with the same group, the host must join as the machine the token names, and only then is the token spent.
    /// The host is issued its suite certificate (<c>spiffe://&lt;trust domain&gt;/host/&lt;host id&gt;</c>, naming the token's machine) by <paramref name="suite"/>, whose
    /// root the host pinned and the proof is made over, which refuses a machine that holds a host's certificate already; once issued, the machine is
    /// recorded, replacing a record with the same key or of the same machine.
    /// </summary>
    public async Task<HostOutcome<HostJoinAnswer>> JoinAsync(HostJoinRequest request, DbDataKit.Trust.ISuiteIssuer suite, string consoleId, string consoleName, CancellationToken ct = default)
    {
        var ownFingerprint = suite.RootFingerprint;
        var now = _clock.GetUtcNow();
        var key = request.TokenKey is { } k ? Base64Url.Decode(k) : null;
        var record = key is { Length: ConsoleSigningKey.PublicKeyLength } ? joins.Tokens.FindByVerifier(request.TokenKey!) : null;
        var target = MachineName.Is(request.Machine) ? request.Machine! : "unknown";

        HostOutcome<HostJoinAnswer> Refuse(int status, string reason, string told, bool counts)
        {
            if (counts && record is not null) record = CountTry(record.Id, now) ?? record;
            Audit("host", record?.MadeBy ?? "unknown", JoinVerb, AuditEvent.Refused, target, new() { ["token"] = record?.Id, ["outcome"] = reason });
            return new HostOutcome<HostJoinAnswer>(status, null, reason, told);
        }

        if (JoinShape(request) is { } problem) return Refuse(400, "the request is not a machine's join: " + problem, "The request is not a machine's join: " + problem + ".", counts: false);
        const string NotAccepted = "The console did not accept the join. Make a new command on the console (dbdatakit-console setup invite host) and run it on this machine.";
        if (record is null) return Refuse(403, "no join token has this verifier", NotAccepted, counts: false);
        if (!ConsoleSigningKey.Verify(key, HostJoinProof.Join(ownFingerprint, request), Base64Url.Decode(request.Proof!)))
            return Refuse(403, $"the proof does not match token {record.Id} (made for another suite's console, or not made with the token)", NotAccepted, counts: true);
        if (TokenEnded(record, now) is { } ended) return Refuse(403, ended.Reason, ended.Told, counts: false);
        if (record.Product != Product)
            return Refuse(403, $"token {record.Id} is for a {record.Product}, not a machine", $"The join token was made for a {record.Product}, not for a machine's services. Make a command for this machine with dbdatakit-console setup invite host.", counts: true);
        var grants = GrantsOf(record.Id) ?? [];
        foreach (var asked in request.Services!)
            if (Mismatch(grants, asked.Service!, asked.Group) is { } wrong) return Refuse(403, $"token {record.Id}: {wrong}", Told(grants, wrong), counts: true);
        if (MachineOf(record.Id) is not { } machine)
            return Refuse(403, $"token {record.Id} names no machine: it was made before a machine's token named its machine",
                "The join token names no machine: it was made before a machine's token named the machine it joins. Make a new command for this machine on the console (dbdatakit-console setup invite host --machine <name>).", counts: false);
        if (!MachineName.Same(machine, request.Machine))
            return Refuse(403, $"token {record.Id} was made for the machine {machine}, and the host joins as {request.Machine}",
                $"The join token was made for the machine {machine}, and this host joins as {request.Machine}. Run the command as the console printed it (with --machine {machine}), " +
                $"or make a new command for {request.Machine} on the console.", counts: true);

        var spentNow = false;
        record = joins.Tokens.Update(record.Id, r =>
        {
            if (r.StateAt(now) != JoinTokenState.Waiting) return r;
            spentNow = true;
            return r with { SpentAt = now };
        }) ?? record;
        if (!spentNow) return Refuse(403, $"token {record.Id} was used by another join at the same time", "The join token was already used. Make a new command on the console (dbdatakit-console setup invite host).", counts: false);

        // the machine's name is the token's, whatever letter case the host stated it in
        var host = new JoinedHost("h-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), machine, request.PublicKey!, grants, record.Id, record.MadeBy, record.MadeByName, now);
        DbDataKit.Trust.SuiteIssued issued;
        try
        {
            issued = await suite.IssueAsync(new DbDataKit.Trust.SuiteJoinClaim(DbDataKit.Trust.SuiteName.Of(suite.TrustDomain, DbDataKit.Trust.SuiteKinds.Host, null, host.Id), [host.Machine], [],
                Convert.FromBase64String(request.CertificateRequest!), DbDataKit.Trust.SuiteJoinClaim.HostJoin, JsonSerializer.Serialize(request, Json)), ct);
        }
        catch (Exception ex) when (ex is DbDataKit.Trust.SuiteIssueException or ArgumentException or FormatException)
        {
            // nothing is recorded: the machine did not join, and its token is spent (spent first, so two joins with one token never both reach the
            // issuer). A machine the console lists still holds its host's certificate, which only forgetting the machine revokes.
            Audit("host", record.MadeBy, JoinVerb, AuditEvent.Refused, host.Machine, new() { ["token"] = record.Id, ["host"] = host.Id, ["outcome"] = "the certificate was not issued: " + ex.Message });
            var listed = List().Any(h => MachineName.Same(h.Machine, host.Machine));
            return new HostOutcome<HostJoinAnswer>(403, null, "the certificate was not issued: " + ex.Message,
                $"The console did not issue this machine's certificate: {ex.Message}. " + (listed
                    ? "The token is spent: forget the machine, then make a new command and run it."
                    : "The token is spent: make a new command on the console once this is fixed, and run it."));
        }
        // a host that joins again with its key, or a machine whose host's certificate the signer no longer stands by, replaces its record; a certificate
        // the replaced record still holds is revoked, so the machine has one host's certificate
        var replaced = List().Where(h => h.PublicKey == host.PublicKey || MachineName.Same(h.Machine, host.Machine)).ToList();
        state.Retry(() =>
        {
            using var connection = state.OpenConnection();
            using (var remove = state.Command(Module, connection, "DELETE FROM {table:joined_host} WHERE public_key = $key OR LOWER(machine) = LOWER($machine);"))
                remove.Bind(state, "key", host.PublicKey).Bind(state, "machine", host.Machine).ExecuteNonQuery();
            using var insert = state.Command(Module, connection,
                "INSERT INTO {table:joined_host} (" + HostColumns + ") VALUES ($id, $machine, $key, $grants, $token, $made_by, $made_by_name, $joined_at);");
            insert.Bind(state, "id", host.Id).Bind(state, "machine", host.Machine).Bind(state, "key", host.PublicKey).Bind(state, "grants", JsonSerializer.Serialize(host.Grants, Json))
                .Bind(state, "token", host.TokenId).Bind(state, "made_by", host.MadeBy).Bind(state, "made_by_name", host.MadeByName, System.Data.DbType.String)
                .Bind(state, "joined_at", host.JoinedAt).ExecuteNonQuery();
        });
        if (trust is not null)
            foreach (var old in replaced) await trust.RevokeAsync(old.Id, ct);
        Audit("host", record.MadeBy, JoinVerb, AuditEvent.Ok, host.Machine, new() { ["token"] = record.Id, ["host"] = host.Id, ["made_by"] = record.MadeByName });
        return new HostOutcome<HostJoinAnswer>(200, new HostJoinAnswer(consoleId, consoleName, host.Machine, [.. grants], issued), null, null);
    }

    /// <summary>
    /// A joined machine's request for a service's join token: the host is known by the suite certificate it presented (<paramref name="caller"/>), which
    /// the console must have issued to a host and not revoked, and the service must be one its token named with the same group. A service whose
    /// instance the console lists already, at the address the host names, gets no token.
    /// </summary>
    public async Task<HostOutcome<HostTokenAnswer>> TokenAsync(HostTokenRequest request, System.Security.Cryptography.X509Certificates.X509Certificate2? caller, CancellationToken ct = default)
    {
        string? unknown = null;
        DbDataKit.Trust.SuiteName? peer = null;
        try { peer = (trust ?? throw new InvalidOperationException("This console's hosts were opened without its suite authority.")).PeerOf(caller); }
        catch (SuiteTrustRefusedException ex) { unknown = ex.Message; }
        var host = peer is { Kind: DbDataKit.Trust.SuiteKinds.Host } ? FindById(peer.Instance) : null;
        var target = $"{(host?.Machine ?? "unknown")} {(request.Service is { } s && ServicePattern().IsMatch(s) ? s : "unknown")}";

        HostOutcome<HostTokenAnswer> Refuse(int status, string reason, string told)
        {
            Audit("host", host?.MadeBy ?? "unknown", TokenVerb, AuditEvent.Refused, target, new() { ["host"] = host?.Id, ["outcome"] = reason });
            return new HostOutcome<HostTokenAnswer>(status, null, reason, told);
        }

        if (TokenShape(request) is { } problem) return Refuse(400, "the request is not a host's request for a token: " + problem, "The request is not a host's request for a token: " + problem + ".");
        if (host is null)
            return Refuse(403, unknown ?? (peer is null ? "no machine joined with this certificate" : $"{peer} is not a machine's certificate, or the machine was forgotten"),
                "The console does not know this machine: it was forgotten on the console, or it joined another console. " +
                "Make a new command on the console (dbdatakit-console setup invite host) and run it on this machine.");
        if (Mismatch(host.Grants, request.Service!, request.Group) is { } wrong) return Refuse(403, wrong, Told(host.Grants, wrong));

        // listed means listed at this address: an instance of the group on another machine, or one whose machine moved, joins from where it runs now
        if (request.InstanceId is { } instance && registry?.All().FirstOrDefault(i => i.InstanceId == instance) is { } registered
            && (request.Address is null || registered.Holds(new Uri(request.Address))))
            return new HostOutcome<HostTokenAnswer>(200, new HostTokenAnswer(true, null, null), null, null);
        var grant = host.Grants.First(g => g.Service == request.Service);
        if (!ServerRoles.TryParse(grant.Roles, out var ceiling) || ceiling == ServerRole.None)
            return Refuse(403, $"the {grant.Service}'s ceiling {string.Join(',', grant.Roles)} names no role", $"The console's record of this machine names no role for the {grant.Service}. Make a new command on the console (dbdatakit-console setup invite host).");
        var minted = await joins.MintAsync(new JoinScope(grant.Service, ceiling, grant.Group), host.MadeBy, $"{host.Machine} (host service)", ServiceTokenLifetime, actorKind: "host", ct: ct);
        return new HostOutcome<HostTokenAnswer>(200, new HostTokenAnswer(false, minted.Token, minted.Record.ExpiresAt), null, null);
    }

    // why a service with that group is not one the grants let the machine join; null when it is
    private static string? Mismatch(IReadOnlyList<HostGrant> grants, string service, string? group)
    {
        if (grants.FirstOrDefault(g => g.Service == service) is not { } grant)
            return $"the {service} is not among the services the token names ({Names(grants)})";
        // a Runner's group comes from the machine's settings, and a token that names none means the default group; a Gateway takes the token's
        if (service == SuiteServices.Runner.ShortName && (grant.Group ?? ServerGroup.Default) != (group ?? ServerGroup.Default))
            return $"the runner is in the group {group ?? ServerGroup.Default}, and the token names the group {grant.Group ?? ServerGroup.Default} for it";
        return null;
    }

    private static string Told(IReadOnlyList<HostGrant> grants, string wrong) =>
        $"The console refused: {wrong}. The token lets this machine join {Names(grants)}. Change the services in the host's settings, or make a new command " +
        "on the console that names the services this machine runs (dbdatakit-console setup invite host).";

    private static string Names(IReadOnlyList<HostGrant> grants) =>
        grants.Count == 0 ? "no service" : string.Join(", ", grants.Select(g => g.Group is { } group ? $"{g.Service} (group {group})" : g.Service));

    private static (string Reason, string Told)? TokenEnded(JoinTokenRecord record, DateTimeOffset now) => record.StateAt(now) switch
    {
        JoinTokenState.Spent => ($"token {record.Id} was used at {record.SpentAt:O}", "The join token was already used. Make a new command on the console (dbdatakit-console setup invite host)."),
        JoinTokenState.Expired => ($"token {record.Id} expired at {record.ExpiresAt:O}", $"The join token expired at {record.ExpiresAt:u}. Make a new command on the console (dbdatakit-console setup invite host)."),
        JoinTokenState.Cancelled => ($"token {record.Id} was cancelled at {record.CancelledAt:O}", "The join token was cancelled. Make a new command on the console (dbdatakit-console setup invite host)."),
        _ => null,
    };

    private JoinTokenRecord? CountTry(string id, DateTimeOffset now) => joins.Tokens.Update(id, r =>
    {
        var tries = r.Tries + 1;
        return r with { Tries = tries, CancelledAt = r.CancelledAt ?? (tries >= JoinTokens.MaxTries && r.SpentAt is null ? now : null) };
    });

    private JoinedHost? FindById(string id) => state.Retry(() =>
    {
        using var connection = state.OpenConnection();
        using var cmd = state.Command(Module, connection, "SELECT " + HostColumns + " FROM {table:joined_host} WHERE id = $id;");
        using var reader = cmd.Bind(state, "id", id).ExecuteReader();
        return reader.Read() ? ReadHost(reader) : null;
    });

    private void Audit(string actorKind, string actorId, string verb, string outcome, string target, Dictionary<string, string?> detail) =>
        state.Retry(() => new AuditLog(state, ConsoleState.ServiceId).Record(new AuditEvent(actorKind, actorId, verb, outcome, ViaKind: "join", TargetKind: "host", TargetId: target,
            Detail: JsonSerializer.Serialize(detail))));

    private const string HostColumns = "id, machine, public_key, grants, token_id, made_by, made_by_name, joined_at";

    private static JoinedHost ReadHost(System.Data.Common.DbDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2), ReadGrants(reader.GetString(3)), reader.GetString(4), reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.Time(7));

    // grants that do not read are none: a machine whose record cannot be read joins nothing
    private static IReadOnlyList<HostGrant> ReadGrants(string text)
    {
        try { return JsonSerializer.Deserialize<HostGrant[]>(text, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string? JoinShape(HostJoinRequest r) =>
        r.TokenKey is null || Base64Url.Decode(r.TokenKey) is not { Length: ConsoleSigningKey.PublicKeyLength } ? "the token key is missing or not a 32-byte key"
        : r.Proof is null || Base64Url.Decode(r.Proof) is not { Length: 64 } ? "the proof is missing or not a signature"
        : !MachineName.Is(r.Machine) ? "the machine's name is missing or not a host name"
        : r.PublicKey is null || Base64Url.Decode(r.PublicKey) is not { Length: ConsoleSigningKey.PublicKeyLength } ? "the public key is missing or not a 32-byte Ed25519 key"
        : r.Services is not { Length: <= 8 } services ? "the services are missing or more than 8"
        : services.Any(s => s?.Service is not { } name || !ServicePattern().IsMatch(name) || (s.Group is { } g && ServerGroup.Problem(g) is not null)) ? "a service is not a service's name with a group name"
        : services.Select(s => s.Service).Distinct().Count() != services.Length ? "a service is named twice"
        : DbDataKit.Trust.SuiteAuthority.RequestProblem(r.CertificateRequest) is { } q ? q
        : null;

    private static string? TokenShape(HostTokenRequest r) =>
        r.Service is not { } s || !ServicePattern().IsMatch(s) ? "the service is missing or not a service's name"
        : r.Group is { } g && ServerGroup.Problem(g) is not null ? "the group is not a group's name"
        : r.InstanceId is { } i && !IdPattern().IsMatch(i) ? "the instance id is not valid"
        : r.Address is { } a && (!Uri.TryCreate(a, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps || a.Length > 300) ? "the address is not an https address"
        : null;

    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")]
    private static partial Regex ServicePattern();

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex IdPattern();
}

/// <summary>
/// The console's routes of a machine's join (<see cref="HostJoinPaths"/>): <c>POST</c> <see cref="HostJoinPaths.Join"/> takes a <see cref="HostJoinRequest"/>
/// and <c>POST</c> <see cref="HostJoinPaths.Token"/> a <see cref="HostTokenRequest"/>; each answers its answer, or its status and <c>{"error": ...}</c>.
/// Neither takes a sign-in: the machine's token, then the host's suite certificate, is the only credential, and <see cref="ConsoleHosts"/> checks it.
/// </summary>
public static class ConsoleHostJoinRoutes
{
    private const int MaxBody = 8192;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <param name="app">The console's routes.</param>
    /// <param name="suite">The console's suite authority: the root a host pinned, and the certificate a joining machine is issued.</param>
    /// <returns>The two routes, for the console to serve them on its listener for peers only.</returns>
    public static RouteHandlerBuilder[] Map(Microsoft.AspNetCore.Builder.WebApplication app, Func<DbDataKit.Trust.ISuiteIssuer> suite)
    {
        var join = app.MapPost(HostJoinPaths.Join, async (HttpContext http) =>
        {
            if (await ReadAsync<HostJoinRequest>(http) is not { } request) return Results.Json(new { error = "the request is not valid JSON" }, Json, statusCode: 400);
            var consoleId = await http.RequestServices.GetRequiredService<IConsoleKeys>().IdAsync(http.RequestAborted);
            var outcome = await http.RequestServices.GetRequiredService<ConsoleHosts>().JoinAsync(request, suite(), consoleId, ConsoleInstances.ClientName, http.RequestAborted);
            return Answer(http, outcome, "A machine's join was refused");
        }).AllowAnonymous();
        var token = app.MapPost(HostJoinPaths.Token, async (HttpContext http) =>
        {
            if (await ReadAsync<HostTokenRequest>(http) is not { } request) return Results.Json(new { error = "the request is not valid JSON" }, Json, statusCode: 400);
            var outcome = await http.RequestServices.GetRequiredService<ConsoleHosts>().TokenAsync(request, http.Connection.ClientCertificate, http.RequestAborted);
            // the answer holds a token: no cache along the way keeps it
            http.Response.Headers.CacheControl = "no-store";
            return Answer(http, outcome, "A host's request for a service's join token was refused");
        }).AllowAnonymous();
        return [join, token];
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http) where T : class
    {
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
        try { return await http.Request.ReadFromJsonAsync<T>(Json, http.RequestAborted); }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException or InvalidOperationException) { return null; }
    }

    private static IResult Answer<T>(HttpContext http, HostOutcome<T> outcome, string refused) where T : class
    {
        if (outcome.Answer is { } answer) return Results.Json(answer, Json);
        http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("DbDataKit.Server.Hosts").LogWarning("{Refused}: {Reason}", refused, outcome.Reason);
        return Results.Json(new { error = outcome.Told }, Json, statusCode: outcome.Status);
    }
}
