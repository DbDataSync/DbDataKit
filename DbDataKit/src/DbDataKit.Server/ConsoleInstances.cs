using System.Net.Http.Json;
using System.Text.Json;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>How a registered server answered when it was asked.</summary>
/// <param name="Instance">The registered server.</param>
/// <param name="Reachable">Whether it answered at all with a suite certificate and management API version this console accepts.</param>
/// <param name="Ready">Whether it said it was ready (null when it did not answer).</param>
/// <param name="Product">What it says it is (<c>dbdatakit-gateway</c>, <c>dbdatakit-runner</c>, <c>dbdatakit-workspace</c>).</param>
/// <param name="Version">The program version it reported.</param>
/// <param name="ApiVersion">The management API version it reported.</param>
/// <param name="Problem">Why it could not be reached or is not usable, in words for the person.</param>
/// <param name="Generation">The compatibility generation it reported; null when it did not answer or states none.</param>
/// <param name="Loosened">The checks of its own start its administrator switched off, by setting (<c>startup.skip_folder_permissions_check</c>); empty when none or when it did not answer.</param>
public sealed record InstanceStatus(RegisteredInstance Instance, bool Reachable, bool? Ready, string? Product, string? Version, int? ApiVersion, string? Problem, int? Generation = null, IReadOnlyList<string>? Loosened = null)
{
    /// <summary>The generation it reported now, or the one the registry recorded when it was last seen.</summary>
    public int? KnownGeneration => Generation ?? Instance.Generation;

    /// <summary>Null when the server is within N and N-1 of this console (or states no generation); otherwise the words that say how far apart they are and which side to upgrade (<see cref="SuiteCompatibility"/>).</summary>
    public string? OutsideSupport =>
        KnownGeneration is not { } known || SuiteCompatibility.Supports(known) ? null
            // a server that refused the call already has the message, with both program versions
            : Generation is not null && !Reachable && Problem is not null ? Problem : SuiteCompatibility.Incompatibility(known, Version);
}

