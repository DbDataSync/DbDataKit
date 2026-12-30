using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>The input of an operation that lists and takes nothing.</summary>
public sealed record ServerListInput;

/// <summary>The input of an operation that acts on one server by its id or name.</summary>
public sealed record ServerIdInput([property: Description("The server's instance id or name, as server list gives it.")] string Id);

/// <summary>The input of an operation that acts on one instance of a server's group, at its address.</summary>
public sealed record ServerInstanceInput(
    [property: Description("The server's instance id or name, as server list gives it.")] string Id,
    [property: Description("The instance's address, as server list gives it under instances: https://host:port.")] string Url);

/// <summary>The servers this console manages.</summary>
public sealed record ServerList(IReadOnlyList<InstanceSummary> Servers);

public sealed record ServerLinkInput(
    [property: Description("The Runner whose group the link pairs: its id or name.")] string From,
    [property: Description("The Gateway whose group the link pairs: its id or name.")] string To);

/// <summary>
/// What a link did: the address each group's settings now name of the other, the trust policy rules added for the pair (none when the policy already
/// allowed both directions), and the Runner group the Gateway group was linked with before, when the link moved it.
/// </summary>
public sealed record ServerLinked(string From, string To, string Address, string RunnerAddress, IReadOnlyList<string> Rules, string? Replaced);

/// <summary>What an unlink removed: the policy rules of the pair it took out.</summary>
public sealed record ServerUnlinked(string From, string To, IReadOnlyList<string> Rules);

/// <summary>A link of a Runner group with a Gateway group, as the console's configuration holds it.</summary>
/// <param name="Runner">The registered Runner of the group: its name; null when the group is not registered here.</param>
/// <param name="Gateway">The registered Gateway of the group: its name; null when the group is not registered here.</param>
/// <param name="Allowed">Whether the trust policy allows the calls of the link in both directions.</param>
/// <param name="Problem">What is wrong with the link; null when nothing is.</param>
public sealed record GroupLinkSummary(string RunnerGroup, string GatewayGroup, string? RunnerId, string? Runner, string? GatewayId, string? Gateway, bool Allowed, string? Problem);

/// <summary>A Runner or Gateway group linked with no group of the other kind, and the warning Monitoring shows of it.</summary>
public sealed record UnlinkedGroupSummary(string Id, string Server, string Kind, string Group, string Warning);

/// <summary>The links of Runner groups with Gateway groups, and the groups with no partner.</summary>
public sealed record ServerLinks(IReadOnlyList<GroupLinkSummary> Links, IReadOnlyList<UnlinkedGroupSummary> Unlinked);

public sealed record ServerJoinInput(
    [property: Description("The server whose group the instance joins: its id or name.")] string Id,
    [property: Description("The address of another instance of the group, which must present a suite certificate of the group; left out to hand the key to the registered instance again.")] string? Url = null);

public sealed record ServerJoined(string Server, string? Instance, bool Already);

public sealed record GroupKeyTakeInput(
    [property: Description("The server whose group's key the console takes (a Runner or a Gateway): its id or name.")] string Id,
    [property: Description("The address of the instance of the group that sends its key, which must present a suite certificate of the group; the registered instance when left out.")] string? Url = null);

public sealed record GroupKeyTaken(string Server, string Instance, bool Changed);

/// <summary>What an operation removed, by its id.</summary>
public sealed record ServerDone(string Id);

public sealed record JoinTokenList(IReadOnlyList<WaitingJoinToken> Tokens);

public sealed record JoinTokenCreateInput(
    [property: Description("What the token is for: host (the services of a machine's host service, named in services), or one server: gateway, runner, workspace, proxy-x64 (the 64-bit ODBC proxy) or proxy-x32 (the 32-bit one).")] string Product,
    [property: Description("The role ceiling the console has on that server: viewer, operator, author, approver, admin or publisher; admin when left out.")] IReadOnlyList<string>? Roles = null,
    [property: Description("The group the server joins; none when left out.")] string? Group = null,
    [property: Description("How long the token works, 1 to 1440 minutes; 15 when left out.")] int? Minutes = null,
    [property: Description("The address the server's machine reaches the console at; the console's own public address when left out.")] string? Url = null,
    [property: Description("For host: the services the machine may join, each gateway, runner or workspace, a Gateway's or a Runner's group after a colon (runner:eu).")] IReadOnlyList<string>? Services = null,
    [property: Description("For host, and needed there: the machine the token joins, the name or address the console calls its services at (runner-1.example.com). The machine's certificate names it, and the command joins under it.")] string? Machine = null);

