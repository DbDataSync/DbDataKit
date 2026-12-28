using System.Text.Json;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// Servers joining the console by a single-use token: the tokens are rows of the console's state (<see cref="StateJoinTokenStore"/>), the command a
/// person runs on the server's machine is made here (<see cref="Command"/>), and a server that joined is recorded in <c>instances.yaml</c> with its
/// kind and group, which its suite certificate must name on every call. Every token made and every join is in the console's audit; the token's value never is.
/// Design: docs/install.md#joining-the-console
/// </summary>
/// <param name="keys">The key the console signs with; needed to answer a join, not to make a token.</param>
/// <param name="registry">Where a joined server is recorded; needed to answer a join, not to make a token.</param>
/// <param name="suite">The suite's signer as the console reaches it: the root a command pins, the tokens it records, and the certificate a joining
/// server is issued; needed to make a token (<see cref="MintAsync"/>) and to answer a join.</param>
/// <param name="groupKeys">The console's encrypted store, where the keys of the groups it manages are kept; null: a join hands no group anything.</param>
/// <param name="peersPort">The port of the console's listener for peers, where a server joins; null: the default.</param>
public sealed class ConsoleJoins(StateDatabase state, IConsoleKeys? keys = null, InstanceRegistry? registry = null, TimeProvider? clock = null, DbDataKit.Trust.ISuiteIssuer? suite = null,
    DbDataKit.Secrets.Store.EncryptedFileSecretStore? groupKeys = null, Func<int>? peersPort = null)
{
    /// <summary>
    /// The servers that join the console by a token, in the order the Add a server screen offers them, with the name the screen shows for each and the
    /// name a sentence uses. The ODBC proxy's 64-bit and 32-bit programs join as two servers. The screen reads this list (<c>GET /api/join-tokens/choices</c>).
    /// </summary>
    public static readonly IReadOnlyList<JoinProduct> Joinable =
    [
        JoinProduct.Of(SuiteServices.Gateway, "Gateway", "gateway"),
        JoinProduct.Of(SuiteServices.Runner, "Runner", "runner"),
        JoinProduct.Of(SuiteServices.Workspace, "Workspace", "workspace"),
        JoinProduct.Of(SuiteServices.OdbcProxy64, "ODBC proxy (64-bit)", "64-bit ODBC proxy"),
        JoinProduct.Of(SuiteServices.OdbcProxy32, "ODBC proxy (32-bit)", "32-bit ODBC proxy"),
    ];

    /// <summary>
    /// The products a token can be made for, as <c>setup invite</c> names them (the service's folder name: <c>runner</c>, <c>proxy-x64</c>), and the
    /// program each runs <c>pair</c> with.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Products = Joinable.ToDictionary(p => p.Id, p => p.Program, StringComparer.Ordinal);

    /// <summary>The products a token can be made for, as a sentence lists them: "gateway, runner, workspace, proxy-x64 or proxy-x32".</summary>
    public static string ProductList => string.Join(", ", Products.Keys.SkipLast(1)) + " or " + Products.Keys.Last();

    public const string InviteVerb = "server.invite";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public IJoinTokenStore Tokens { get; } = new StateJoinTokenStore(state);

    /// <summary>The groups of the servers that joined: what a further instance is handed, and which instance a named group is; null when the console was opened without its store.</summary>
    public ConsoleJoinGroups? Groups { get; } = groupKeys is null ? null : new ConsoleJoinGroups(state, groupKeys);

    private IConsoleKeys Keys => keys ?? throw new InvalidOperationException("This console's joins were opened to make tokens only.");

    /// <summary>
    /// Makes a token, records it with the signer (which issues a certificate only for a token it recorded) and, when <paramref name="audited"/>, audits
    /// it as <see cref="InviteVerb"/> (who made it, for what, until when; never its value). The command line audits its tokens here; the operation
    /// <c>join-token create</c> records its own entry, so it makes its tokens unaudited. A machine's token names its <paramref name="machine"/>, which the
    /// signer writes into the host's certificate.
    /// </summary>
    public async Task<MintedJoinToken> MintAsync(JoinScope scope, string madeBy, string? madeByName, TimeSpan? lifetime = null, string actorKind = "person", bool audited = true,
        CancellationToken ct = default, string? machine = null)
    {
        var signer = suite ?? throw new InvalidOperationException("This console's joins were opened without its suite authority, so a token cannot be recorded with the signer.");
        var minted = JoinTokens.Mint(scope, madeBy, madeByName, lifetime, _clock);
        await signer.RecordTokenAsync(new DbDataKit.Trust.SuiteToken(minted.Record.Verifier, scope.Product, scope.Group, ServerRoles.Names(scope.Ceiling), minted.Record.ExpiresAt, machine), ct);
        Tokens.Add(minted.Record);
        if (audited)
        {
            var detail = new Dictionary<string, object?>
            {
                ["product"] = scope.Product, ["ceiling"] = ServerRoles.Names(scope.Ceiling), ["group"] = scope.Group, ["expires"] = minted.Record.ExpiresAt.UtcDateTime.ToString("O"),
            };
            if (machine is not null) detail["machine"] = machine;
            new AuditLog(state, ConsoleState.ServiceId).Record(new AuditEvent(actorKind, madeBy, InviteVerb, AuditEvent.Ok, TargetKind: "join-token", TargetId: minted.Record.Id,
                Detail: JsonSerializer.Serialize(detail)));
        }
        return minted;
    }

    /// <summary>
    /// Makes a token and the command that spends it, for a server that reaches the console at the host of <paramref name="address"/>: what the Add a
    /// server screen shows once. The command names the console's listener for peers on that host, and the suite's root, which the console's certificate
    /// there chains to. The token is not audited here: the operation that calls this records the call. The command is not kept anywhere.
    /// </summary>
    public async Task<(MintedJoinToken Minted, string Command)> InviteAsync(JoinScope scope, Uri address, string madeBy, string? madeByName, TimeSpan? lifetime = null,
        CancellationToken ct = default)
    {
        var root = RootFingerprint ?? throw new InvalidOperationException("This console's joins were opened without its suite authority.");
        var minted = await MintAsync(scope, madeBy, madeByName, lifetime, audited: false, ct: ct);
        return (minted, Command(scope.Product, PeersAddress(address), minted.Token, root));
    }

    /// <summary>The console's listener for peers on the host of <paramref name="address"/>: where a server or a machine joins.</summary>
    public Uri PeersAddress(Uri address) => new UriBuilder(address) { Port = peersPort?.Invoke() ?? DbDataKit.Hosting.Startup.SuiteServices.ConsolePeersPort, Path = "" }.Uri;

    /// <summary>The tokens still waiting to be used, oldest first: what the Add a server screen lists (never a token's value or verifier).</summary>
    public IReadOnlyList<JoinTokenRecord> Waiting() =>
        [.. Tokens.All().Where(t => t.StateAt(_clock.GetUtcNow()) == JoinTokenState.Waiting)];

    /// <summary>
    /// Ends a waiting token, so the command made with it no longer joins anything. Returns the token as it is now, or null when there is no token with
    /// this id; a token that is no longer waiting (spent, expired, cancelled) is returned unchanged. The operation that calls this records the call.
    /// </summary>
    public async Task<JoinTokenRecord?> CancelAsync(string id, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var token = Tokens.Update(id, current => current.StateAt(now) == JoinTokenState.Waiting ? current with { CancelledAt = now } : current);
        if (token is { CancelledAt: { } at } && at == now && suite is not null) await suite.CancelTokenAsync(token.Verifier, ct);
        return token;
    }

    /// <summary>The fingerprint of the suite's root, which a join command pins; null when the joins were opened without the suite authority.</summary>
    public string? RootFingerprint => suite?.RootFingerprint;

    /// <summary>The command a person runs on the server's machine: <c>dbdatakit-runner pair --host https://console:7802 --token ... --suite-root sha256:...</c>.</summary>
    public static string Command(string product, Uri console, string token, string rootFingerprint) =>
        $"{Products[product]} {JoinPairCommand.Name} --host {console.GetLeftPart(UriPartial.Authority)} --token {token} --suite-root {Thumbprints.Format(rootFingerprint)}";

    /// <summary>The console's half of the join for one request: made with the key the console signs with now.</summary>
    public async Task<JoinService> ServiceAsync(CancellationToken ct)
    {
        var consoleId = await Keys.IdAsync(ct);
        return new JoinService(consoleId, ConsoleInstances.ClientName, suite ?? throw new InvalidOperationException("This console's joins were opened without its suite authority."),
            Tokens, new HttpJoinCallback(), new JoinAudit(state), _clock, groups: Groups);
    }

    /// <summary>
    /// Records a server that joined, by its suite name. A further instance of a registered group (the same instance id, joining from another address)
    /// adds its address to the group's entry (on the group's port when the join hands it the group's listen settings), so the console can call the group at any instance that answers, and an instance that moved joins again
    /// from its new address with nothing removed first. The server that joined first, joining again from its address, replaces its entry and keeps the
    /// other instances' addresses.
    /// Design: docs/install.md#joining-the-console
    /// </summary>
    public Task RecordAsync(JoinedServer server, CancellationToken ct)
    {
        var instances = registry ?? throw new InvalidOperationException("This console's joins were opened to make tokens only.");
        var registered = instances.All().FirstOrDefault(i => i.InstanceId == server.InstanceId);
        if (registered is null || string.Equals(registered.Url.GetLeftPart(UriPartial.Authority), server.Address.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            instances.Add(server);
        else
            instances.AddAddress(server.InstanceId, Groups?.InstanceAddress(server, registered.Url) ?? server.Address);
        Groups?.Record(server);
        return Task.CompletedTask;
    }

    /// <summary>The join's audit entries in the console's audit: <c>server.join</c>, the person who made the token as actor, the token's id and the outcome in the detail.</summary>
    private sealed class JoinAudit(StateDatabase state) : IAuditLog
    {
        private readonly AuditLog _audit = new(state, ConsoleState.ServiceId);

        public void Append(AuditEntry entry) => state.Retry(() => _audit.Record(new AuditEvent(
            "person", entry.UserId, JoinService.AuditCommand, entry.Outcome == "joined" ? AuditEvent.Ok : AuditEvent.Refused,
            ViaKind: "join", TargetKind: "server", TargetId: entry.Target,
            Detail: JsonSerializer.Serialize(new Dictionary<string, object?> { ["token"] = entry.TokenId, ["made_by"] = entry.UserName, ["outcome"] = entry.Outcome }))));

        public IReadOnlyList<AuditEntry> Read(int limit = 100) => [];
    }
}

/// <summary>A server that joins the console by a token.</summary>
/// <param name="Id">What <c>setup invite</c> and a token name it: the service's folder name (<c>runner</c>, <c>proxy-x64</c>).</param>
/// <param name="Label">The name the Add a server screen shows for it ("ODBC proxy (64-bit)").</param>
/// <param name="Noun">The name a sentence uses for it ("Run this on the 64-bit ODBC proxy's machine").</param>
/// <param name="Program">The program that runs <c>pair</c> with the token (<c>dbdatakit-proxy-x64</c>).</param>
public sealed record JoinProduct(string Id, string Label, string Noun, string Program)
{
    public static JoinProduct Of(SuiteService service, string label, string noun) => new(service.DataFolder, label, noun, service.Program);
}