/// <summary>
/// The servers this console manages: the ones that joined it by a token, in <c>instances.yaml</c> with their suite name; asking each how it is, and
/// forgetting one. Every call to a server presents the console's suite certificate and takes only a certificate the console issued for that server's
/// kind and group (<see cref="RegisteredInstance.Expect"/>), so a server's renewed certificate needs nothing here, and a forgotten server's certificates
/// are revoked.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
/// <param name="registry">The registered servers.</param>
/// <param name="client">The console's suite client.</param>
/// <param name="trust">The console's authority, which revokes a forgotten server's certificates; null in a command line that only reads.</param>
/// <param name="outbound">The console's outbound gate, which every call to a server goes through; null in a command line.</param>
public sealed class ConsoleInstances(InstanceRegistry registry, SuiteClient client, ConsoleSuiteTrust? trust = null, DbDataKit.Outbound.OutboundGate? outbound = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The name the console gives itself as a client of a server: in a server's audit and its list of consoles.</summary>
    public const string ClientName = "dbdatakit console";

    public InstanceRegistry Registry => registry;

    /// <summary>The console's suite client, which every call to a server goes through.</summary>
    public SuiteClient Client => client;

    public IReadOnlyList<RegisteredInstance> All() => registry.All();

    private readonly GroupAddresses _live = new();

    /// <summary>
    /// A handler for calls to <paramref name="instance"/>: the console's suite certificate, the server's expected, the management API version checked.
    /// A call addressed to the server's registered address goes to the instance of its group that answered last, and to each other instance in turn
    /// when that one cannot be reached (<see cref="GroupAddressHandler"/>); a call addressed to one instance's own address goes there only.
    /// </summary>
    public async Task<HttpMessageHandler> HandlerAsync(RegisteredInstance instance, Action<int>? version = null, Action<int>? generation = null, CancellationToken ct = default)
    {
        var sockets = await SuiteHandlerAsync(instance, ct);
        sockets.ConnectTimeout = GroupAddressHandler.ConnectTimeout;
        return new GroupAddressHandler(new ManagementVersionHandler(sockets, observed: version, observedGeneration: generation),
            () => registry.All().FirstOrDefault(i => i.InstanceId == instance.InstanceId) ?? instance, _live);
    }

    /// <summary>The address of the instance of <paramref name="instance"/>'s group that answered the console's last call to the group; its registered address when none has yet.</summary>
    public Uri LiveAddress(RegisteredInstance instance) => _live.Of(instance);

    /// <summary>
    /// How each instance of <paramref name="instance"/>'s group answers: its address, whether it answered, and why not. Each is asked at its own address,
    /// at the same time, for at most <see cref="AskTimeout"/>.
    /// </summary>
    public async Task<IReadOnlyList<GroupInstanceStatus>> InstancesOfAsync(RegisteredInstance instance, CancellationToken ct = default)
    {
        var live = RegisteredInstance.Authority(_live.Of(instance));
        return await Task.WhenAll(instance.Addresses.Select(async address =>
        {
            var at = instance with { Url = address };
            var (status, _) = await AskAsync(at, ct, record: false, thisAddressOnly: true);
            return new GroupInstanceStatus(RegisteredInstance.Authority(address), status.Reachable, status.Problem,
                string.Equals(RegisteredInstance.Authority(address), live, StringComparison.OrdinalIgnoreCase));
        }));
    }

    /// <summary>
    /// Removes the address of one instance of a server's group, which no longer runs there; the group and its certificates stay, so its other instances
    /// are called as before. False when the server is unknown, the address is not one of its instances, or it is the group's registered address.
    /// </summary>
    public bool RemoveAddress(string idOrName, Uri address) => registry.Find(idOrName) is { } found && registry.RemoveAddress(found.InstanceId, address);

    /// <summary>
    /// The connection to <paramref name="instance"/>: the console's suite certificate, the server's expected, and the console's outbound gate, on whose list every server the console
    /// manages is (<see cref="ConsoleOutbound.KeepManaged"/>).
    /// </summary>
    public async Task<System.Net.Http.SocketsHttpHandler> SuiteHandlerAsync(RegisteredInstance instance, CancellationToken ct = default)
    {
        var handler = await client.HandlerAsync(instance.Expect, ct: ct);
        if (outbound is null) return handler;
        // a server that joined or moved since the list was last made, or an instance of its group, is put on it before its first call
        if (instance.Addresses.Select(DbDataKit.Outbound.OutboundDestination.FromUri).OfType<DbDataKit.Outbound.OutboundDestination>().Any(d => !outbound.IsAllowed(d))) ConsoleOutbound.KeepManaged(outbound, registry.All());
        return outbound.CreateHttpHandler(ConsoleOutbound.ServerCallOperation, handler);
    }

    /// <summary>Forgets a server and revokes its suite certificates (every instance of its group), which the peers learn in the next policy.</summary>
    public async Task<bool> RemoveAsync(string idOrName, CancellationToken ct = default)
    {
        if (registry.Find(idOrName) is not { } found || !registry.Remove(found.InstanceId)) return false;
        if (trust is not null) await trust.RevokeAsync(found.InstanceId, ct);
        return true;
    }

    /// <summary>Asks every registered server how it is, all at once, each for at most <see cref="AskTimeout"/>.</summary>
    public async Task<IReadOnlyList<InstanceStatus>> StatusOfAllAsync(CancellationToken ct = default) =>
        await Task.WhenAll(registry.All().Select(i => StatusAsync(i, ct)));

    /// <summary>
    /// How long after its join a server's refused handshake is asked again: the console lists a server when it issues its certificate, and the server
    /// serves that certificate only once the join's answer has reached it, a moment later.
    /// </summary>
    public static readonly TimeSpan JoinSettle = TimeSpan.FromMinutes(1);

    /// <summary>The longest one ask waits for a server that just joined to serve its suite certificate.</summary>
    public static readonly TimeSpan JoinSettleWait = TimeSpan.FromSeconds(10);

    public async Task<InstanceStatus> StatusAsync(RegisteredInstance instance, CancellationToken ct = default)
    {
        var (status, refused) = await AskAsync(instance, ct);
        // a server that just joined still serves the certificate it had before the join until the answer reaches it: asked again for a few seconds, so a
        // call right after a join is not refused
        if (!refused || instance.JoinedAt is not { } joined || DateTimeOffset.UtcNow - joined > JoinSettle) return status;
        var until = DateTimeOffset.UtcNow + JoinSettleWait;
        while (refused && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
            (status, refused) = await AskAsync(instance, ct);
        }
        return status;
    }

    private async Task<(InstanceStatus Status, bool Refused)> AskAsync(RegisteredInstance instance, CancellationToken ct, bool record = true, bool thisAddressOnly = false)
    {
        int? apiVersion = null;
        int? generation = null;
        try
        {
            using var http = new HttpClient(await HandlerAsync(instance, v => apiVersion = v, g => generation = g, ct)) { Timeout = AskTimeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(instance.Url, "/version"));
            if (thisAddressOnly) request.Options.Set(GroupAddressHandler.ThisAddressOnly, true);
            using var version = await http.SendAsync(request, ct);
            var info = version.IsSuccessStatusCode ? await version.Content.ReadFromJsonAsync<VersionAnswer>(Json, ct) : null;
            // the registry keeps the generation the server last reported: an upgraded server reports another, and it is recorded when it changes
            if (record && generation is { } reported && instance.Generation != reported) registry.SetGeneration(instance.InstanceId, reported);
            return (new InstanceStatus(instance, true, info?.Ready, info?.Product, info?.Version, apiVersion,
                version.IsSuccessStatusCode ? null : $"answered {(int)version.StatusCode} to a version request", generation, info?.Loosened ?? []), false);
        }
        catch (IncompatibleServerException ex)
        {
            return (new InstanceStatus(instance, false, null, null, null, ex.ServerVersion, ex.Message, ex.ServerGeneration), false);
        }
        catch (InvalidOperationException ex)
        {
            // the console holds no suite certificate yet (its authority has not opened)
            return (new InstanceStatus(instance, false, null, null, null, null, ex.Message), false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // a certificate that is not the server's: say so in words rather than with the socket's, which name neither
            var refused = ex is HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException };
            return (new InstanceStatus(instance, false, null, null, null, null,
                refused ? $"its certificate is not a suite certificate of {instance.Describe()} that this console issued; join it again with a token if it was reinstalled" : "did not answer"),
                refused);
        }
    }

    private sealed record VersionAnswer(string? Product, string? Version, bool Ready, string[]? Loosened);
}

/// <summary>How one instance of a group answered: its address, whether it answered, why not, and whether it is the one the console calls the group at now.</summary>
public sealed record GroupInstanceStatus(string Url, bool Reachable, string? Problem, bool Called);
