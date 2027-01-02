using DbDataKit.Hosting.Startup;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The host service's work on the service containers: at its start it adopts the containers it finds running as the settings ask, replaces those
/// made from other settings, starts the rest and removes those of services the machine no longer runs; then it watches them and starts again a
/// container that stops. Before it starts a service other than the console, it joins it to the console that runs beside it (<see cref="ServiceJoins"/>),
/// or to the console on another machine that <c>dbdatakit join</c> named (<see cref="RemoteServiceJoins"/>).
/// Every call to the platform goes through <see cref="IServiceContainers"/>.
/// Design: docs/host-service.md#what-the-host-does-at-its-start
/// </summary>
public sealed partial class ServiceHost(HostSettings settings, IServiceContainers platform, ILogger? log = null, TimeProvider? clock = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Restart> restarts = new(StringComparer.Ordinal);
    private readonly ServiceJoins joins = new(platform, clock);
    // the services started while the console could not make their join request; the watch joins them once it can
    private readonly HashSet<string> unjoined = new(StringComparer.Ordinal);
    // each service's instance id, as the service told it, which the console lists it under once it joined
    private readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    // the services started again with an id the host did not know yet: whether the console lists them is asked once they run and tell it
    private readonly HashSet<string> unverified = new(StringComparer.Ordinal);
    // the state database the host starts itself, when the settings name its image; and its container's id once it answers
    private readonly HostStateServer? stateServer = settings.State?.Image is null ? null : new HostStateServer(settings, platform, log, clock);
    private string? stateContainer;
    // the OpenBao node of a zone the trust policy places on this machine, when the settings name the image; and its container's id once it has its files
    private HostVaultNode? vaultNode;
    private string? vaultContainer;

    /// <summary>Where the vault node's seal key and certificate come from; null: the host's key folder (<see cref="HostVaultSecrets"/>).</summary>
    public IVaultNodeSecrets? VaultSecrets { get; init; }

    /// <summary>Keeps the vault node's certificate current, from the console; null on a host that holds no suite certificate's keeper.</summary>
    public HostVaultCertificate? VaultCertificate { get; init; }

    /// <summary>Keeps the certificate of the zone's reconciler on this machine current, for a machine that holds a node; null for none.</summary>
    public HostVaultCertificate? ReconcilerCertificate { get; init; }

    /// <summary>Writes the zone's OpenBao rules from its part of the policy, on a machine that holds a node; null for none.</summary>
    public HostVaultReconciler? VaultReconciler { get; init; }

    /// <summary>Gets the zone's seal key for the vault node and gives it to the cluster's other hosts; null on a host that runs no node.</summary>
    public HostVaultSealKey? VaultSealKey { get; init; }

    /// <summary>Sets the zone's cluster up when this host runs its first node; null on a host that runs no node.</summary>
    public HostVaultSetUp? VaultSetUp { get; init; }

    /// <summary>Looks at the zone's cluster through the node and takes its snapshots, recording both as the host's links; null on a host that runs no node.</summary>
    public HostVaultWatch? VaultWatch { get; init; }

    /// <summary>Keeps, searches and copies the audit log of the node's container; null on a host that runs no node.</summary>
    public HostVaultAudit? VaultAudit { get; init; }

    /// <summary>Where the trust policy places this machine's vault node; null: the policy the host holds (<see cref="HostVaultPlace"/>).</summary>
    public Func<(HostVaultNodeSettings? Node, string? Why)>? VaultPlace { get; init; }

    private HostVaultNode? VaultNode => settings.VaultImage is null ? null
        : vaultNode ??= new HostVaultNode(settings, platform, VaultSecrets ?? new HostVaultSecrets(settings.KeyFolder, HostMasterKey.For(settings, HostSettingsFile.DefaultPath)),
            VaultPlace ?? new HostVaultPlace(settings, settings.SuiteTrust(), log).Current, log);
    // the egress sidecar and its networks with the gateway network; its container's id once it runs, and whether it has its settings since the
    // services last started
    // each service's outbound list as the console last gave it, which the sidecar applies
    private readonly (EgressLists Lists, EgressSidecar? Sidecar) egressParts = EgressPartsOf(settings, platform, log);
    private EgressLists lists => egressParts.Lists;
    private EgressSidecar? egress => egressParts.Sidecar;
    private string? egressContainer;
    private bool egressApplied;
    // the services whose login in the state container is not made yet, or whose password is not in their store; the watch tries again
    private readonly HashSet<string> withoutLogin = new(StringComparer.Ordinal);
    // why the host last did not start each service, until it starts it; the call health reports it
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> refused = new(StringComparer.Ordinal);

    /// <summary>The settings the host runs with.</summary>
    public HostSettings Settings => settings;

    private static (EgressLists, EgressSidecar?) EgressPartsOf(HostSettings settings, IServiceContainers platform, ILogger? log)
    {
        var lists = EgressLists.Load(settings.Folders);
        return (lists, settings.Network == HostNetwork.Gateway ? new EgressSidecar(settings, platform, lists, log) : null);
    }

    /// <summary>Each service's outbound list as the console last gave it.</summary>
    public EgressLists Lists => lists;

    /// <summary>
    /// The host API's call <c>outbound</c>, which only the console's container makes: <c>{"service": "runner", "entries": [...]}</c> (<c>null</c>
    /// entries: the service's own list allows every destination) keeps the list as the one the egress sidecar applies for the service and gives the
    /// running sidecar its settings again at once. Answers <c>{"outbound": {"service", "changed", "applied", "note"}}</c>; an entry the sidecar cannot
    /// apply is refused naming it.
    /// Design: docs/host-service.md#what-each-service-may-reach
    /// </summary>
    public async Task<System.Text.Json.Nodes.JsonObject> OutboundAsync(System.Text.Json.Nodes.JsonObject request, CancellationToken cancel)
    {
        var name = request["service"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (name is null || HostedService.Find(name) is null)
            return new System.Text.Json.Nodes.JsonObject { ["error"] = $"the call outbound names a service, one of {string.Join(", ", DbDataKit.Hosting.Startup.SuiteServices.All.Select(HostedService.NameOf))}" };
        IReadOnlyList<string>? entries = null;
        if (request["entries"] is System.Text.Json.Nodes.JsonArray array)
        {
            if (array.Any(e => e is not System.Text.Json.Nodes.JsonValue ev || !ev.TryGetValue<string>(out _)))
                return new System.Text.Json.Nodes.JsonObject { ["error"] = "the entries of the call outbound are text, such as https://api.example.com" };
            entries = [.. array.Select(e => e!.GetValue<string>())];
        }
        else if (request["entries"] is not null)
            return new System.Text.Json.Nodes.JsonObject { ["error"] = "the entries of the call outbound are a list, or null for a service whose own list allows every destination" };
        bool changed;
        try { changed = lists.Set(name, entries); }
        catch (DbDataKit.Outbound.OutboundSettingsException e) { return new System.Text.Json.Nodes.JsonObject { ["error"] = e.Message }; }
        if (changed) log.LogInformation("The console gave the {Service}'s outbound list: {Entries}.", name, entries is null ? "every destination" : entries.Count == 0 ? "nothing" : string.Join(", ", entries));
        var applied = false;
        if (changed && egress is not null && egressContainer is not null) applied = egressApplied = await egress.ApplyAsync(egressContainer, cancel);
        string? note = egress is null
            ? $"The host runs with `network: {HostNetworks.Relay}`: the {name} checks its own list, and no sidecar applies it."
            : entries is null
                ? $"The {name}'s own list allows every destination, and the egress sidecar forwards only what a list names: the {name} reaches nothing outside the machine's containers until its list names what it reaches."
                : changed && !applied ? "The egress sidecar is not running yet; it applies the list when the host starts it." : null;
        if (entries is null && egress is not null) log.LogWarning("{Note}", note);
        return new System.Text.Json.Nodes.JsonObject
        {
            ["outbound"] = new System.Text.Json.Nodes.JsonObject { ["service"] = name, ["changed"] = changed, ["applied"] = applied, ["note"] = note },
        };
    }

    /// <summary>
    /// The host API's endpoint in each container, or null for a host that serves none: each container then gets the host's relay folder and the
    /// variable that names its endpoint, and the host starts the container's relay once it runs and again whenever it finds the relay gone.
    /// </summary>
    public HostEndpoints? Endpoints { get; init; }

    /// <summary>
    /// The suite's signer, on the machine whose host runs the console from its own image (<see cref="HostSigner"/>); null when this host runs none,
    /// and the console then keeps the suite's keys in its own process.
    /// </summary>
    public HostSigner? Signer { get; init; }

    /// <summary>The daily copy of the signer's records (<see cref="HostSignerCopies"/>), written at each look once a day; null when this host runs no signer.</summary>
    public HostSignerCopies? SignerCopies { get; init; }

    private string? signerContainer;

    /// <summary>
    /// How the services join a console on another machine (<see cref="HostSettings.Console"/>); null when the console runs here, or the machine has
    /// not joined one.
    /// </summary>
    public RemoteServiceJoins? RemoteJoins { get; init; }

    /// <summary>
    /// The host's suite trust: the keeper renews the host's certificate and fetches the policy from the console it joined, here or on another machine,
    /// and the host's link health records each call; null for a host that joins no console.
    /// </summary>
    public DbDataKit.Trust.SuiteTrustKeeper? Trust { get; init; }

    /// <summary>The join of the console's machine to its own console, for the host's suite certificate; null on any other machine.</summary>
    public ConsoleMachineJoin? OwnJoin { get; init; }

    // why the host's own join last failed, so it is logged when it changes; and when it tries next, after a wait that doubles at each failure
    private string? ownJoinProblem;
    private DateTimeOffset ownJoinNext = DateTimeOffset.MinValue;
    private TimeSpan ownJoinWait = TimeSpan.Zero;

    private DateTimeOffset trustKept = DateTimeOffset.MinValue;

    /// <summary>
    /// Brings the platform to what the settings ask, and returns each service's state. A service whose image or host folder is not right is not started,
    /// and its state says why; the other services start all the same.
    /// </summary>
    public async Task<IReadOnlyList<ServiceStatus>> StartAsync(CancellationToken cancel)
    {
        var mine = await platform.ListAsync(settings.Prefix, cancel);
        var names = settings.Services.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        if (stateServer is not null) names.Add(HostStateServer.Service);
        if (settings.VaultImage is not null) names.Add(VaultNodeContainerSpec.Service);
        if (egress is not null) names.Add(GatewayNetwork.Service);
        if (Signer is not null) names.Add(HostSigner.Service);
        foreach (var stale in mine.Where(c => c.Service is null || !names.Contains(c.Service)))
        {
            log.LogInformation("The host removes the container {Container}: this machine no longer runs the {Service} (its volume is kept).", stale.Name, stale.Service);
            await platform.RemoveAsync(stale.Id, cancel);
        }
        // with the gateway network, its networks and the sidecar first: a service starts only on networks whose one way out is the sidecar
        if (egress is not null)
        {
            if (!await egress.PrepareAsync(cancel))
                return [.. settings.Services.Select(s => Refused(s, $"the networks of the gateway network could not be made: {egress.Blocked ?? "the host's log says why"}."))];
            egressContainer = await egress.EnsureAsync(cancel);
        }
        // the state database first: each service makes its state at its start, with the login the host makes there
        if (stateServer is not null) stateContainer = await stateServer.EnsureAsync(cancel);
        // the vault node before the services: a service reads its secrets from it as it starts
        if (VaultNode is { } node)
        {
            await KeepVaultSealKeyAsync(node, cancel);
            await KeepVaultCertificateAsync(node, cancel);
            vaultContainer = await node.EnsureAsync(cancel);
            await SetUpVaultAsync(node, cancel);
        }
        // the signer before the console: the console reaches it at its start
        if (Signer is not null) signerContainer = await Signer.EnsureAsync(cancel);
        var statuses = new List<ServiceStatus>();
        foreach (var service in settings.Services)
        {
            // a command that stopped the service on purpose (a rotation of the master key, a reset of its login) starts it again itself
            using var held = await ServiceLock.TakeAsync(settings.Folders, service.Name, ServiceLock.Wait, cancel);
            if (held is null)
            {
                statuses.Add(new ServiceStatus(service.Name, null, null, null, $"another dbdatakit command works on it (it holds {ServiceLock.PathOf(settings.Folders, service.Name)}); the watch looks at it again"));
                continue;
            }
            statuses.Add(await StartServiceAsync(service, waitForConsole: true, cancel));
        }
        // the sidecar learns the services' addresses for the ports they publish once they run
        if (egressContainer is not null) egressApplied = await egress!.ApplyAsync(egressContainer, cancel);
        return statuses;
    }

    /// <summary>Each service's state as the platform reports it, without changing anything.</summary>
    public async Task<IReadOnlyList<ServiceStatus>> StatusAsync(CancellationToken cancel)
    {
        var statuses = new List<ServiceStatus>();
        foreach (var service in settings.Services)
        {
            var found = await platform.FindAsync(ContainerName(service), cancel);
            statuses.Add((found is null || found.Host != settings.Prefix
                ? new ServiceStatus(service.Name, null, null, null, refused.GetValueOrDefault(service.Name) ?? "no container")
                : new ServiceStatus(service.Name, found.Id, found.State, found.Health, null)) with { Image = service.Image });
        }
        if (stateServer is not null)
        {
            var found = await platform.FindAsync(stateServer.ContainerName, cancel);
            statuses.Add((found is null || found.Host != settings.Prefix
                ? new ServiceStatus(HostStateServer.Service, null, null, null, "no container")
                : new ServiceStatus(HostStateServer.Service, found.Id, found.State, found.Health, null)) with { Image = settings.State?.Image });
        }
        if (VaultNode is { } node)
        {
            var found = await platform.FindAsync(node.ContainerName, cancel);
            if (found is not null && found.Host != settings.Prefix) found = null;
            var (placed, why) = node.Placed();
            // a machine the policy places no node on shows none, unless a container of its node is still there
            if (placed is not null || found is not null)
                statuses.Add((found is null
                    ? new ServiceStatus(VaultNodeContainerSpec.Service, null, null, null, "no container")
                    : new ServiceStatus(VaultNodeContainerSpec.Service, found.Id, found.State, found.Health, placed is null ? why : null)) with { Image = placed?.Image ?? settings.VaultImage });
        }
        // the signer: the one this host runs, or, for a command that only looks, a container of the signer this host made
        if (HostSigner.RunsFor(settings))
        {
            var found = await platform.FindAsync(HostSigner.ContainerNameOf(settings), cancel);
            if (found is not null && found.Host != settings.Prefix) found = null;
            if (Signer is not null)
                statuses.Add((found is null
                    ? new ServiceStatus(HostSigner.Service, null, null, null, Signer.Problem ?? "no container")
                    : new ServiceStatus(HostSigner.Service, found.Id, found.State, found.Health, Signer.Problem)) with { Image = Signer.Image });
            else if (found is not null)
                statuses.Add(new ServiceStatus(HostSigner.Service, found.Id, found.State, found.Health, null));
        }
        if (egress is not null)
        {
            var found = await platform.FindAsync(egress.ContainerName, cancel);
            statuses.Add((found is null || found.Host != settings.Prefix
                ? new ServiceStatus(GatewayNetwork.Service, null, null, null, egress.Blocked ?? "no container")
                : new ServiceStatus(GatewayNetwork.Service, found.Id, found.State, found.Health, null)) with { Image = settings.Egress });
        }
        return statuses;
    }

    /// <summary>
    /// The last <paramref name="lines"/> lines of the output of the container of <paramref name="service"/> (a service the settings name, or
    /// <c>state</c>), as the platform keeps it; null when the service has no container of this host or the platform keeps no output.
    /// </summary>
    public async Task<string?> LogsAsync(string service, int lines, CancellationToken cancel)
    {
        if (platform is not IContainerLogs logs) return null;
        var name = service == HostStateServer.Service && stateServer is not null ? stateServer.ContainerName
            : service == VaultNodeContainerSpec.Service && VaultNode is { } node ? node.ContainerName
            : service == HostSigner.Service && HostSigner.RunsFor(settings) ? HostSigner.ContainerNameOf(settings)
            : settings.Services.FirstOrDefault(s => s.Name == service) is { } hosted ? ContainerName(hosted) : null;
        if (name is null) return null;
        // a container the host removes between the look and the read (it makes a service's container again, or a handover takes it back) is looked for
        // once more, so the output read is that of the container now under the name
        for (var look = 0; look < 2; look++)
        {
            if (await platform.FindAsync(name, cancel) is not { } found || found.Host != settings.Prefix) return null;
            if (await logs.TailAsync(found.Id, lines, cancel) is { } text) return text;
        }
        return null;
    }

    /// <summary>
    /// The host API's call <c>vault-audit</c>, the console's search of the audit log of this machine's vault node:
    /// <c>{"certificate", "from", "to", "limit"}</c>, each optional. Answers <c>{"audit": {"zone", "node", "entries": [...], "truncated"}}</c>, or
    /// <c>{"unavailable": why}</c> when the machine runs no node or its log cannot be read now.
    /// </summary>
    public async Task<System.Text.Json.Nodes.JsonObject> VaultAuditAsync(System.Text.Json.Nodes.JsonObject request, CancellationToken cancel)
    {
        System.Text.Json.Nodes.JsonObject Unavailable(string why) => new() { ["unavailable"] = why };
        if (VaultAudit is null || VaultNode is not { } node || node.Placed().Node is not { } placed)
            return Unavailable("The host of this machine runs no vault node, so it keeps no audit log.");
        if (vaultContainer is null || await platform.FindAsync(vaultContainer, cancel) is not { State: ServiceContainerState.Running })
            return Unavailable($"The vault node of the zone {placed.Zone} is not running, so its audit log cannot be read now.");
        DateTimeOffset? Time(string name) => request[name] is null ? null
            : DateTimeOffset.TryParse((string?)request[name], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at
            : throw new FormatException($"'{name}' is not a time: '{request[name]}'");
        try
        {
            var limit = request["limit"] is System.Text.Json.Nodes.JsonValue l && l.TryGetValue<int>(out var n) ? n : DbDataKit.Trust.VaultAuditQuery.DefaultEntries;
            var certificate = (string?)request["certificate"];
            if (certificate?.Length > 200) return new System.Text.Json.Nodes.JsonObject { ["error"] = "the certificate name is longer than 200 characters" };
            var found = await VaultAudit.SearchAsync(placed, vaultContainer, new DbDataKit.Trust.VaultAuditQuery(certificate, Time("from"), Time("to"), limit), cancel);
            // an answer is one line of at most MaxLine bytes: keep fewer of the oldest entries until it fits
            var keep = found.Entries.Count;
            while (true)
            {
                var answer = new System.Text.Json.Nodes.JsonObject
                {
                    ["audit"] = System.Text.Json.JsonSerializer.SerializeToNode(
                        found with { Entries = [.. found.Entries.Take(keep)], Truncated = found.Truncated || keep < found.Entries.Count }, System.Text.Json.JsonSerializerOptions.Web),
                };
                if (System.Text.Encoding.UTF8.GetByteCount(answer.ToJsonString()) < DbDataKit.Secrets.Store.HostApiProtocol.MaxLine) return answer;
                keep /= 2;
            }
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or IOException or HttpRequestException)
        {
            // recovery: the caller is told why; the log stays as it is
            return new System.Text.Json.Nodes.JsonObject { ["error"] = e.Message };
        }
    }

    /// <summary>Watches the containers until <paramref name="cancel"/> ends, looking at them every <see cref="HostSettings.WatchSeconds"/>.</summary>
    [DbDataKit.Failures.FailureEdge("each look at the services")]
    public async Task WatchAsync(CancellationToken cancel)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.WatchSeconds), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(cancel))
            {
                try
                {
                    await CheckAsync(cancel);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    DbDataKit.Failures.FailureLog.Fail(log, e, $"the look at the containers on {platform.Name} (it tries again in {settings.WatchSeconds} seconds)");
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
    }

    // today's copy of the signer's records, once a day; a copy that cannot be written is tried again at the next look, and `dbdatakit status` shows
    // the newest copy's day
    private void CopySignerRecords()
    {
        if (SignerCopies is not { } copies) return;
        try
        {
            if (copies.MakeIfDue() is { } written) log.LogInformation("The host kept a sealed copy of the signer's records in {Copy}.", written);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // recovery: the copy is a spare; the host keeps serving without it and the warning names the folder
            log.LogWarning(e, "The host could not keep a copy of the signer's records in {Folder}: {Problem}", copies.Folder, e.Message);
        }
    }

    // the seal key of the zone of the node the policy places here, asked for while the host keeps none, and given to the cluster's other hosts that
    // asked for it; true when the host kept it now
    private async Task<bool> KeepVaultSealKeyAsync(HostVaultNode node, CancellationToken cancel)
    {
        if (VaultSealKey is null || node.Placed().Node is not { } placed) return false;
        var kept = await VaultSealKey.EnsureAsync(placed, cancel);
        await VaultSealKey.GiveAsync(placed, cancel);
        return kept;
    }

    // the cluster set up by the host of its first node, once its node runs; true when the set-up finished now
    private async Task<bool> SetUpVaultAsync(HostVaultNode node, CancellationToken cancel) =>
        VaultSetUp is not null && vaultContainer is not null && node.Placed().Node is { } placed && await VaultSetUp.EnsureAsync(placed, cancel);

    // the certificate of the node the policy places here, asked for when it is missing or due; true when a new one was kept
    private async Task<bool> KeepVaultCertificateAsync(HostVaultNode node, CancellationToken cancel) =>
        VaultCertificate is not null && node.Placed().Node is { } placed && await VaultCertificate.EnsureAsync(placed, cancel);

    /// <summary>
    /// One look at the containers: a container that stopped is started again, at once the first time and then after a wait that doubles up to
    /// <see cref="HostSettings.MaxRestartDelaySeconds"/>, so a service that fails at its start does not run in a tight loop. A container that has
    /// run for that long since its last start counts as well again. A container that is missing is made again from the settings. A running service
    /// that was started before the console could make its join request gets one now, and is started again to join.
    /// </summary>
    public async Task CheckAsync(CancellationToken cancel)
    {
        if (await JoinOwnConsoleAsync(cancel)) trustKept = DateTimeOffset.MinValue;
        if (Trust is not null && clock.GetUtcNow() - trustKept >= DbDataKit.Trust.SuiteTrustKeeper.Interval)
        {
            trustKept = clock.GetUtcNow();
            try { await Trust.RunOnceAsync(cancel); }
            catch (Exception e) when (e is DbDataKit.Trust.SuiteTrustException or DbDataKit.Trust.PublishedPolicyException or InvalidDataException or IOException)
            {
                // retry: the link health holds it; the next look tries again
                log.LogWarning(e, "The host's suite certificate or policy could not be kept current: {Message}", e.Message);
            }
        }
        if (egress is not null)
        {
            // networks that could not be made are made first; while the platform cannot carry the gateway network no service starts
            if (!egress.Prepared && (egress.Blocked is not null || !await egress.PrepareAsync(cancel))) return;
            if (egressContainer is null || await platform.FindAsync(egressContainer, cancel) is not { State: ServiceContainerState.Running })
            {
                log.LogWarning("The egress sidecar's container {Container} is not running; the host starts it again.", egress.ContainerName);
                egressContainer = await egress.EnsureAsync(cancel);
                egressApplied = false;
            }
        }
        if (stateServer is not null && (stateContainer is null || await platform.FindAsync(stateContainer, cancel) is not { State: ServiceContainerState.Running }))
        {
            log.LogWarning("The state database's container {Container} is not running; the host starts it again.", stateServer.ContainerName);
            stateContainer = await stateServer.EnsureAsync(cancel);
        }
        if (VaultNode is { } node)
        {
            // started again when it stopped, and made again when the policy places another node here (another zone, other peers) or none
            // a renewed certificate is given to the running node, which reads it again
            var sealKept = await KeepVaultSealKeyAsync(node, cancel);
            var renewed = await KeepVaultCertificateAsync(node, cancel) || sealKept;
            var found = vaultContainer is null ? null : await platform.FindAsync(vaultContainer, cancel);
            var spec = node.Spec();
            if (renewed || found is not { State: ServiceContainerState.Running } || spec?.Fingerprint != found.Labels.GetValueOrDefault(ServiceContainerSpec.FingerprintLabel))
            {
                if (found is { State: not ServiceContainerState.Running } && spec is not null)
                    log.LogWarning("The {Word}'s container {Container} is not running; the host starts it again.", HostVaultNode.Word, node.ContainerName);
                vaultContainer = await node.EnsureAsync(cancel);
            }
            // a cluster set up now is looked at at once, so its health and its first snapshot do not wait for the watch's next look
            var setUpNow = await SetUpVaultAsync(node, cancel);
            if (VaultWatch is not null && vaultContainer is not null && node.Placed().Node is { } placed) await VaultWatch.LookAsync(placed, cancel, now: setUpNow);
            if (VaultAudit is not null && vaultContainer is not null && node.Placed().Node is { } audited) await VaultAudit.LookAsync(audited, vaultContainer, cancel);
            // the zone's rules, written from the policy by the reconciler's certificate, which the host keeps beside the node's
            if (vaultContainer is not null && node.Placed().Node is { } ruled)
            {
                var reconcilerKept = ReconcilerCertificate is not null && await ReconcilerCertificate.EnsureAsync(ruled, cancel);
                if (VaultReconciler is not null)
                {
                    await VaultReconciler.LookAsync(ruled, cancel, now: setUpNow || reconcilerKept);
                    // the reconciler's certificate was made with an issuing key that was replaced: the pass moved the cluster's roles to the new key
                    // with it, or another host's pass did, so it is renewed now and the rules are written again with the new one
                    if (VaultReconciler.Replaced && ReconcilerCertificate is not null && await ReconcilerCertificate.EnsureAsync(ruled, cancel, replaced: true))
                        await VaultReconciler.LookAsync(ruled, cancel, now: true);
                }
            }
        }
        if (Signer is not null)
        {
            var found = signerContainer is null ? null : await platform.FindAsync(signerContainer, cancel);
            if (found is not { State: ServiceContainerState.Running })
            {
                if (signerContainer is not null) log.LogWarning("The signer's container {Container} is not running; the host starts it again.", Signer.ContainerName);
                signerContainer = await Signer.EnsureAsync(cancel);
            }
            else if (Endpoints is { } endpoints && !endpoints.IsOpen(HostSigner.Service, found.Id))
                await endpoints.EnsureAsync(HostSigner.Service, found.Id, cancel);
        }
        CopySignerRecords();
        var overfull = await MemoryLookAsync(cancel);
        foreach (var service in settings.Services)
        {
            // a service another process holds is being worked on by a command that stopped it on purpose and starts it again itself
            using var held = ServiceLock.TryTake(settings.Folders, service.Name);
            if (held is null)
            {
                log.LogInformation("Another dbdatakit command works on the {Service} (it holds {Lock}); the host leaves it alone until that command ends.",
                    service.Name, ServiceLock.PathOf(settings.Folders, service.Name));
                continue;
            }
            var found = await platform.FindAsync(ContainerName(service), cancel);
            var now = clock.GetUtcNow();
            if (found is { State: ServiceContainerState.Running } && found.Id == overfull)
            {
                log.LogWarning("The containers together fill the memory of the {Platform} session, and the {Service}'s container {Container} uses the most; the host restarts it.",
                    platform.Name, service.Name, found.Name);
                await platform.StopAsync(found.Id, 10, cancel);
                continue;
            }
            if (found is { State: ServiceContainerState.Running })
            {
                if (restarts.TryGetValue(service.Name, out var r) && now - r.At > TimeSpan.FromSeconds(settings.MaxRestartDelaySeconds))
                    restarts.Remove(service.Name);
                if ((unjoined.Contains(service.Name) || unverified.Contains(service.Name)) && found.Host == settings.Prefix) await JoinRunningAsync(service, found, cancel);
                else if (found.Host == settings.Prefix && !ids.ContainsKey(service.Name) && JoinsConsole(service)) await IdAsync(service, found.Id, cancel);
                if (Endpoints is { } endpoints && found.Host == settings.Prefix && !endpoints.IsOpen(service.Name, found.Id))
                    await endpoints.EnsureAsync(service.Name, found.Id, cancel);
                if (withoutLogin.Contains(service.Name) && found.Host == settings.Prefix) await LoginAsync(service, found.Id, cancel);
                continue;
            }
            var restart = restarts.GetValueOrDefault(service.Name);
            if (restart is not null && now < restart.At + restart.Delay) continue;
            if (found is not null)
                log.LogWarning("The {Service}'s container {Container} stopped (exit code {ExitCode}); the host starts it again.", service.Name, found.Name, found.ExitCode);
            else
                log.LogWarning("The {Service}'s container is gone; the host makes it again.", service.Name);
            var status = await StartServiceAsync(service, waitForConsole: false, cancel);
            egressApplied = false;
            var delay = restart is null ? TimeSpan.FromSeconds(settings.WatchSeconds)
                : TimeSpan.FromSeconds(Math.Min(settings.MaxRestartDelaySeconds, restart.Delay.TotalSeconds * 2));
            restarts[service.Name] = new Restart(now, delay);
            if (status.Problem is not null) log.LogError("The host could not start the {Service}: {Problem}", service.Name, status.Problem);
        }
        // a service that started again has a new address, which the ports it publishes reach through the sidecar
        if (egress is not null && egressContainer is not null && !egressApplied) egressApplied = await egress.ApplyAsync(egressContainer, cancel);
    }

    private readonly SessionMemoryWatch memory = new();

    // the id of the container to stop because the containers together fill the session's memory, or null; only a platform that limits the memory
    // of all containers together (wslc) says what each uses
    private async Task<string?> MemoryLookAsync(CancellationToken cancel)
    {
        if (platform is not IContainerMemory measured) return null;
        try
        {
            return memory.Look(await measured.UsageAsync(cancel), measured.SessionBytes);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // recovery: the look goes on without the memory figures
            log.LogWarning(e, "The host could not read the memory the containers use on {Platform}.", platform.Name);
            return null;
        }
    }

    /// <summary>The container's name of <paramref name="service"/>: <c>dbdatakit-runner</c>.</summary>
    public string ContainerName(HostedService service) => $"{settings.Prefix}-{service.Name}";

    /// <summary>The service's volume: <c>dbdatakit-runner</c>.</summary>
    public string VolumeName(HostedService service) => VolumeNameOf(settings, service);

    /// <summary>The name of the volume of <paramref name="service"/> under <paramref name="settings"/>.</summary>
    public static string VolumeNameOf(HostSettings settings, HostedService service) => $"{settings.Prefix}-{service.Name}";

    /// <summary>The service's host folder: <c>/etc/dbdatakit/runner</c>.</summary>
    public string HostFolder(HostedService service) => HostFolderOf(settings, service);

    /// <summary>
    /// The service's part of the suite's backup set on this machine, <c>&lt;folders&gt;/backups/&lt;service&gt;</c>, made for its account like its host
    /// folder and mounted at <c>/backup</c> in its container; null, with a warning, when it cannot be made or is not closed to other accounts: the service
    /// then starts and writes no snapshot there.
    /// Design: docs/backup-and-recovery.md#the-backup-set
    /// </summary>
    private string? BackupFolder(HostedService service, long uid, long gid)
    {
        if (OperatingSystem.IsWindows()) return null;
        var folder = BackupFolderOf(settings, service);
        try
        {
            HostFolders.Prepare(folder, uid, gid);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // recovery: the service starts without its part of the set; the warning and its report say it writes no snapshot
            log.LogWarning(e, "The {Service}'s backup folder {Folder} could not be made, so it writes no snapshot there: {Message}", service.Name, folder, e.Message);
            return null;
        }
        if (HostFolders.Check(folder, service.Name, uid, gid) is not { } wrong) return folder;
        log.LogWarning("The {Service} writes no snapshot in its backup folder: {Problem}", service.Name, wrong);
        return null;
    }

    /// <summary>The service's part of the suite's backup set on this machine: <c>&lt;folders&gt;/backups/&lt;service&gt;</c>.</summary>
    public static string BackupFolderOf(HostSettings settings, HostedService service) =>
        Path.Combine(settings.Folders, DbDataKit.Hosting.Startup.HostFolderNames.BackupsFolder, service.Name);

    /// <summary>The host folder of <paramref name="service"/> under <paramref name="settings"/>.</summary>
    public static string HostFolderOf(HostSettings settings, HostedService service) => Path.Combine(settings.Folders, service.Name);

    private async Task<ServiceStatus> StartServiceAsync(HostedService service, bool waitForConsole, CancellationToken cancel)
    {
        var image = await platform.ImageAsync(service.Image, cancel);
        if (image is null)
        {
            log.LogInformation("The host pulls the {Service}'s image {Image}.", service.Name, service.Image);
            try
            {
                await platform.PullAsync(service.Image, cancel);
            }
            catch (InvalidOperationException e)
            {
                return Refused(service, $"its image {service.Image} is not on this machine, and pulling it failed: {e.Message}", e);
            }
            image = await platform.ImageAsync(service.Image, cancel);
            if (image is null) return Refused(service, $"its image {service.Image} is not on this machine after the pull.");
        }
        // a host folder on Windows is judged by its access list, which this host does not read yet
        if (OperatingSystem.IsWindows()) return Refused(service, "this host checks host folders on Linux only.");
        if (HostFolders.ImageAccount(image.User) is not { } account)
            return Refused(service, $"its image {service.Image} runs as '{image.User}'; the host runs a service only as the numbered account other than root that its image names (USER 10103:10103).");

        var folder = HostFolder(service);
        try
        {
            HostFolders.Prepare(folder, account.Uid, account.Gid);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refused(service, $"its host folder {folder} could not be made: {e.Message}", e);
        }
        if (HostFolders.Check(folder, service.Name, account.Uid, account.Gid) is { } wrong) return Refused(service, wrong);
        if (GroupProblem(service, folder, account.Uid, account.Gid) is { } other) return Refused(service, other);
        var backups = BackupFolder(service, account.Uid, account.Gid);

        var running = settings.Services.Select(s => s.Service).ToList();
        // with the gateway network, the service's own network, whose one way out is the sidecar, and networks with no route out to its partners
        var networks = egress is not null ? egress.NetworksOf(service) : ServicePairs.NetworksOf(settings.Prefix, service.Service, running);
        // a network the service shares with the state container alone, where it reaches the database as `state`
        if (stateServer is not null) networks = [.. networks, HostStateServer.NetworkOf(settings, service.Name)];
        var spec = new ServiceContainerSpec(service.Name, ContainerName(service), service.Image, $"{account.Uid}:{account.Gid}", folder, VolumeName(service),
            // with the gateway network the sidecar publishes the service's ports and passes them on to it
            networks, egress is not null ? [] : service.Publish, settings.Prefix)
        {
            RelayFolder = Endpoints?.RelayFolder,
            Dns = egress?.DnsOf(service),
            BackupFolder = backups,
        };

        var found = await platform.FindAsync(spec.Name, cancel);
        if (found is not null && found.Host != settings.Prefix)
            return Refused(service, $"a container named {spec.Name} is on {platform.Name} and the host did not make it; remove it or rename it.");
        if (found is not null && found.Fingerprint != spec.Fingerprint)
        {
            log.LogInformation("The host replaces the {Service}'s container {Container}: the settings changed (image {Image}).", service.Name, found.Name, service.Image);
            await platform.RemoveAsync(found.Id, cancel);
            found = null;
        }
        if (found is { State: ServiceContainerState.Running })
        {
            log.LogInformation("The host adopts the {Service}'s running container {Container}.", service.Name, found.Name);
            // the endpoint first: the service's `server id` asks the host through it, and waits for it up to a minute
            if (Endpoints is { } adopted) await adopted.EnsureAsync(service.Name, found.Id, cancel);
            // a service the host started before the console could join it, under an earlier run of the host, is joined now
            var instance = JoinsConsole(service) ? await IdAsync(service, found.Id, cancel) : null;
            if (await JoinAsync(service, account, folder, instance, waitForConsole: false, cancel) is JoinStep.Written)
            {
                await RestartToJoinAsync(service, found.Id, cancel);
                if (Endpoints is { } restarted)
                {
                    await restarted.CloseAsync(service.Name, cancel);
                    await restarted.EnsureAsync(service.Name, found.Id, cancel);
                }
            }
            await LoginAsync(service, found.Id, cancel);
            refused.TryRemove(service.Name, out _);
            return new ServiceStatus(service.Name, found.Id, found.State, found.Health, null);
        }
        var created = found is null;
        var id = found?.Id ?? await platform.CreateAsync(spec, cancel);
        // a new container's service has no instance id yet, so it joins at its first start; a stopped one is joined before its start when the host
        // knows its id, and otherwise once it runs and tells it
        if (created || ids.ContainsKey(service.Name)) await JoinAsync(service, account, folder, ids.GetValueOrDefault(service.Name), waitForConsole, cancel);
        else if (JoinsConsole(service)) unverified.Add(service.Name);
        await platform.StartAsync(id, cancel);
        log.LogInformation("The host started the {Service} ({Image}) in the container {Container}.", service.Name, service.Image, spec.Name);
        if (Endpoints is { } endpoints) await endpoints.EnsureAsync(service.Name, id, cancel);
        // the service waits at its state step until its login's password is in its store; the host puts it there now
        await LoginAsync(service, id, cancel);
        refused.TryRemove(service.Name, out _);
        var started = await platform.FindAsync(id, cancel);
        return new ServiceStatus(service.Name, id, started?.State ?? ServiceContainerState.Other, started?.Health, null);
    }

    /// <summary>The name of a service's settings file in its host folder, where a Runner reads its group.</summary>
    public const string SettingsFileName = "server.yaml";

    /// <summary>
    /// Writes a Runner's group (<see cref="HostedService.Group"/>) as the <c>group:</c> line of the <c>server.yaml</c> in its host folder, which the Runner
    /// reads before it opens its state. A Runner never changes its group, so a file that names another group, or a Runner that already keeps its
    /// state as <see cref="ServerGroup.Default"/> (its file names a state database and no group), stops its start: the reason names the file, the
    /// setting and the two ways out. Null when the line is as the host's settings say, or the service is not a Runner.
    /// Design: docs/host-service.md#a-runners-group
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private string? GroupProblem(HostedService service, string folder, long uid, long gid)
    {
        if (service.Service != SuiteServices.Runner) return null;
        var group = service.Group ?? ServerGroup.Default;
        var file = Path.Combine(folder, SettingsFileName);
        string text;
        string? written;
        try
        {
            text = HostFolders.ReadServiceFile(file, MaxSettingsBytes) ?? "";
            written = ServerGroup.ReadText(text, file);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            return e.Message;
        }
        if (written == group) return null;
        var setting = $"`services.{service.Name}.{ServerGroup.SettingsKey}` of the host's settings";
        var ways = $"Set {setting} back to {written ?? ServerGroup.Default}, or, to start a new Runner in the group {group}, forget this one on the console and remove its host folder {folder}.";
        if (written is not null)
            return $"its {file} says `{ServerGroup.SettingsKey}: {written}` and {setting} says {group}; a Runner never changes its group. {ways}";
        if (StateLine().IsMatch(text) && group != ServerGroup.Default)
            return $"its {file} names a state database and no group, so the Runner keeps its state as the group {ServerGroup.Default}, and {setting} says {group}; a Runner never changes its group. {ways}";
        HostFolders.WriteOwnedFile(file, System.Text.Encoding.UTF8.GetBytes(ServerGroup.WithGroup(text, group)), uid, gid);
        log.LogInformation("The host wrote the {Service}'s group {Group} into {File}.", service.Name, group, file);
        return null;
    }

    // the most the host reads of a service's settings file; a settings file is a few kilobytes
    private const int MaxSettingsBytes = 1024 * 1024;

    [System.Text.RegularExpressions.GeneratedRegex(@"^state:", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex StateLine();

    /// <summary>
    /// Makes sure a service other than the console joins the console of this machine at its start (<see cref="ServiceJoins.PrepareAsync"/>). With
    /// <paramref name="waitForConsole"/>, waits up to <see cref="HostSettings.JoinWaitSeconds"/> for the console's health check to pass first. When the
    /// console does not run here, nothing is done; when it is not ready or its command fails, the service is remembered and joined by the watch.
    /// </summary>
    private async Task<JoinStep?> JoinAsync(HostedService service, (long Uid, long Gid) account, string folder, string? id, bool waitForConsole, CancellationToken cancel)
    {
        if (JoinsConsole(service) && settings.Console is { } remote && RemoteJoins is { } remoteJoins)
            return await JoinRemoteAsync(service, remoteJoins, remote, account, folder, id, cancel);
        if (!JoinsConsole(service) || settings.Services.FirstOrDefault(s => s.Service == SuiteServices.Console) is not { } console) return null;
        var ready = await ConsoleReadyAsync(console, waitForConsole, cancel);
        if (ready is null)
        {
            if (unjoined.Add(service.Name))
                log.LogWarning("The host starts the {Service} without a join request: the console's container {Container} is not running and healthy yet. The host joins the {Service} once it is.",
                    service.Name, ContainerName(console), service.Name);
            return null;
        }
        try
        {
            var step = await joins.PrepareAsync(ready.Id, service, id, folder, account.Uid, account.Gid, cancel);
            unjoined.Remove(service.Name);
            unverified.Remove(service.Name);
            if (step == JoinStep.Written)
                log.LogInformation("The host wrote the {Service}'s join request into {Folder}; the {Service} joins the console at {Console} at its start.",
                    service.Name, folder, service.Name, ServiceJoins.ConsolePeersAddress);
            return step;
        }
        catch (Exception e) when (e is ServiceJoinException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // retry: the host joins the service again at its next look
            unjoined.Add(service.Name);
            log.LogWarning(e, "The host could not join the {Service} to the console; it tries again in {Seconds} seconds.", service.Name, settings.WatchSeconds);
            return null;
        }
    }

    // the join to a console on another machine: no container to wait for, and a console that does not answer is asked again by the watch
    private async Task<JoinStep?> JoinRemoteAsync(HostedService service, RemoteServiceJoins remoteJoins, HostConsole remote, (long Uid, long Gid) account, string folder, string? id, CancellationToken cancel)
    {
        try
        {
            var step = await remoteJoins.PrepareAsync(service, id, folder, account.Uid, account.Gid, cancel);
            unjoined.Remove(service.Name);
            unverified.Remove(service.Name);
            if (step == JoinStep.Written)
                log.LogInformation("The host wrote the {Service}'s join request into {Folder}; the {Service} joins the console at {Console} at its start, and the console calls it at {Address}.",
                    service.Name, folder, service.Name, remote.Address.GetLeftPart(UriPartial.Authority), remote.AddressOf(service.Service));
            return step;
        }
        catch (Exception e) when (e is ServiceJoinException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // retry: the host joins the service again at its next look
            unjoined.Add(service.Name);
            log.LogWarning(e, "The host could not join the {Service} to the console at {Console}; it tries again in {Seconds} seconds.", service.Name, remote.Address.GetLeftPart(UriPartial.Authority), settings.WatchSeconds);
            return null;
        }
    }

    // the service's login in the state container the host started, and its password in the service's own store; remembered for the watch when a
    // step fails or the state container does not answer yet
    private async Task LoginAsync(HostedService service, string container, CancellationToken cancel)
    {
        if (stateServer is null) return;
        if (stateContainer is not null && await stateServer.EnsureLoginAsync(stateContainer, service, container, cancel)) withoutLogin.Remove(service.Name);
        else withoutLogin.Add(service.Name);
    }

    /// <summary>The last part of the name of the short-lived container a password is stored from (<see cref="ResetStateLoginAsync"/>).</summary>
    public const string StateResetSuffix = "state-reset";

    /// <summary>
    /// Gives the login of <paramref name="service"/> a new password and stores it in the service's own store, for when the two no longer match and the
    /// service stops at its state step. The login is in the state container the host starts, or, with <paramref name="server"/>, on an external
    /// server through an administrator's login. The service is stopped, and the password is stored from a container of its own image that runs
    /// nothing of the service (<see cref="ThroughOwnContainerAsync"/>), so a service that keeps stopping cannot cut the step short; then the service
    /// is started. Returns null when the login and the store hold the new password, or why they do not.
    /// Design: docs/host-service.md#a-state-container-the-host-starts
    /// </summary>
    public async Task<string?> ResetStateLoginAsync(HostedService service, CancellationToken cancel, IStateLogins? server = null)
    {
        using var held = await ServiceLock.TakeAsync(settings.Folders, service.Name, ServiceLock.Wait, cancel);
        if (held is null) return Busy(service);
        IStateLogins logins;
        if (server is not null) logins = server;
        else
        {
            if (stateServer is null) return "the settings name no state container the host starts (`state.image`).";
            var state = await platform.FindAsync(stateServer.ContainerName, cancel);
            if (state is not { State: ServiceContainerState.Running } || state.Host != settings.Prefix)
                return $"the state container {stateServer.ContainerName} is not running; start the host service first.";
            logins = stateServer.ContainerLogins(state.Id);
        }
        var problem = await ThroughOwnContainerAsync(service, async helper => (await HostStateServer.SetPasswordAsync(platform, logins, service, helper, cancel, recovery: true)).Problem, cancel);
        if (problem is null)
            log.LogInformation("The host gave the {Service}'s login {Login} a new password and stored it in the {Service}'s own store.", service.Name, HostStateServer.LoginOf(service), service.Name);
        return problem;
    }

    /// <summary>
    /// Makes sure the login of <paramref name="service"/> is on the external state server and its password is in the service's own store, through
    /// an administrator's login (<paramref name="server"/>). A login that is there, with its password in the store of the running service, is kept
    /// (<see cref="StateLoginStep.Kept"/>). Otherwise the host gives the login a new password and stores it, as
    /// <see cref="HostStateServer.SetPasswordAsync(IServiceContainers, IStateLogins, HostedService, string, CancellationToken, bool)"/> does (making the login
    /// when it is missing): in the running service, which waits for it at its state step, or through a container of its image. Nothing changes on
    /// the server while the service has no container yet, since its store would have nowhere to take the password.
    /// Design: docs/host-service.md#an-external-server
    /// </summary>
    public async Task<(StateLoginStep Step, string? Problem)> MakeStateLoginAsync(HostedService service, IStateLogins server, CancellationToken cancel)
    {
        using var held = await ServiceLock.TakeAsync(settings.Folders, service.Name, ServiceLock.Wait, cancel);
        if (held is null) return (StateLoginStep.Failed, Busy(service));
        var found = await platform.FindAsync(ContainerName(service), cancel);
        if (found is null || found.Host != settings.Prefix)
            return (StateLoginStep.Failed, $"the {service.Name} has no container of this host yet; start the host service first, then make the logins.");
        string? problem;
        try
        {
            if (found.State == ServiceContainerState.Running && await HostStateServer.HasLoginAsync(platform, server, service, found.Id, cancel)) return (StateLoginStep.Kept, null);
            // in the running service, which waits for it at its state step, or through a container of its image
            problem = found.State == ServiceContainerState.Running
                ? (await HostStateServer.SetPasswordAsync(platform, server, service, found.Id, cancel)).Problem
                : await ThroughOwnContainerAsync(service, async helper => (await HostStateServer.SetPasswordAsync(platform, server, service, helper, cancel, recovery: true)).Problem, cancel);
        }
        catch (InvalidOperationException e)
        {
            problem = e.Message;
        }
        if (problem is not null) return (StateLoginStep.Failed, $"{problem} Make the login again.");
        log.LogInformation("The host made the {Service}'s login {Login} on the state server and stored its password in the {Service}'s own store.", service.Name, HostStateServer.LoginOf(service), service.Name);
        return (StateLoginStep.Made, null);
    }

    /// <summary>
    /// Stores <paramref name="password"/>, the password of the service's login on an external state server, in the service's own store: through the
    /// service's running container, where a service that waits at its state step takes it at once, or, when the container does not run (a service
    /// that keeps stopping at its state step), through a container of its own image as <see cref="ResetStateLoginAsync"/> does, and the service is
    /// started. Returns null once it is stored, or why it is not.
    /// Design: docs/host-service.md#an-external-server
    /// </summary>
    public async Task<string?> StoreStatePasswordAsync(HostedService service, string password, CancellationToken cancel)
    {
        using var held = await ServiceLock.TakeAsync(settings.Folders, service.Name, ServiceLock.Wait, cancel);
        if (held is null) return Busy(service);
        var found = await platform.FindAsync(ContainerName(service), cancel);
        if (found is { State: ServiceContainerState.Running } && found.Host == settings.Prefix)
            return (await HostStateServer.StorePasswordAsync(platform, found.Id, service, password, cancel)).Problem;
        return await ThroughOwnContainerAsync(service, async helper => (await HostStateServer.StorePasswordAsync(platform, helper, service, password, cancel, recovery: true)).Problem, cancel);
    }

    /// <summary>
    /// Writes the key ring of <paramref name="service"/> again under the key its endpoint gives now, after the host's master key was rotated: the
    /// service is stopped, its own <c>secret rewrap-keys</c> runs in a container of its image that runs nothing of it (as
    /// <see cref="ResetStateLoginAsync"/> does), <paramref name="rewrapped"/> is called once that succeeded, and the service is started again, so its
    /// new process asks for its keys after the record says its ring is under the new master key. Returns null once rewrapped, or why it is not.
    /// Design: docs/host-service.md#rotating-the-master-key
    /// </summary>
    public async Task<string?> RewrapKeysAsync(HostedService service, Action rewrapped, CancellationToken cancel)
    {
        using var held = await ServiceLock.TakeAsync(settings.Folders, service.Name, ServiceLock.Wait, cancel);
        if (held is null) return Busy(service);
        return await ThroughOwnContainerAsync(service, async helper =>
        {
            var result = await platform.ExecAsync(helper, [service.Service.Program, "secret", "rewrap-keys", .. HostStateServer.Recovery(true)], cancel);
            if (result.ExitCode != 0)
                return $"`{service.Service.Program} secret rewrap-keys` exited with {result.ExitCode}: {(result.Stderr.Trim() + " " + result.Stdout.Trim()).Trim()}";
            rewrapped();
            return null;
        }, cancel);
    }

    // why a command did not work on a service whose lock another process kept for longer than the wait
    private string Busy(HostedService service) =>
        $"the host service, or another dbdatakit command, works on the {service.Name} and kept {ServiceLock.PathOf(settings.Folders, service.Name)} for {ServiceLock.Wait.TotalMinutes:0} minutes; run the command again.";

    /// <summary>Whether <paramref name="service"/> has a container of this host, running or not.</summary>
    public async Task<bool> HasContainerAsync(HostedService service, CancellationToken cancel) =>
        await platform.FindAsync(ContainerName(service), cancel) is { } found && found.Host == settings.Prefix;

    // stops the service, runs `store` with a container of the service's image that runs nothing of it (`dbdatakit-runner-state-reset`: the
    // service's host folder, volume and endpoint, no network), removes that container and starts the service; returns why it did not store. The
    // caller holds the service's lock (ServiceLock), so the host service's watch does not start the service meanwhile
    private async Task<string?> ThroughOwnContainerAsync(HostedService service, Func<string, Task<string?>> store, CancellationToken cancel)
    {
        if (OperatingSystem.IsWindows()) return "this host runs services on Linux only.";
        var found = await platform.FindAsync(ContainerName(service), cancel);
        if (found is null || found.Host != settings.Prefix) return $"the {service.Name} has no container of this host yet; start the host service first.";
        var image = await platform.ImageAsync(service.Image, cancel);
        if (image is null || HostFolders.ImageAccount(image.User) is not { } account)
            return $"its image {service.Image} is not on this machine, or runs as an account the host does not run a service as.";

        if (found.State == ServiceContainerState.Running) await platform.StopAsync(found.Id, StopSeconds, cancel);
        var name = $"{ContainerName(service)}-{StateResetSuffix}";
        // a container of this name that an earlier run left goes first
        if (await platform.FindAsync(name, cancel) is { } left && left.Host == settings.Prefix) await platform.RemoveAsync(left.Id, cancel);
        // its service label is not a service of the settings, so a host that starts removes it if it is ever left behind
        var spec = new ServiceContainerSpec($"{service.Name}-{StateResetSuffix}", name, service.Image, $"{account.Uid}:{account.Gid}", HostFolder(service),
            VolumeName(service), [], [], settings.Prefix)
        {
            RelayFolder = Endpoints?.RelayFolder,
            Entrypoint = ["sleep", "infinity"],
        };
        var helper = await platform.CreateAsync(spec, cancel);
        string? problem;
        try
        {
            await platform.StartAsync(helper, cancel);
            problem = Endpoints is { } endpoints ? await endpoints.EnsureAsync(service.Name, helper, cancel) : null;
            problem ??= await store(helper);
        }
        finally
        {
            // the helper goes whatever happened; removing it never replaces an error already on its way out
            try
            {
                await platform.RemoveAsync(helper, CancellationToken.None);
            }
            catch (InvalidOperationException e)
            {
                // recovery: the host's next start removes it
                log.LogWarning(e, "The host could not remove the container {Container}: {Problem}", name, e.Message);
            }
        }
        if (problem is not null) return problem;
        // the service reads its store at its start; a host service that started it again meanwhile is stopped once more so it does
        if (await platform.FindAsync(found.Id, cancel) is { State: ServiceContainerState.Running }) await platform.StopAsync(found.Id, StopSeconds, cancel);
        await platform.StartAsync(found.Id, cancel);
        return null;
    }

    // a running service that has no join yet, or whose id the host did not know when it started it: once the console makes its request, the
    // service is started again and joins at that start
    private async Task JoinRunningAsync(HostedService service, ServiceContainer found, CancellationToken cancel)
    {
        if (OperatingSystem.IsWindows()) return;
        var id = await IdAsync(service, found.Id, cancel);
        // a service started again tells its id once its start has read its state; until then the watch asks again
        if (id is null && !unjoined.Contains(service.Name)) return;
        var image = await platform.ImageAsync(service.Image, cancel);
        if (image is null || HostFolders.ImageAccount(image.User) is not { } account) return;
        if (await JoinAsync(service, account, HostFolder(service), id, waitForConsole: false, cancel) is JoinStep.Written or JoinStep.Waiting)
            await RestartToJoinAsync(service, found.Id, cancel);
    }

    // whether the service joins a console: every service but the console, when the console runs here or the machine joined one on another machine
    private bool JoinsConsole(HostedService service) =>
        service.Service != SuiteServices.Console && (settings.Services.Any(s => s.Service == SuiteServices.Console) || (settings.Console is not null && RemoteJoins is not null));

    // the service's instance id, asked of the service in its running container the first time and kept; null while it has none or cannot say
    private async Task<string?> IdAsync(HostedService service, string container, CancellationToken cancel)
    {
        if (ids.TryGetValue(service.Name, out var known)) return known;
        try
        {
            if (await joins.IdAsync(container, service, cancel) is not { } id) return null;
            ids[service.Name] = id;
            log.LogInformation("The {Service} is the instance {Id}; the host asks the console for that id.", service.Name, id);
            return id;
        }
        catch (ServiceJoinException e)
        {
            // retry: the host asks again at its next look
            log.LogWarning(e, "The host could not ask the {Service} for its instance id; it asks again in {Seconds} seconds.", service.Name, settings.WatchSeconds);
            return null;
        }
    }

    private async Task RestartToJoinAsync(HostedService service, string id, CancellationToken cancel)
    {
        log.LogInformation("The host starts the {Service} again, so it joins the console.", service.Name);
        await platform.StopAsync(id, StopSeconds, cancel);
        await platform.StartAsync(id, cancel);
    }

    /// <summary>
    /// On the console's machine, joins the host to its own console while it holds no suite certificate (<see cref="ConsoleMachineJoin"/>). Returns
    /// true when it joined now; a console that is not ready is asked again at the next look. A join the console refuses spends a token each time, so
    /// the host tries again after a wait that doubles from <see cref="HostSettings.WatchSeconds"/> up to <see cref="HostSettings.MaxRestartDelaySeconds"/>.
    /// Design: docs/host-service.md#the-host-of-the-consoles-machine
    /// </summary>
    private async Task<bool> JoinOwnConsoleAsync(CancellationToken cancel)
    {
        if (OwnJoin is null || settings.Services.FirstOrDefault(s => s.Service == SuiteServices.Console) is not { } console) return false;
        using (var held = settings.SuiteTrust().Certificate())
            if (held is not null) return false;
        if (clock.GetUtcNow() < ownJoinNext) return false;
        if (await ConsoleReadyAsync(console, wait: false, cancel) is not { } ready) return false;
        try
        {
            await OwnJoin.EnsureAsync(ready.Id, cancel);
            ownJoinProblem = null;
            ownJoinWait = TimeSpan.Zero;
            ownJoinNext = DateTimeOffset.MinValue;
            log.LogInformation("The host joined the console of this machine as {Machine}, for its suite certificate.", OwnJoin.Machine);
            return true;
        }
        catch (ServiceJoinException e)
        {
            // retry: the host joins its console again after the wait
            ownJoinWait = ownJoinWait == TimeSpan.Zero ? TimeSpan.FromSeconds(settings.WatchSeconds)
                : TimeSpan.FromSeconds(Math.Min(settings.MaxRestartDelaySeconds, ownJoinWait.TotalSeconds * 2));
            ownJoinNext = clock.GetUtcNow() + ownJoinWait;
            if (e.Message != ownJoinProblem)
                log.LogWarning(e, "The host could not join the console of this machine; it tries again in {Seconds} seconds, and less often while it fails: {Problem}",
                    (int)ownJoinWait.TotalSeconds, e.Message);
            ownJoinProblem = e.Message;
            return false;
        }
    }

    // the console's container when it runs and its health check passes (or its image has none); with wait, polled until JoinWaitSeconds have passed
    private async Task<ServiceContainer?> ConsoleReadyAsync(HostedService console, bool wait, CancellationToken cancel)
    {
        var until = clock.GetUtcNow().AddSeconds(settings.JoinWaitSeconds);
        while (true)
        {
            var found = await platform.FindAsync(ContainerName(console), cancel);
            if (found is { State: ServiceContainerState.Running, Health: null or "healthy" } && found.Host == settings.Prefix) return found;
            if (!wait || clock.GetUtcNow() >= until || found is null or { State: not ServiceContainerState.Running }) return null;
            await Task.Delay(TimeSpan.FromSeconds(1), clock, cancel);
        }
    }

    /// <summary>How long a service's process has to end when the host stops its container, in seconds.</summary>
    public const int StopSeconds = 30;

    private ServiceStatus Refused(HostedService service, string problem, Exception? cause = null)
    {
        log.LogError(cause, "The host does not start the {Service}: {Problem}", service.Name, problem);
        refused[service.Name] = problem;
        return new ServiceStatus(service.Name, null, null, null, problem);
    }

    private sealed record Restart(DateTimeOffset At, TimeSpan Delay);
}

/// <summary>What <see cref="ServiceHost.MakeStateLoginAsync"/> did with a service's login.</summary>
public enum StateLoginStep
{
    /// <summary>The login and the service's store held the same password already; nothing changed.</summary>
    Kept,

    /// <summary>The login was made or given a new password, and the password stored in the service's store.</summary>
    Made,

    /// <summary>A step failed; the problem says which.</summary>
    Failed,
}

/// <summary>One service's state as the host sees it.</summary>
/// <param name="Service">The service's short name.</param>
/// <param name="Container">Its container's id, or null when it has none.</param>
/// <param name="State">Whether the container runs.</param>
/// <param name="Health">The image's health check's last result, or null.</param>
/// <param name="Problem">Why the host did not start it, or null.</param>
public sealed record ServiceStatus(string Service, string? Container, ServiceContainerState? State, string? Health, string? Problem)
{
    /// <summary>The image the host's settings name for it, pinned by digest; null when not known.</summary>
    public string? Image { get; init; }

    /// <summary>For a running service whose image no release the host holds attests, the words <c>unreleased &lt;service&gt; build</c>; else null.</summary>
    public string? Build { get; init; }
}
