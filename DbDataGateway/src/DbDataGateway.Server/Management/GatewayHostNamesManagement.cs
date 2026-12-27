using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Tls;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The group's host-name list through the management API: <c>GET /api/v1/host-names</c> answers the list, the addresses it gives the identity home and the apps host, and a warning for each name that does not resolve to this
/// Gateway or whose certificate does not cover it; <c>PUT</c> replaces the list (an administrator's), with the same answer. A warning never stops a save, so a name can be added before its DNS record exists. A list that would no longer
/// hold or cover a bound name is refused, naming the binding: the binding is removed first.
/// Design: docs/serving-layer.md#host-names
/// </summary>
public sealed class GatewayHostNamesManagement(PublicCertificates certificates, GatewayOwnCertificate own, Func<GatewayOptions> options, IAuditLog audit,
    Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? resolve = null, Func<IReadOnlyList<IPAddress>>? local = null, TimeProvider? clock = null, Func<DbDataKit.Apps.HostBindingList>? hostBindings = null)
{
    private static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(3);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<ManagementResult> HandleAsync(string method, string? body, ManagementCaller caller, CancellationToken ct)
    {
        switch (method)
        {
            case "GET":
                return ManagementResult.Ok(await DescribeAsync(certificates.Names.Current(), ct));
            case "PUT":
            {
                JsonNode? json;
                try { json = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body); }
                catch (JsonException ex) { return ManagementResult.Problem(400, $"The body is not JSON: {ex.Message}"); }
                var (list, problems) = HostNames.Parse(json);
                if (list is null) return ManagementResult.Problem(400, string.Join(" ", problems));
                var stranded = (hostBindings?.Invoke().Bindings ?? []).Where(b => !list.Covers(b.Name)).ToList();
                if (stranded.Count > 0)
                    return ManagementResult.Problem(400, string.Join(" ", stranded.Select(b => $"{b.Name} is bound to the app instance '{b.Instance}', so it stays on the list; remove the binding first ({DbDataKit.Apps.HostBindings.WhereEdited}).")));
                certificates.Names.Save(list, caller.Author);
                audit.Append(caller.Audit("host-names set", string.Join(",", list.Names.Select(n => n.Name)), "saved", _clock.GetUtcNow()));
                // the public self-signed certificate for the new names is made now, not at the first handshake
                if (options().Tls.Mode == TlsMode.SelfSigned) certificates.SelfSigned(list);
                return ManagementResult.Ok(await DescribeAsync(list, ct));
            }
            default:
                return ManagementResult.Problem(405, "The host-name list is read with GET and replaced with PUT.");
        }
    }

    private async Task<JsonObject> DescribeAsync(HostNameList list, CancellationToken ct)
    {
        var current = options();
        var answer = list.ToJson();
        answer["signInUrl"] = GatewayModules.Has(current, GatewayModules.Identity) ? GatewayIdentityModule.PublicUrlOf(current, list).AbsoluteUri : null;
        answer["appsUrl"] = GatewayModules.Has(current, GatewayModules.Apps) ? GatewayAppsModule.PublicUrlOf(current, list).AbsoluteUri : null;
        var warnings = new JsonArray();
        foreach (var entry in list.Names)
        {
            if (CertificateProblem(entry, current) is { } certificate) warnings.Add(new JsonObject { ["name"] = entry.Name, ["problem"] = certificate });
            if (await ResolutionProblemAsync(entry, current, ct) is { } resolution) warnings.Add(new JsonObject { ["name"] = entry.Name, ["problem"] = resolution });
        }
        if (list.Names.Count > 0 && list.SignInHost is null && GatewayModules.Has(current, GatewayModules.Identity))
            warnings.Add(new JsonObject { ["name"] = null, ["problem"] = "No name is marked as the sign-in host, so the identity home's address is localhost. Mark the name people sign in at." });
        if (BoundAppHostProblem(list, current) is { } bound) warnings.Add(new JsonObject { ["name"] = list.DefaultAppHost, ["problem"] = bound });
        answer["warnings"] = warnings;
        if (certificates.Names.LastProblem is { } problem) answer["fileProblem"] = problem;
        return answer;
    }

    /// <summary>Why links built from the default app host would answer 404, or null: an instance is bound to it, and a bound name serves only what that instance's page draws.</summary>
    private string? BoundAppHostProblem(HostNameList list, GatewayOptions current) =>
        GatewayModules.Has(current, GatewayModules.Apps) && hostBindings?.Invoke().Find(list.DefaultAppHost) is { } binding
            ? $"{binding.Name} is the default app host and the app instance '{binding.Instance}' is bound to it, so links built from it (the Apps screen's addresses, custom page links) answer 404 for every instance this name does not serve. " +
              "Mark a name nothing is bound to as the default app host if people follow those links."
            : null;

    /// <summary>Why the certificate served for <paramref name="entry"/> does not cover it, or null.</summary>
    private string? CertificateProblem(HostNameEntry entry, GatewayOptions current)
    {
        if (current.Tls.Mode == TlsMode.None) return null;
        if (entry.Certificate is not null)
        {
            try
            {
                var given = certificates.Load(entry);
                if (!HostNames.CertificateCovers(given, entry.Name)) return $"The certificate in {entry.Certificate} does not cover {entry.Name}; a browser will refuse the connection.";
                if (given.NotAfter.ToUniversalTime() < _clock.GetUtcNow().UtcDateTime) return $"The certificate in {entry.Certificate} expired on {given.NotAfter:yyyy-MM-dd}.";
                return null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return $"The certificate in {entry.Certificate} cannot be used ({ex.Message}), so the Gateway serves another for {entry.Name}.";
            }
        }
        if (current.Tls.Mode == TlsMode.SelfSigned) return null;
        return own.Current is { } certificate && !HostNames.CertificateCovers(certificate, entry.Name)
            ? $"{entry.Name} has no certificate of its own, and the Gateway's certificate does not cover it. Give the name a certificate, or use a Gateway certificate that holds it."
            : null;
    }

    /// <summary>Why <paramref name="entry"/> would not reach this Gateway, or null. A wildcard is checked with a name one label under it.</summary>
    private async Task<string?> ResolutionProblemAsync(HostNameEntry entry, GatewayOptions current, CancellationToken ct)
    {
        var host = entry.IsWildcard ? "dbdatakit-check" + entry.Name[1..] : entry.Name;
        IReadOnlyList<IPAddress> found;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ResolveTimeout);
            found = resolve is null ? await Dns.GetHostAddressesAsync(host, timeout.Token) : await resolve(host, timeout.Token);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return $"{host} does not resolve yet. Point its DNS record at this Gateway, or at the balancer in front of it.";
        }
        var mine = new HashSet<IPAddress>((local?.Invoke() ?? LocalAddresses()).Select(Plain));
        foreach (var listed in current.Apps.Addresses)
            if (IPAddress.TryParse(listed, out var ip)) mine.Add(Plain(ip));
        return found.Count == 0 || !found.Select(Plain).Any(mine.Contains)
            ? $"{host} resolves to {(found.Count == 0 ? "no address" : string.Join(", ", found))}, which is not this Gateway's (or an address listed in `apps.addresses`)."
            : null;
    }

    private static IPAddress Plain(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    private static List<IPAddress> LocalAddresses()
    {
        var addresses = new List<IPAddress> { IPAddress.Loopback, IPAddress.IPv6Loopback };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses) addresses.Add(unicast.Address);
        }
        catch (NetworkInformationException) { /* the loopback addresses are still this machine's */ }
        return addresses;
    }
}
