using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>The input of an operation that lists and takes nothing.</summary>
public sealed record ServerListInput;

/// <summary>The input of an operation that acts on one server by its id or name.</summary>
public sealed record ServerIdInput([property: Description("The server's instance id or name, as server list gives it.")] string Id);

/// <summary>The servers this console manages.</summary>
public sealed record ServerList(IReadOnlyList<InstanceSummary> Servers);

/// <summary>The servers that announced themselves and wait for an administrator to confirm them.</summary>
public sealed record PendingServerList(IReadOnlyList<PendingSummary> Servers);

public sealed record ServerPairInput(
    [property: Description("The server's https address, such as https://runner.example:7840.")] string Url,
    [property: Description("A pairing code made on that server.")] string Code,
    [property: Description("What the console calls the server; the server's own name when left out.")] string? Name = null);

public sealed record ServerLinkInput(
    [property: Description("The server that tells the other (a Runner): its id or name.")] string From,
    [property: Description("The server it pairs with (a Gateway): its id or name.")] string To,
    [property: Description("What the first server calls the second; the second's name, made into an id, when left out.")] string? Name = null);

public sealed record ServerLinked(string From, string To, string Name);

public sealed record ServerJoinInput(
    [property: Description("The server whose group the instance joins: its id or name.")] string Id,
    [property: Description("The address of another instance of the group; left out to hand the key to the registered instance again.")] string? Url = null,
    [property: Description("A pairing code made on that instance.")] string? Code = null);

public sealed record ServerJoined(string Server, string? Instance, bool Already);

public sealed record GroupKeyTakeInput(
    [property: Description("The server whose group's key the console takes (a Runner or a Gateway): its id or name.")] string Id,
    [property: Description("The address of the instance of the group that sends its key; the registered instance when left out.")] string? Url = null,
    [property: Description("A pairing code made on that instance, when an address is given.")] string? Code = null);

public sealed record GroupKeyTaken(string Server, string Instance, bool Changed);

/// <summary>What an operation removed, by its id.</summary>
public sealed record ServerDone(string Id);

public sealed record JoinTokenList(IReadOnlyList<WaitingJoinToken> Tokens);

public sealed record JoinTokenCreateInput(
    [property: Description("What the token is for: host (the services of a machine's host service, named in services), or one server: gateway, runner, workspace, proxy-x64 (the 64-bit ODBC proxy) or proxy-x32 (the 32-bit one).")] string Product,
    [property: Description("The role ceiling the console is paired with on that server: viewer, operator, author, approver, admin or publisher; admin when left out.")] IReadOnlyList<string>? Roles = null,
    [property: Description("The group the server joins; none when left out.")] string? Group = null,
    [property: Description("How long the token works, 1 to 1440 minutes; 15 when left out.")] int? Minutes = null,
    [property: Description("The address the server's machine reaches the console at; the console's own public address when left out.")] string? Url = null,
    [property: Description("For host: the services the machine may join, each gateway, runner or workspace, a Gateway's or a Runner's group after a colon (runner:eu).")] IReadOnlyList<string>? Services = null);

public sealed record JoinTokenIdInput([property: Description("The token's id, as join-token list gives it.")] string Id);

/// <summary>
/// The servers this console manages, as operations: list them, confirm or reject a server that announced itself, pair one by its code, link a Runner
/// with a Gateway, join an instance to its group, forget one, and the join tokens a server joins with. The Servers screens (<see cref="InstancesController"/>,
/// <see cref="JoinTokensController"/>) and an agent call these through the pipeline as the signed-in person. Each needs <c>admin</c> on the console, since
/// pairing gives the console's signing key to another machine; the pipeline checks it, and nothing here does. <c>join-token create</c> stores a role
/// ceiling as data and <c>join-token list</c> shows the stored ones; both are marked so.
/// Design: docs/agent-tools.md#the-consoles-servers
/// </summary>
public sealed class ServerAreaOperations(ConsoleInstances instances, ConsoleRelay relay, PendingInstances pending, ConsoleJoins joins, ConsoleSettings settings, DbDataKit.State.IUserAccounts users, IServiceProvider services)
{
    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    private static Traits Removes => TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes;

    private static Traits GivesSecret => TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Outward;

    public Operation<ServerListInput, ServerList> List => new("server", "list", "Lists the servers this console manages, with how each is: reachable, ready, its version and any problem", EffectClass.OfflineOnly,
        async (_, _, ct) => new ServerList([.. (await instances.StatusOfAllAsync(ct)).Select(s => Summarise(s, services.GetService(typeof(ConsoleCertificateRenewal)) as ConsoleCertificateRenewal))]))
    { Needs = Admin };