public sealed record JoinTokenIdInput([property: Description("The token's id, as join-token list gives it.")] string Id);

/// <summary>
/// The servers this console manages, as operations: list them, link a Runner group with a Gateway group, hand an instance its group's key, forget one,
/// and the join tokens a server joins with. The Servers screens (<see cref="InstancesController"/>, <see cref="JoinTokensController"/>) and an agent call
/// these through the pipeline as the signed-in person. Each needs <c>admin</c> on the console, since a join token admits a server to the suite and a
/// link changes the trust policy; the pipeline checks it, and nothing here does. <c>join-token create</c> stores a role
/// ceiling as data and <c>join-token list</c> shows the stored ones; both are marked so.
/// Design: docs/agent-tools.md#the-consoles-servers
/// </summary>
public sealed class ServerAreaOperations(ConsoleInstances instances, ConsoleJoins joins, ConsoleSettings settings, DbDataKit.State.IUserAccounts users, IServiceProvider services)
{
    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    private static Traits Removes => TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes;

    private static Traits GivesSecret => TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Outward;

    public Operation<ServerListInput, ServerList> List => new("server", "list", "Lists the servers this console manages, with how each is: reachable, ready, its version and any problem, and for a group each instance's address and whether it answers", EffectClass.OfflineOnly,
        async (_, _, ct) => await ListAsync(ct))
    { Needs = Admin };

    /// <summary>
    /// Each server with how it is; a group of more than one instance is asked at each instance's address too, and one of one instance lists that
    /// instance as the server answered.
    /// </summary>
    private async Task<ServerList> ListAsync(CancellationToken ct)
    {
        var trust = services.GetService(typeof(ConsoleSuiteTrust)) as ConsoleSuiteTrust;
        var listed = await Task.WhenAll((await instances.StatusOfAllAsync(ct)).Select(async s => Summarise(s, trust) with
        {
            Instances = s.Instance.Addresses.Count > 1
                ? await instances.InstancesOfAsync(s.Instance, ct)
                : [new GroupInstanceStatus(RegisteredInstance.Authority(s.Instance.Url), s.Reachable, s.Problem, Called: true)],
        }));
        return new ServerList(listed);
    }