    public Operation<ServerListInput, PendingServerList> PendingList => new("server", "pending-list", "Lists the servers that announced themselves and wait to be confirmed (never their codes)", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new PendingServerList([.. pending.All().Select(p => new PendingSummary(p.InstanceId, p.Name, p.Product, p.Url.AbsoluteUri, p.LastSeen))])))
    { Needs = Admin };

    public Operation<ServerIdInput, InstanceSummary> Confirm => new("server", "confirm", "Pairs with a server that announced itself and waits, giving it the console's signing key", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await PairedAsync(() => instances.ConfirmAsync(pending, input.Id, ct), ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true, Traits = GivesSecret };

    public Operation<ServerIdInput, ServerDone> Reject => new("server", "reject", "Forgets a server that waits without pairing; it is listed again while it keeps announcing", EffectClass.RepoFilesOnly,
        (_, input, _) => pending.Remove(input.Id) ? Task.FromResult(new ServerDone(input.Id)) : throw NotFound("No such server is waiting."))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    public Operation<ServerPairInput, InstanceSummary> Pair => new("server", "pair", "Pairs with a server by its address and a pairing code made on it, giving it the console's signing key", EffectClass.RepoFilesOnly,
        async (_, input, ct) =>
        {
            if (!Uri.TryCreate(input.Url?.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new OperationFailedException("The address is an https address, such as https://runner.example:7840.");
            return await PairedAsync(() => instances.PairAsync(url, input.Code ?? "", input.Name, ct), ct);
        })
    { Needs = Admin, TargetInput = ["url"], AsksEveryTime = true, Traits = GivesSecret };

    public Operation<ServerLinkInput, ServerLinked> Link => new("server", "link", "Pairs a Runner with a Gateway this console manages, so the Runner tells the Gateway's cache when it wrote data", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await LinkAsync(input, ct))
    { Needs = Admin, TargetInput = ["from"] };

    public Operation<ServerJoinInput, ServerJoined> Join => new("server", "join", "Hands an instance the key of its server's group (a Runner's), pairing it first when its address and a code are given", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await JoinAsync(input, ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true, Traits = GivesSecret };

    public Operation<ServerIdInput, ServerDone> Forget => new("server", "forget", "Forgets a server this console manages: its screens and its calls through the console end", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await ForgetAsync(input.Id, ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true, Traits = Removes };

    /// <summary>Forgets a server, and the identity home with it when the server is the Gateway that serves the console's home.</summary>
    private async Task<ServerDone> ForgetAsync(string id, CancellationToken ct)
    {
        var found = instances.Registry.Find(id) ?? throw NotFound("No such server is registered.");
        if (!instances.Remove(found.InstanceId)) throw NotFound("No such server is registered.");
        if (services.GetService(typeof(ConsoleHome)) is ConsoleHome home) await home.ForgetAsync(found.InstanceId, ct);
        return new ServerDone(id);
    }

    public Operation<ServerListInput, JoinTokenList> TokenList => new("join-token", "list", "Lists the join tokens still waiting to be used, never their values", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new JoinTokenList([.. joins.Waiting().Select(t => new WaitingJoinToken(t.Id, t.Product, [.. ServerRoles.Names(t.Ceiling)], t.Group, t.MadeByName ?? t.MadeBy, t.MadeAt, t.ExpiresAt, t.Tries))])))
    { Needs = Admin, StoresRoles = true };

    public Operation<JoinTokenCreateInput, JoinTokenMade> TokenCreate => new("join-token", "create", "Makes a join token and the command that spends it on the server's machine; the command is shown once", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(MakeToken(caller, input)))
    { Needs = Admin, TargetInput = ["product"], AsksEveryTime = true, StoresRoles = true, Traits = GivesSecret };

    public Operation<JoinTokenIdInput, ServerDone> TokenCancel => new("join-token", "cancel", "Cancels a join token that waits, so the command made with it joins nothing", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(CancelToken(input.Id)))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    public Operation<GroupKeyTakeInput, GroupKeyTaken> GroupKeyTake => new("group-key", "take",
        "Replaces the console's copy of a group's key with the key an instance of the group holds, which opens the group's state; the repair of a copy that is lost or wrong", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await TakeAsync(input, ct))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true };

    /// <summary>Every operation of the servers area, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [List, PendingList, Confirm, Reject, Pair, Link, Join, GroupKeyTake, Forget, TokenList, TokenCreate, TokenCancel];

    private static OperationFailedException NotFound(string message) => new(message) { Reason = OperationFailures.NotFound };

    private async Task<InstanceSummary> PairedAsync(Func<Task<RegisteredInstance>> pair, CancellationToken ct)
    {
        RegisteredInstance paired;
        try { paired = await pair(); }
        catch (PairingFailedException ex) { throw new OperationFailedException(ex.Message, ex); }
        catch (IncompatibleServerException ex) { throw new OperationFailedException(ex.Message, ex); }
        // a server whose group takes its key from the console (a Runner) is joined to its group at once; the pairing stands when that fails
        var join = await services.GetRequiredService<ConsoleGroupKeys>().JoinPairedAsync(paired, ct);
        return Summarise(await instances.StatusAsync(paired, ct)) with { GroupJoin = join is { Ok: false } ? join.Error : null };
    }

    private async Task<ServerLinked> LinkAsync(ServerLinkInput input, CancellationToken ct)
    {
        if (instances.Registry.Find(input.From ?? "") is not { } publisher || instances.Registry.Find(input.To ?? "") is not { } target)
            throw NotFound("Both servers must be registered here.");
        if (publisher.InstanceId == target.InstanceId) throw new OperationFailedException("A server cannot be paired with itself.");
        var (from, to) = (await instances.StatusAsync(publisher, ct), await instances.StatusAsync(target, ct));
        if (from.Product is null || !LinkRoutes.TryGetValue(from.Product, out var route) || to.Product != ServerProducts.Gateway)
            throw new OperationFailedException($"Linking pairs a runner with a gateway; {publisher.Name} is {from.Product ?? "not reachable"} and {target.Name} is {to.Product ?? "not reachable"}.");

        var name = string.IsNullOrWhiteSpace(input.Name) ? Slug(target.Name) : input.Name.Trim();
        var (codeStatus, code) = await relay.CallAsync(target, HttpMethod.Post, PairingCodeIssuer.Path, new { name = $"{publisher.Name} ({LinkLabels[from.Product]})", minutes = 5 }, ct);
        if (codeStatus != 200 || code?["code"]?.GetValue<string>() is not { } text)
            throw new OperationFailedException($"{target.Name} would not make a pairing code: {code?["error"]?.GetValue<string>() ?? "no answer"}");

        var (status, answer) = await relay.CallAsync(publisher, HttpMethod.Post, route, new { name, url = target.Url.AbsoluteUri.TrimEnd('/'), code = text }, ct);
        return status == 200
            ? new ServerLinked(publisher.Name, target.Name, name)
            : throw new OperationFailedException($"{publisher.Name} could not pair with {target.Name}: {answer?["error"]?.GetValue<string>() ?? "no answer"}");
    }

    private async Task<ServerJoined> JoinAsync(ServerJoinInput input, CancellationToken ct)
    {
        if (instances.Registry.Find(input.Id) is not { } group) throw NotFound("No such server is registered.");
        if (!ConsoleGroupKeys.TakesKey((await instances.StatusAsync(group, ct)).Product))
            throw new OperationFailedException($"{group.Name} is not a server whose group takes its key from the console (a runner).");
        Uri? url = null;
        if (!string.IsNullOrWhiteSpace(input.Url) && !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out url))
            throw new OperationFailedException("The address is an https address, such as https://runner-2.example:7840.");
        var join = await services.GetRequiredService<ConsoleGroupKeys>().JoinAsync(group, url, input.Code, ct);
        return join.Ok ? new ServerJoined(group.Name, join.Instance, join.Already) : throw new OperationFailedException(join.Error ?? "The instance could not join the group.");
    }

    private async Task<GroupKeyTaken> TakeAsync(GroupKeyTakeInput input, CancellationToken ct)
    {
        if (instances.Registry.Find(input.Id) is not { } group) throw NotFound("No such server is registered.");
        Uri? url = null;
        if (!string.IsNullOrWhiteSpace(input.Url) && !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out url))
            throw new OperationFailedException("The address is an https address, such as https://runner-2.example:7840.");
        var take = await services.GetRequiredService<ConsoleGroupKeys>().TakeAsync(group, url, input.Code, ct);
        return take.Ok ? new GroupKeyTaken(group.Name, take.Instance, take.Changed) : throw new OperationFailedException(take.Error ?? "The group's key could not be taken.");
    }

    private JoinTokenMade MakeToken(OperationCaller caller, JoinTokenCreateInput input)
    {
        var product = (input.Product ?? "").Trim().ToLowerInvariant();
        var host = product == ConsoleHosts.Product;
        if (!host && !ConsoleJoins.Products.ContainsKey(product)) throw new OperationFailedException($"Choose what joins: {ConsoleHosts.Product} (a machine's host service), or one server: {ConsoleJoins.ProductList}.");
        if (!host && input.Services is { Count: > 0 }) throw new OperationFailedException($"Services are named for a machine's token ({ConsoleHosts.Product}) only.");
        if (host && !string.IsNullOrWhiteSpace(input.Group)) throw new OperationFailedException("A machine's token names a group with its service, such as runner:eu, not on its own.");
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
            // a machine that reaches the console through the front of the console's machine is served the front's certificate, and pins that one
            var fingerprint = services.GetService<ConsoleFront>()?.FingerprintFor(address.Host) ?? joins.CertificateFingerprint
                ?? throw new OperationFailedException("The console has no certificate to name in the command yet.");
            // the operation records its own entry, so the token is not audited twice
            var hostToken = services.GetRequiredService<ConsoleHosts>().Mint(grants, caller.Person, users.Get(caller.Person)?.DisplayName, lifetime, audited: false);
            return new JoinTokenMade(ConsoleHosts.Command(address, hostToken.Token, fingerprint), hostToken.Record.Id, product, [.. ServerRoles.Names(ceiling)], null, hostToken.Record.ExpiresAt, address.IsLoopback)
            {
                Token = hostToken.Token,
                Services = [.. grants.Select(g => g.Group is { } group ? $"{g.Service}:{group}" : g.Service)],
            };
        }
        var (minted, command) = joins.Invite(scope, address, caller.Person, users.Get(caller.Person)?.DisplayName, lifetime);
        return new JoinTokenMade(command, minted.Record.Id, product, [.. ServerRoles.Names(ceiling)], scope.Group, minted.Record.ExpiresAt, address.IsLoopback);
    }

    private ServerDone CancelToken(string id)
    {
        if (joins.Cancel(id) is not { } token) throw NotFound("There is no such join token.");
        if (token.StateAt(DateTimeOffset.UtcNow) == JoinTokenState.Cancelled) return new ServerDone(id);
        throw new OperationFailedException(token.SpentAt is not null ? "That token was already used: the server it was made for has joined." : "That token no longer works: it ended.") { Reason = OperationFailures.Conflict };
    }

    /// <summary>The call that makes a server pair with a gateway, by product: the pairing a runner keeps to tell a gateway's cache that data changed.</summary>
    private static readonly Dictionary<string, string> LinkRoutes = new(StringComparer.Ordinal) { [ServerProducts.Runner] = "/api/v1/gateways" };

    private static readonly Dictionary<string, string> LinkLabels = new(StringComparer.Ordinal) { [ServerProducts.Runner] = "Runner" };

    private static string Slug(string name)
    {
        var slug = new string([.. name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-')]).Trim('-');
        return slug.Length == 0 ? "gateway" : slug;
    }

    internal static InstanceSummary Summarise(InstanceStatus s) => Summarise(s, null);

    internal static InstanceSummary Summarise(InstanceStatus s, ConsoleCertificateRenewal? renewal) => new(
        s.Instance.InstanceId, s.Instance.Name, s.Instance.Url.AbsoluteUri, s.Product, s.Version, s.ApiVersion ?? s.Instance.ApiVersion, s.Reachable, s.Ready, s.Problem, s.Instance.PairedAt, Generation: s.KnownGeneration, OutsideSupport: s.OutsideSupport,
        Certificate: CertificateOf(s.Instance, renewal));

    /// <summary>The server's management certificate as the console knows it, with the warning the Servers page shows when a renewal is due and has not happened.</summary>
    public static CertificateSummary CertificateOf(RegisteredInstance instance, ConsoleCertificateRenewal? renewal, DateTimeOffset? now = null)
    {
        var current = DbDataKit.Web.Trust.TrustedCertificates.Current(instance.Trusted);
        var state = renewal?.States.GetValueOrDefault(instance.InstanceId);
        var notAfter = state?.NotAfter ?? current?.Expires;
        var at = now ?? renewal?.Now ?? DateTimeOffset.UtcNow;
        var window = renewal?.RenewBeforeDays ?? DbDataKit.Hosting.Certificates.CertificateOptions.DefaultRenewBeforeDays;
        string? warning = null;
        if (notAfter is { } end && (end - at).TotalDays < window)
            warning = $"Its certificate ends {end:yyyy-MM-dd} and has not been renewed yet" + (state?.Problem is { } why ? $": {why}."
                : state?.Checked is null ? ": the console has not reached it since it started." : ". The console renews it on a weekday during the day.");
        else if (state?.NamesCovered == false)
            warning = $"Its certificate no longer covers the server's names and has not been renewed yet" + (state.Problem is { } why ? $": {why}." : ".");
        return new CertificateSummary(notAfter, instance.Renewed, state?.Checked,
            [.. instance.Trusted.Select(c => new TrustedCertificateSummary(c.Fingerprint, c.Added, c.Expires, c.Seen, c.Fingerprint == current?.Fingerprint))], warning, state?.Problem);
    }
}