    public Operation<ServerInstanceInput, ServerDone> ForgetInstance => new("server", "forget-instance",
        "Forgets one instance of a server's group, at its address, which no longer runs there: the group, its certificates and its other instances stay. The group's first instance is forgotten only with the server",
        EffectClass.RepoFilesOnly, (_, input, _) => Task.FromResult(ForgetInstanceOf(input)))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true, Traits = Removes };

    private ServerDone ForgetInstanceOf(ServerInstanceInput input)
    {
        var found = instances.Registry.Find(input.Id) ?? throw NotFound("No such server is registered.");
        if (!Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
            throw new OperationFailedException($"'{input.Url}' is not an https address.");
        if (!found.Holds(address)) throw NotFound($"{found.Name} has no instance at {RegisteredInstance.Authority(address)}.");
        if (!instances.RemoveAddress(found.InstanceId, address))
            throw new OperationFailedException($"{RegisteredInstance.Authority(address)} is the address {found.Name} joined at first, which is the server's own: forget the server to remove it.") { Reason = OperationFailures.Conflict };
        // the Runner groups linked with a Gateway group stop calling the instance
        (services.GetService(typeof(ConsoleGroupLinks)) as ConsoleGroupLinks)?.InstancesChanged(found.InstanceId);
        return new ServerDone(input.Id);
    }

    public Operation<ServerLinkInput, ServerLinked> Link => new("server", "link", "Links a Runner group with a Gateway group this console manages: each group's settings get the other's address, and the trust policy lets the Runner group tell the Gateway group of changed data and read its lineage, and the Gateway group ask the Runner group to run a task. A Gateway group linked with another Runner group is moved", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(WriteLink(input)))
    { Needs = Admin, TargetInput = ["from"] };

    public Operation<ServerLinkInput, ServerUnlinked> Unlink => new("server", "unlink", "Removes the link of a Runner group with a Gateway group: both groups' settings drop the other's address, and the trust policy's rules for the pair go, so their calls are refused", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(RemoveLink(input)))
    { Needs = Admin, TargetInput = ["from"], Traits = Removes };

    public Operation<ServerListInput, ServerLinks> LinkList => new("server", "link-list", "Lists the links of Runner groups with Gateway groups, with what is wrong with each, and the groups linked with no partner", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(ReadLinks()))
    { Needs = [Need.OnServer(OperationRoles.Viewer)] };

    public Operation<ServerJoinInput, ServerJoined> Join => new("server", "join", "Hands an instance the key of its server's group (a Runner's): the registered instance, or the one at an address, which must present a suite certificate of the group", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await JoinAsync(input, ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true, Traits = GivesSecret };

    public Operation<ServerIdInput, ServerDone> Forget => new("server", "forget", "Forgets a server this console manages: its screens and its calls through the console end", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await ForgetAsync(input.Id, ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true, Traits = Removes };

    /// <summary>Forgets a server, and the identity home with it when the server is the Gateway that serves the console's home.</summary>
    private async Task<ServerDone> ForgetAsync(string id, CancellationToken ct)
    {
        var found = instances.Registry.Find(id) ?? throw NotFound("No such server is registered.");
        var before = instances.Registry.All();
        if (!await instances.RemoveAsync(found.InstanceId, ct)) throw NotFound("No such server is registered.");
        // a forgotten group's links go with it: its partner's settings drop its address and the policy its rules
        services.GetRequiredService<ConsoleGroupLinks>().Forgotten(found, before);
        if (services.GetService(typeof(ConsoleHome)) is ConsoleHome home) await home.ForgetAsync(found.InstanceId, ct, found);
        return new ServerDone(id);
    }

    public Operation<ServerListInput, JoinTokenList> TokenList => new("join-token", "list", "Lists the join tokens still waiting to be used, never their values", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new JoinTokenList([.. joins.Waiting().Select(t => new WaitingJoinToken(t.Id, t.Product, [.. ServerRoles.Names(t.Ceiling)], t.Group, t.MadeByName ?? t.MadeBy, t.MadeAt, t.ExpiresAt, t.Tries)
        {
            Machine = t.Product == ConsoleHosts.Product ? services.GetRequiredService<ConsoleHosts>().MachineOf(t.Id) : null,
        })])))
    { Needs = Admin, StoresRoles = true };

    public Operation<JoinTokenCreateInput, JoinTokenMade> TokenCreate => new("join-token", "create", "Makes a join token and the command that spends it on the server's machine; the command is shown once", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await MakeTokenAsync(caller, input, ct))
    { Needs = Admin, TargetInput = ["product"], AsksEveryTime = true, StoresRoles = true, Traits = GivesSecret };

    public Operation<JoinTokenIdInput, ServerDone> TokenCancel => new("join-token", "cancel", "Cancels a join token that waits, so the command made with it joins nothing", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await CancelTokenAsync(input.Id, ct))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    public Operation<GroupKeyTakeInput, GroupKeyTaken> GroupKeyTake => new("group-key", "take",
        "Replaces the console's copy of a group's key with the key an instance of the group holds, which opens the group's state; the repair of a copy that is lost or wrong", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await TakeAsync(input, ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true };

    /// <summary>Every operation of the servers area, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [List, Link, Unlink, LinkList, Join, GroupKeyTake, Forget, ForgetInstance, TokenList, TokenCreate, TokenCancel];

    private static OperationFailedException NotFound(string message) => new(message) { Reason = OperationFailures.NotFound };

    private (RegisteredInstance Runner, RegisteredInstance Gateway) Pair(ServerLinkInput input)
    {
        if (instances.Registry.Find(input.From ?? "") is not { } runner || instances.Registry.Find(input.To ?? "") is not { } gateway)
            throw NotFound("Both servers must be registered here.");
        if (runner.Kind != DbDataKit.Trust.SuiteKinds.Runner || gateway.Kind != DbDataKit.Trust.SuiteKinds.Gateway)
            throw new OperationFailedException($"A link pairs a Runner group with a Gateway group; {runner.Name} is a {runner.Kind} and {gateway.Name} is a {gateway.Kind}.");
        return (runner, gateway);
    }

    private ServerLinked WriteLink(ServerLinkInput input)
    {
        var (runner, gateway) = Pair(input);
        var change = services.GetRequiredService<ConsoleGroupLinks>().Link(runner, gateway);
        return new ServerLinked(runner.Name, gateway.Name, change.GatewayAddress!, change.RunnerAddress!, change.Rules, change.Replaced);
    }

    private ServerUnlinked RemoveLink(ServerLinkInput input)
    {
        var (runner, gateway) = Pair(input);
        var change = services.GetRequiredService<ConsoleGroupLinks>().Unlink(runner, gateway);
        return new ServerUnlinked(runner.Name, gateway.Name, change.Rules);
    }

    private ServerLinks ReadLinks()
    {
        var (links, unlinked) = services.GetRequiredService<ConsoleGroupLinks>().Read();
        return new ServerLinks(
            [.. links.Select(l => new GroupLinkSummary(l.RunnerGroup, l.GatewayGroup, l.Runner?.InstanceId, l.Runner?.Name, l.Gateway?.InstanceId, l.Gateway?.Name, l.Allowed, l.Problem))],
            [.. unlinked.Select(u => new UnlinkedGroupSummary(u.Server.InstanceId, u.Server.Name, u.Server.Kind, u.Server.Group!, u.Warning))]);
    }

    private async Task<ServerJoined> JoinAsync(ServerJoinInput input, CancellationToken ct)
    {
        if (instances.Registry.Find(input.Id) is not { } group) throw NotFound("No such server is registered.");
        if (!ConsoleGroupKeys.TakesKey((await instances.StatusAsync(group, ct)).Product))
            throw new OperationFailedException($"{group.Name} is not a server whose group takes its key from the console (a runner).");
        Uri? url = null;
        if (!string.IsNullOrWhiteSpace(input.Url) && !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out url))
            throw new OperationFailedException("The address is an https address, such as https://runner-2.example:7840.");
        var join = await services.GetRequiredService<ConsoleGroupKeys>().JoinAsync(group, url, ct);
        return join.Ok ? new ServerJoined(group.Name, join.Instance, join.Already) : throw new OperationFailedException(join.Error ?? "The instance could not join the group.");
    }

    private async Task<GroupKeyTaken> TakeAsync(GroupKeyTakeInput input, CancellationToken ct)
    {
        if (instances.Registry.Find(input.Id) is not { } group) throw NotFound("No such server is registered.");
        Uri? url = null;
        if (!string.IsNullOrWhiteSpace(input.Url) && !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out url))
            throw new OperationFailedException("The address is an https address, such as https://runner-2.example:7840.");
        var take = await services.GetRequiredService<ConsoleGroupKeys>().TakeAsync(group, url, ct);
        return take.Ok ? new GroupKeyTaken(group.Name, take.Instance, take.Changed) : throw new OperationFailedException(take.Error ?? "The group's key could not be taken.");
    }

    private async Task<JoinTokenMade> MakeTokenAsync(OperationCaller caller, JoinTokenCreateInput input, CancellationToken ct)
    {
        var product = (input.Product ?? "").Trim().ToLowerInvariant();
        var host = product == ConsoleHosts.Product;
        if (!host && !ConsoleJoins.Products.ContainsKey(product)) throw new OperationFailedException($"Choose what joins: {ConsoleHosts.Product} (a machine's host service), or one server: {ConsoleJoins.ProductList}.");
        if (!host && input.Services is { Count: > 0 }) throw new OperationFailedException($"Services are named for a machine's token ({ConsoleHosts.Product}) only.");
        if (host && !string.IsNullOrWhiteSpace(input.Group)) throw new OperationFailedException("A machine's token names a group with its service, such as runner:eu, not on its own.");
        if (!host && !string.IsNullOrWhiteSpace(input.Machine)) throw new OperationFailedException($"A machine is named for a machine's token ({ConsoleHosts.Product}) only.");
        string? machine = null;
        if (host)
        {
            try { machine = ConsoleHosts.CheckMachine(input.Machine); }
            catch (ArgumentException ex) { throw new OperationFailedException($"The machine's join token cannot be made: {ex.Message}", ex); }
        }
        var ceiling = JoinTokens.DefaultCeiling;
        if (input.Roles is { Count: > 0 } roles && (!ServerRoles.TryParse(roles, out ceiling) || ceiling == ServerRole.None))
            throw new OperationFailedException($"'{string.Join(',', roles)}' is not a role ceiling: choose from {string.Join(", ", JoinChoices.Current.Roles)}.");
        if (input.Minutes is { } minutes && (minutes < 1 || minutes > JoinTokens.MaxLifetime.TotalMinutes))
            throw new OperationFailedException($"A token works from 1 to {JoinTokens.MaxLifetime.TotalMinutes:0} minutes.");
        var scope = new JoinScope(product, ceiling, string.IsNullOrWhiteSpace(input.Group) ? null : input.Group.Trim());
        if (scope.Problem() is { } problem) throw new OperationFailedException($"The join token cannot be made: {problem}.");

        var given = string.IsNullOrWhiteSpace(input.Url) ? settings.Public.GetLeftPart(UriPartial.Authority) : input.Url.Trim().TrimEnd('/');
        if (!Uri.TryCreate(given, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps || address.AbsolutePath != "/" || address.Query.Length > 0)
            throw new OperationFailedException($"The console's address '{given}' cannot be used: it is https://, a host and a port, such as https://console.example.com:7800.");
        address = ServerJoin.AddressFor(address);

        var lifetime = input.Minutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null;
        if (host)
        {
            IReadOnlyList<HostGrant> grants = [.. (input.Services ?? []).Select(w => w.Trim().Split(':', 2)).Select(p => new HostGrant(p[0].ToLowerInvariant(), p.Length > 1 ? p[1] : null, [.. ServerRoles.Names(ceiling)]))];
            try { ConsoleHosts.Check(grants); }
            catch (ArgumentException ex) { throw new OperationFailedException($"The machine's join token cannot be made: {ex.Message}", ex); }
            // the machine joins at the console's listener for peers, whose certificate chains to the suite's root the command names
            var fingerprint = joins.RootFingerprint ?? throw new OperationFailedException("The console has no suite authority to name in the command yet.");
            // the operation records its own entry, so the token is not audited twice
            var hostToken = await services.GetRequiredService<ConsoleHosts>().MintAsync(machine!, grants, caller.Person, users.Get(caller.Person)?.DisplayName, lifetime, audited: false, ct: ct);
            return new JoinTokenMade(ConsoleHosts.Command(joins.PeersAddress(address), hostToken.Token, fingerprint, machine!), hostToken.Record.Id, product, [.. ServerRoles.Names(ceiling)], null, hostToken.Record.ExpiresAt, address.IsLoopback)
            {
                Token = hostToken.Token,
                Services = [.. grants.Select(g => g.Group is { } group ? $"{g.Service}:{group}" : g.Service)],
                Machine = machine,
            };
        }
        var (minted, command) = await joins.InviteAsync(scope, address, caller.Person, users.Get(caller.Person)?.DisplayName, lifetime, ct);
        return new JoinTokenMade(command, minted.Record.Id, product, [.. ServerRoles.Names(ceiling)], scope.Group, minted.Record.ExpiresAt, address.IsLoopback);
    }

    private async Task<ServerDone> CancelTokenAsync(string id, CancellationToken ct)
    {
        if (await joins.CancelAsync(id, ct) is not { } token) throw NotFound("There is no such join token.");
        if (token.StateAt(DateTimeOffset.UtcNow) == JoinTokenState.Cancelled) return new ServerDone(id);
        throw new OperationFailedException(token.SpentAt is not null ? "That token was already used: the server it was made for has joined." : "That token no longer works: it ended.") { Reason = OperationFailures.Conflict };
    }

    internal static InstanceSummary Summarise(InstanceStatus s) => Summarise(s, null);

    internal static InstanceSummary Summarise(InstanceStatus s, ConsoleSuiteTrust? trust) => new(
        s.Instance.InstanceId, s.Instance.Name, s.Instance.Url.AbsoluteUri, s.Product, s.Version, s.ApiVersion ?? s.Instance.ApiVersion, s.Reachable, s.Ready, s.Problem, s.Instance.JoinedAt, Generation: s.KnownGeneration, OutsideSupport: s.OutsideSupport,
        Certificate: trust is null ? null : CertificateOf(s.Instance, trust));

    /// <summary>
    /// The server's suite certificates as the console issued them, newest first, with the warning the Servers page shows when the newest one is in the
    /// last third of its life: the server renews it itself two thirds of the way through, so one that has not is not reaching the console.
    /// </summary>
    public static CertificateSummary CertificateOf(RegisteredInstance instance, ConsoleSuiteTrust trust, DateTimeOffset? now = null)
    {
        var issued = trust.CertificatesOf(instance.InstanceId);
        var at = now ?? DateTimeOffset.UtcNow;
        var newest = issued.FirstOrDefault(c => !c.Revoked);
        string? warning = null;
        if (newest.Name is not null && (newest.NotAfter - at).TotalDays < CertificateDescription.SuiteRenewBeforeDays)
            warning = $"Its suite certificate ends {newest.NotAfter:yyyy-MM-dd} and it has not renewed it: a server renews its certificate itself two thirds of the way through its life, so this one has not reached the console's listener for peers. Its links on Monitoring say why.";
        return new CertificateSummary(newest.Name is null ? null : newest.NotAfter, newest.Name is null ? null : newest.IssuedAt,
            [.. issued.Select(c => new IssuedCertificateSummary(c.Name.ToString(), c.IssuedAt, c.NotAfter, c.Revoked))], warning);
    }
}
