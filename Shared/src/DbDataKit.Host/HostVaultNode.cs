using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The OpenBao node of a zone this machine holds, as the trust policy's zones place it (<see cref="HostVaultPlace"/>): the image from the host's
/// settings, the zone, this node's name and the address the other nodes and the services reach this machine at (both the machine's name), the other
/// nodes' machines, and whether the node votes in the zone's Raft cluster.
/// Design: docs/host-service.md#the-vault-node
/// </summary>
public sealed record HostVaultNodeSettings(string Image, string Zone, string Node, string Address, IReadOnlyList<string> Peers)
{
    /// <summary>The port of OpenBao's API, where services read and the nodes forward requests.</summary>
    public const int ApiPort = DbDataKit.Trust.TrustZoneVault.ApiPort;

    /// <summary>The port of OpenBao's cluster traffic between the nodes of a zone (Raft and request forwarding).</summary>
    public const int ClusterPort = DbDataKit.Trust.TrustZoneVault.ClusterPort;

    /// <summary>False for a node that keeps a copy and answers reads but does not vote (a non-voter); a zone has one, three or five voters.</summary>
    public bool Voter { get; init; } = true;

    /// <summary>True for the zone's first node (<see cref="DbDataKit.Trust.TrustZoneVault.IsFirst"/>), whose host gets the seal key from the signer and sets the cluster up.</summary>
    public bool First { get; init; }

    /// <summary>The node's API address as the services and the other nodes call it: <c>https://&lt;address&gt;:8200</c>.</summary>
    public string ApiAddress => $"https://{Address}:{ApiPort}";

    /// <summary>The node's cluster address: <c>https://&lt;address&gt;:8201</c>.</summary>
    public string ClusterAddress => $"https://{Address}:{ClusterPort}";
}

/// <summary>
/// What the host gives a vault node before its server starts, each written into the node's in-memory folder through standard input, never to a disk:
/// the zone's seal key, and the node's certificate, its key and the authority that signed the zone's nodes (PEM).
/// </summary>
public sealed record VaultNodeSecrets(byte[] SealKey, string CertificatePem, string KeyPem, string AuthorityPem);

/// <summary>Where a vault node's secrets come from: the zone's seal key kept for this host, and this node's certificate of the kind <c>vault</c>.</summary>
public interface IVaultNodeSecrets
{
    /// <summary>The node's secrets, or null with the reason when this host does not hold them yet (no seal key given to it, no certificate issued).</summary>
    Task<(VaultNodeSecrets? Secrets, string? Missing)> ForAsync(HostVaultNodeSettings node, CancellationToken cancel);
}

/// <summary>
/// The container of a vault node: the pinned OpenBao image, its Raft files in the node's volume, its configuration and secrets in an in-memory
/// folder the host fills before the server starts, its two ports published on the machine's addresses, and the same fixed options as a service
/// container (read-only root, no capability, no new privilege).
/// </summary>
public sealed record VaultNodeContainerSpec(string Name, string Image, string Volume, string Host, HostVaultNodeSettings Node)
{
    /// <summary>The name the container carries as its service.</summary>
    public const string Service = "vault";

    /// <summary>
    /// Where the node's volume is mounted: OpenBao's Raft files, in the folder the image gives its account, so a new volume takes the folder's owner.
    /// </summary>
    public const string DataPath = "/openbao/file";

    /// <summary>The image's own account, which the server runs as.</summary>
    public const string User = "openbao";

    /// <summary>The in-memory folder the host writes the configuration, the seal key and the TLS files into before the server starts.</summary>
    public const string RunPath = "/run/dbdatakit-vault";

    /// <summary>The file the host writes last: once it is there, the server starts.</summary>
    public const string ReadyFile = RunPath + "/ready";

    /// <summary>The folder of the node's audit log, on its volume.</summary>
    public const string AuditFolder = DataPath + "/audit";

    /// <summary>The audit log the server writes now; the host renames it each day.</summary>
    public const string AuditFile = "audit.log";

    /// <summary>
    /// The container's program: it waits until the host has written its files, then runs OpenBao's server on them. A node that restarts on its own
    /// waits again, with nothing on disk to start from, until the host gives it its files.
    /// </summary>
    public static readonly IReadOnlyList<string> Command =
        // a shell command the container runs, with the absolute path of its files inside it
        ["sh", "-c", $"while [ ! -f {ReadyFile} ]; do sleep 1; done; mkdir -p -m 700 {AuditFolder}; exec bao server -config={RunPath}/node.hcl"];

    /// <summary>The ports published on the machine's addresses: the API and the cluster port.</summary>
    public IReadOnlyList<int> Publish => [HostVaultNodeSettings.ApiPort, HostVaultNodeSettings.ClusterPort];

    /// <summary>
    /// A hash of everything the spec asks for, the node's configuration included; another one (a new image digest, another peer, a release that
    /// configures the node otherwise) makes the host replace the container, so the node reads the new configuration.
    /// </summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize<object[]>(
        [Name, Image, Volume, Host, Node.Zone, Node.Node, Node.Address, Node.Peers, Node.Voter, Command, OpenBaoNodeConfig.Render(Node)]))))[..32];

    /// <summary>The labels the container carries.</summary>
    public IReadOnlyDictionary<string, string> Labels => new Dictionary<string, string>
    {
        [ServiceContainerSpec.HostLabel] = Host,
        [ServiceContainerSpec.ServiceLabel] = Service,
        [ServiceContainerSpec.FingerprintLabel] = Fingerprint,
    };
}

/// <summary>
/// OpenBao's configuration of a node: Raft storage in the node's volume, joined to the zone's other nodes over TLS checked against the zone's
/// authority; a TLS listener with the node's certificate of the kind <c>vault</c> that takes only a caller presenting a certificate under the suite's
/// root, so no program without one reaches the API, <c>sys/init</c> included; the static seal reading the zone's seal key from the in-memory folder;
/// the audit log in the node's volume (<see cref="HostVaultAudit"/>); no user interface.
/// Design: docs/host-service.md#the-vault-node
/// </summary>
public static class OpenBaoNodeConfig
{
    /// <summary>The key id of the static seal; a new seal key is a new id, so a rotation keeps the old key readable until it is rewrapped.</summary>
    public const string SealKeyId = "dbdatakit-1";

    public static string Render(HostVaultNodeSettings node)
    {
        var run = VaultNodeContainerSpec.RunPath;
        var text = new StringBuilder();
        text.Append(CultureInvariant($"""
            # written by the host; the zone {Quote(node.Zone)}, the node {Quote(node.Node)}
            ui = false
            api_addr = {Quote(node.ApiAddress)}
            cluster_addr = {Quote(node.ClusterAddress)}

            storage "raft" {"{"}
              path = {Quote(VaultNodeContainerSpec.DataPath + "/raft")}
              node_id = {Quote(node.Node)}
              retry_join_as_non_voter = {(node.Voter ? "false" : "true")}

            """));
        foreach (var peer in node.Peers)
            text.Append(CultureInvariant($"""
                  retry_join {"{"}
                    leader_api_addr = {Quote($"https://{peer}:{HostVaultNodeSettings.ApiPort}")}
                    leader_ca_cert_file = {Quote(run + "/authority.pem")}
                    leader_client_cert_file = {Quote(run + "/node.pem")}
                    leader_client_key_file = {Quote(run + "/node.key")}
                  {"}"}

                """));
        text.Append(CultureInvariant($$"""
            }

            listener "tcp" {
              address = "0.0.0.0:{{HostVaultNodeSettings.ApiPort}}"
              cluster_address = "0.0.0.0:{{HostVaultNodeSettings.ClusterPort}}"
              tls_cert_file = {{Quote(run + "/node.pem")}}
              tls_key_file = {{Quote(run + "/node.key")}}
              tls_client_ca_file = {{Quote(run + "/authority.pem")}}
              # only a caller with a certificate under the suite's root: the host as its node, the other nodes joining, the services signing in;
              # a program on the network without one cannot initialise a new cluster before the host does
              tls_require_and_verify_client_cert = true
              tls_min_version = "tls12"
              # a root token is made again only from the recovery key, which the host of the first node keeps: it finishes a set-up stopped half way
              disable_unauthed_generate_root_endpoints = false
            }

            # the audit log, declared here so that no token, the root token included, can turn it off through sys/audit; values of secrets are
            # written as keyed hashes. A node that can write no audit device answers no request
            audit "file" "file/" {
              description = "The node's audit log"
              options {
                file_path = {{Quote(VaultNodeContainerSpec.AuditFolder + "/" + VaultNodeContainerSpec.AuditFile)}}
                mode = "0600"
              }
            }

            seal "static" {
              current_key_id = {{Quote(SealKeyId)}}
              current_key = {{Quote("file://" + run + "/seal.key")}}
            }

            """));
        return text.ToString();
    }

    private static string CultureInvariant(FormattableString text) => FormattableString.Invariant(text);

    // HCL strings: the values are names and addresses the settings file checked, so a quote or a backslash never reaches here; they are escaped anyway
    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

/// <summary>
/// Runs the vault node the host settings name: starts its container (adopting one that runs as asked), writes its configuration, seal key and TLS
/// files into the container's in-memory folder through standard input, and waits until the node answers. The node then unseals itself with the seal
/// key, with no person, and joins the zone's other nodes.
/// Design: docs/host-service.md#the-vault-node
/// </summary>
public sealed class HostVaultNode(HostSettings settings, IServiceContainers platform, IVaultNodeSecrets secrets, Func<(HostVaultNodeSettings? Node, string? Why)> place,
    ILogger? log = null)
{
    /// <summary>What a person calls the node: <c>vault node</c>.</summary>
    public const string Word = "vault node";

    private readonly ILogger log = log ?? NullLogger.Instance;

    /// <summary>The node's container: <c>dbdatakit-vault</c>.</summary>
    public string ContainerName => $"{settings.Prefix}-{VaultNodeContainerSpec.Service}";

    /// <summary>The node's volume, which holds its Raft files: <c>dbdatakit-vault</c>.</summary>
    public string VolumeName => $"{settings.Prefix}-{VaultNodeContainerSpec.Service}";

    // why the host last ran no node, so a reason is logged once and again only when it changes
    private string? lastWhy;

    /// <summary>The node's container as the policy places it on this machine, or null when it places none.</summary>
    public VaultNodeContainerSpec? Spec() => place().Node is { } node ? new(ContainerName, node.Image, VolumeName, settings.Prefix, node) : null;

    /// <summary>The node the policy places on this machine, or null with why not.</summary>
    public (HostVaultNodeSettings? Node, string? Why) Placed() => place();

    /// <summary>
    /// Starts the node when the trust policy places one on this machine and gives it its files when its server is waiting for them. A node the policy
    /// no longer places here has its container removed and its volume kept. Returns the container's id, or null when no node runs, with the reason
    /// logged; the host tries again at its next look.
    /// </summary>
    public async Task<string?> EnsureAsync(CancellationToken cancel)
    {
        var (placed, why) = place();
        try
        {
            var found = await platform.FindAsync(ContainerName, cancel);
            if (placed is null)
            {
                if (why != lastWhy) log.LogInformation("The host runs no {Word}: {Why}", Word, why);
                lastWhy = why;
                if (found is not null && found.Labels.GetValueOrDefault(ServiceContainerSpec.HostLabel) == settings.Prefix)
                {
                    log.LogWarning("The host removes the {Word}'s container {Container}: {Why} Its volume {Volume} is kept. If the zone keeps other nodes, its cluster removes this one, and the machine rejoins only with an empty volume: remove this one (`docker volume rm {Volume}`) before the policy places the machine in the zone again.", Word, ContainerName, why, VolumeName, VolumeName);
                    await platform.RemoveAsync(found.Id, cancel);
                }
                return null;
            }
            lastWhy = null;
            var spec = new VaultNodeContainerSpec(ContainerName, placed.Image, VolumeName, settings.Prefix, placed);
            if (found is not null && found.Labels.GetValueOrDefault(ServiceContainerSpec.HostLabel) != settings.Prefix)
            {
                log.LogError("The host does not start the {Word}: a container named {Container} is on {Platform} and the host did not make it; remove it or rename it.", Word, ContainerName, platform.Name);
                return null;
            }
            var (given, missing) = await secrets.ForAsync(spec.Node, cancel);
            if (given is null)
            {
                log.LogWarning("The host does not start the {Word} of the zone {Zone} yet: {Missing}", Word, spec.Node.Zone, missing);
                return null;
            }
            if (await platform.ImageAsync(spec.Image, cancel) is null)
            {
                log.LogInformation("The host pulls the {Word}'s image {Image}.", Word, spec.Image);
                await platform.PullAsync(spec.Image, cancel);
            }
            if (found is not null && found.Labels.GetValueOrDefault(ServiceContainerSpec.FingerprintLabel) != spec.Fingerprint)
            {
                log.LogInformation("The host replaces the {Word}'s container {Container}: the settings changed; its volume {Volume} is kept.", Word, found.Name, VolumeName);
                await platform.RemoveAsync(found.Id, cancel);
                found = null;
            }
            var id = found?.Id ?? await platform.CreateAsync(spec, cancel);
            if (found is not { State: ServiceContainerState.Running }) await platform.StartAsync(id, cancel);
            try
            {
                if (!await GiveAsync(id, spec, given, cancel)) return null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(given.SealKey);
            }
            log.LogInformation("The {Word} of the zone {Zone} runs in the container {Container} ({Address}).", Word, spec.Node.Zone, ContainerName, spec.Node.ApiAddress);
            return id;
        }
        catch (InvalidOperationException e)
        {
            // recovery: the caller reports the vault as not started
            log.LogError(e, "The host could not start the {Word}: {Problem}", Word, e.Message);
            return null;
        }
    }

    /// <summary>How long one file written into the node may take before the host gives up and tries again at its next look; 30 seconds.</summary>
    public TimeSpan WriteWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Writes the node's files into its in-memory folder when the server waits for them (no <see cref="VaultNodeContainerSpec.ReadyFile"/>), the ready
    /// mark last. Each file goes through standard input, so no value is on a command line or a disk. A node already given its files is left as it is,
    /// unless the host holds another certificate for it than the one it runs with: that one is written and the server reads it again.
    /// </summary>
    private async Task<bool> GiveAsync(string id, VaultNodeContainerSpec spec, VaultNodeSecrets given, CancellationToken cancel)
    {
        var ready = await platform.ExecAsync(id, ["test", "-f", VaultNodeContainerSpec.ReadyFile], cancel);
        (string File, byte[] Content)[] files;
        if (ready.ExitCode == 0)
        {
            // a running node whose certificate the host renewed: the new one is written and the server told to read it again (SIGHUP), with no restart
            var held = await platform.ExecAsync(id, ["cat", $"{VaultNodeContainerSpec.RunPath}/node.pem"], cancel);
            if (held.ExitCode == 0 && held.Stdout == given.CertificatePem) return true;
            files =
            [
                ("node.pem", Encoding.ASCII.GetBytes(given.CertificatePem)),
                ("node.key", Encoding.ASCII.GetBytes(given.KeyPem)),
                ("authority.pem", Encoding.ASCII.GetBytes(given.AuthorityPem)),
            ];
            if (!await WriteAsync(id, files, cancel)) return false;
            var reload = await platform.ExecAsync(id, ["kill", "-HUP", "1"], cancel);
            if (reload.ExitCode != 0)
            {
                log.LogWarning("The host gave the {Word} its new certificate and could not tell it to read it: {Problem}", Word, reload.Stderr.Trim());
                return false;
            }
            log.LogInformation("The host gave the {Word} of the zone {Zone} its renewed certificate.", Word, spec.Node.Zone);
            return true;
        }
        files =
        [
            ("node.hcl", Encoding.UTF8.GetBytes(OpenBaoNodeConfig.Render(spec.Node))),
            ("seal.key", Encoding.ASCII.GetBytes(Convert.ToHexStringLower(given.SealKey))),
            ("node.pem", Encoding.ASCII.GetBytes(given.CertificatePem)),
            ("node.key", Encoding.ASCII.GetBytes(given.KeyPem)),
            ("authority.pem", Encoding.ASCII.GetBytes(given.AuthorityPem)),
            ("ready", []),
        ];
        return await WriteAsync(id, files, cancel);
    }

    // each file through standard input, so no value is on a command line or a disk; a key's text is cleared once written. The command reads
    // exactly the file's length (head -c), so it ends once the bytes are in, whether or not the platform passes on the end of the input: with
    // cat, an exec whose input was never closed waited for good and stopped the host's start. A write that still does not end within WriteWait
    // fails, and the host gives the files again at its next look
    private async Task<bool> WriteAsync(string id, (string File, byte[] Content)[] files, CancellationToken cancel)
    {
        foreach (var (file, content) in files)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(WriteWait);
            try
            {
                // a shell command the container runs, with the absolute path of the file inside it
                var written = await platform.ExecAsync(id,
                    ["sh", "-c", $"umask 077; head -c {content.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)} > {VaultNodeContainerSpec.RunPath}/{file}"], content, wait.Token);
                if (written.ExitCode != 0)
                {
                    log.LogWarning("The host could not give the {Word} its file {File}: {Problem}", Word, file, written.Stderr.Trim());
                    return false;
                }
            }
            catch (OperationCanceledException e) when (!cancel.IsCancellationRequested)
            {
                // retry: the next look gives the node its files again, since its server still waits for the ready mark
                log.LogWarning(e, "The host could not give the {Word} its file {File} within {Seconds} seconds; it tries again at its next look.", Word, file, WriteWait.TotalSeconds);
                return false;
            }
            finally
            {
                // the key's text is cleared once written
                if (file is "seal.key" or "node.key") CryptographicOperations.ZeroMemory(content);
            }
        }
        return true;
    }
}

/// <summary>
/// The vault node's secrets as this host keeps them, in its key folder that only root reaches and no container mounts: the zone's seal key wrapped
/// under the host's master key (<c>vault-seal.json</c>), and the node's certificate, its key wrapped the same way, and the zone's authority. The seal
/// key reaches a host already wrapped for it, from the signer for a zone's first node and from a host already in the zone for the others.
/// Design: docs/host-service.md#the-vault-node
/// </summary>
public sealed class HostVaultSecrets(string keyFolder, HostMasterKey master) : IVaultNodeSecrets
{
    /// <summary>The name the seal key's wrapping key is derived under from the master key.</summary>
    public const string KeyPurpose = "vault-node";

    /// <summary>The version of the files this class writes (<c>vault-seal.json</c>, <c>vault-node.json</c>, <c>vault-recovery.json</c>); a file with none is of this one.</summary>
    public const int KeysVersion = 1;

    private string SealFile => Path.Combine(keyFolder, DbDataKit.Hosting.Startup.HostFolderNames.VaultSealFile);

    private string CertificateFile => Path.Combine(keyFolder, DbDataKit.Hosting.Startup.HostFolderNames.VaultNodeFile);

    private string RecoveryFile => Path.Combine(keyFolder, DbDataKit.Hosting.Startup.HostFolderNames.VaultRecoveryFile);

    private string ReconcilerFile => Path.Combine(keyFolder, DbDataKit.Hosting.Startup.HostFolderNames.VaultReconcilerFile);

    // the file of the certificate of kind (the node's, or the zone's reconciler's on this machine)
    private string FileOf(string kind) => kind switch
    {
        DbDataKit.Trust.SuiteKinds.Vault => CertificateFile,
        DbDataKit.Trust.SuiteKinds.Reconciler => ReconcilerFile,
        _ => throw new ArgumentException($"The host keeps no vault certificate of the kind '{kind}'.", nameof(kind)),
    };

    /// <summary>
    /// Keeps the recovery key of <paramref name="zone"/>'s cluster, wrapped under the master key, in place of one kept before, with how far the cluster's
    /// set-up has come: <paramref name="configured"/> once the certificate sign-in is on and the root token revoked, <paramref name="reported"/> once the
    /// signer was told.
    /// </summary>
    public void StoreRecovery(string zone, ReadOnlySpan<byte> recoveryKey, bool configured = false, bool reported = false) =>
        Write(RecoveryFile, new JsonObjectText { Zone = zone, Wrapped = Wrap(recoveryKey), Configured = configured, Reported = reported });

    /// <summary>How far the set-up of <paramref name="zone"/>'s cluster has come by this host; null when it keeps no recovery key of that zone.</summary>
    public (bool Configured, bool Reported)? Recovery(string zone) => RecoveryRecord(zone) is { } kept ? (kept.Configured, kept.Reported) : null;

    /// <summary>
    /// The record of the cluster of <paramref name="zone"/> this host set up, without its recovery key; null when it keeps no recovery key of that zone.
    /// </summary>
    public HostVaultRecovery? RecoveryRecord(string zone) =>
        Read(RecoveryFile) is { Zone: { } held } kept && held == zone ? new(held, kept.Configured == true, kept.Reported == true, kept.Cluster, kept.Reset == true) : null;

    /// <summary>The zone whose recovery key this host keeps; null while it keeps none.</summary>
    public string? RecoveryZone() => Read(RecoveryFile)?.Zone;

    /// <summary>Records the id of the cluster of <paramref name="zone"/> this host set up, as the cluster's <c>sys/seal-status</c> answers it.</summary>
    public void MarkCluster(string zone, string cluster)
    {
        if (Read(RecoveryFile) is not { Zone: { } held } kept || held != zone) throw new InvalidOperationException($"This host keeps no recovery key of the zone '{zone}' ({RecoveryFile}).");
        Write(RecoveryFile, kept with { Cluster = cluster });
    }

    /// <summary>
    /// Records that a person asked the host to set the cluster of <paramref name="zone"/> up again (<paramref name="reset"/>), or that the host no longer
    /// needs to: while it is set, the host initialises the cluster again when it finds its node not initialised.
    /// </summary>
    public void MarkReset(string zone, bool reset)
    {
        if (Read(RecoveryFile) is not { Zone: { } held } kept || held != zone) throw new InvalidOperationException($"This host keeps no recovery key of the zone '{zone}' ({RecoveryFile}).");
        Write(RecoveryFile, kept with { Reset = reset ? true : null });
    }

    /// <summary>The recovery key of <paramref name="zone"/>'s cluster this host keeps, or null. The caller zeroes it.</summary>
    public byte[]? RecoveryKey(string zone) => Read(RecoveryFile) is { Zone: { } held, Wrapped: { } wrapped } && held == zone ? Unwrap(wrapped) : null;

    /// <summary>Records that the set-up of <paramref name="zone"/>'s cluster went further; the recovery key stays as it is.</summary>
    public void MarkRecovery(string zone, bool configured, bool reported)
    {
        if (Read(RecoveryFile) is not { Zone: { } held } kept || held != zone) throw new InvalidOperationException($"This host keeps no recovery key of the zone '{zone}' ({RecoveryFile}).");
        Write(RecoveryFile, kept with { Configured = configured, Reported = reported });
    }

    /// <summary>Keeps the seal key of <paramref name="zone"/> for this host, wrapped under its master key, in place of the one kept before.</summary>
    public void StoreSealKey(string zone, ReadOnlySpan<byte> sealKey)
    {
        if (sealKey.Length != 32) throw new ArgumentException("A seal key is 32 bytes.", nameof(sealKey));
        Write(SealFile, new JsonObjectText { Zone = zone, Wrapped = Wrap(sealKey) });
    }

    /// <summary>The zone whose seal key this host keeps; null while it keeps none.</summary>
    public string? SealZone() => Read(SealFile)?.Zone;

    /// <summary>The seal key of <paramref name="zone"/> this host keeps, or null when it keeps none of that zone. The caller zeroes it.</summary>
    public byte[]? SealKey(string zone) => Read(SealFile) is { Zone: { } held, Wrapped: { } wrapped } && held == zone ? Unwrap(wrapped) : null;

    /// <summary>
    /// Keeps the node's certificate and key (PEM) and the authority of the zone's nodes, the key wrapped under the master key; with <paramref name="kind"/>
    /// <see cref="DbDataKit.Trust.SuiteKinds.Reconciler"/>, the certificate of the zone's reconciler on this machine, in a file of its own.
    /// </summary>
    public void StoreCertificate(string certificatePem, string keyPem, string authorityPem, string kind = DbDataKit.Trust.SuiteKinds.Vault) =>
        Write(FileOf(kind), new JsonObjectText { Certificate = certificatePem, Wrapped = Wrap(Encoding.ASCII.GetBytes(keyPem)), Authority = authorityPem });

    /// <summary>The suite's trust domain, as the node's certificate this host keeps names it (or the reconciler's, by <paramref name="kind"/>); null before its first.</summary>
    public string? TrustDomain(string kind = DbDataKit.Trust.SuiteKinds.Vault)
    {
        using var held = Certificate(kind);
        return held is null ? null : DbDataKit.Trust.SuiteCertificates.NameOf(held)?.Domain;
    }

    /// <summary>The node's certificate this host keeps (or the reconciler's, by <paramref name="kind"/>), without its key; null before its first. The caller disposes it.</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate(string kind = DbDataKit.Trust.SuiteKinds.Vault) =>
        Read(FileOf(kind))?.Certificate is { } pem ? System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem) : null;

    /// <summary>
    /// The certificate of the zone's reconciler this host keeps, with its key, the issuing certificate it was issued under and the suite's root, which
    /// the host presents to fetch the zone's part of the policy; null before its first. The caller disposes it.
    /// </summary>
    public DbDataKit.Trust.SuiteCredential? ReconcilerCredential()
    {
        if (Read(ReconcilerFile) is not { Certificate: { } pem, Wrapped: { } wrapped, Authority: { } authority }) return null;
        var chain = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection();
        chain.ImportFromPem(pem);
        using var root = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(authority);
        var key = Unwrap(wrapped);
        try
        {
            if (chain.Count < 2) throw new InvalidDataException($"{ReconcilerFile} holds no issuing certificate beside the reconciler's own.");
            var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(Encoding.ASCII.GetString(key));
            return new DbDataKit.Trust.SuiteCredential(ecdsa, chain[0], chain[1], root);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            foreach (var c in chain) c.Dispose();
        }
    }

    /// <summary>
    /// The certificates kept after the node's own (or the reconciler's, by <paramref name="kind"/>): the issuing certificate it was issued under, which
    /// the host presents with it to sign in; empty before the first certificate. The caller disposes them.
    /// </summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2Collection ClientIntermediates(string kind = DbDataKit.Trust.SuiteKinds.Vault)
    {
        var all = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection();
        if (Read(FileOf(kind))?.Certificate is not { } pem) return all;
        all.ImportFromPem(pem);
        if (all.Count > 0)
        {
            var own = all[0];
            all.RemoveAt(0);
            own.Dispose();
        }
        return all;
    }

    /// <summary>
    /// The node's certificate with its key, which the host presents to sign in to its zone's cluster as the node (OpenBao's certificate sign-in), or
    /// the reconciler's, by <paramref name="kind"/>; null before its first. The caller disposes it.
    /// </summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? ClientCertificate(string kind = DbDataKit.Trust.SuiteKinds.Vault)
    {
        if (Read(FileOf(kind)) is not { Certificate: { } pem, Wrapped: { } wrapped }) return null;
        var key = Unwrap(wrapped);
        try
        {
            using var withKey = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem, Encoding.ASCII.GetString(key));
            // a key made from PEM is ephemeral, which TLS on Windows cannot use; through PKCS#12 it can, and Linux takes either
            return System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
                withKey.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12), null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public Task<(VaultNodeSecrets? Secrets, string? Missing)> ForAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        var seal = Read(SealFile);
        if (seal is null) return Task.FromResult<(VaultNodeSecrets?, string?)>((null, $"this host holds no seal key of the zone '{node.Zone}' ({SealFile})."));
        if (seal.Zone != node.Zone)
            return Task.FromResult<(VaultNodeSecrets?, string?)>((null, $"the seal key this host holds is the zone '{seal.Zone}''s, and the settings name the zone '{node.Zone}'."));
        var certificate = Read(CertificateFile);
        if (certificate is null) return Task.FromResult<(VaultNodeSecrets?, string?)>((null, $"no certificate of the kind vault was issued to this node yet ({CertificateFile})."));
        var key = Unwrap(certificate.Wrapped!);
        try
        {
            return Task.FromResult<(VaultNodeSecrets?, string?)>((new VaultNodeSecrets(Unwrap(seal.Wrapped!), certificate.Certificate!, Encoding.ASCII.GetString(key), certificate.Authority!), null));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// The rotation's step for the vault node's keys: wraps the seal key, the node's certificate key and the recovery key again under the new master
    /// key's key, so they open once the old master key is deleted. Calls <paramref name="rewrapped"/> once every file is under the new key; returns
    /// null, or why a file was not. A file an earlier run already wrapped again is left as it is; a host that keeps none of them has nothing to do.
    /// </summary>
    public Task<string?> RewrapAsync(Action rewrapped, CancellationToken cancel)
    {
        foreach (var path in new[] { SealFile, CertificateFile, ReconcilerFile, RecoveryFile })
        {
            cancel.ThrowIfCancellationRequested();
            JsonObjectText? kept;
            try { kept = Read(path); }
            // recovery: the rewrap stops at a file it cannot read and answers which one and why
            catch (Exception e) when (e is InvalidDataException or JsonException) { return Task.FromResult<string?>($"{path} cannot be read: {e.Message}"); }
            if (kept?.Wrapped is not { } wrapped) continue;
            if (Keys.Rewrap(wrapped) is not { } again)
                return Task.FromResult<string?>($"{path} opens under neither the old nor the new master key; give the host its vault node's keys again");
            if (again != wrapped) Write(path, kept with { Wrapped = again });
        }
        rewrapped();
        return Task.FromResult<string?>(null);
    }

    private HostKeyWrap Keys => new(master, KeyPurpose);

    private string Wrap(ReadOnlySpan<byte> plain) => Keys.Wrap(plain);

    private byte[] Unwrap(string wrapped) => Keys.Unwrap(wrapped)
        ?? throw new InvalidOperationException($"The vault node's secrets in {keyFolder} are wrapped under a master key this host no longer holds; give the host the seal key and the certificate again.");

    private static void Write(string path, JsonObjectText value) =>
        HostKeyWrap.WriteFile(path, JsonSerializer.Serialize(value with { Version = KeysVersion }, JsonOptions));

    private static JsonObjectText? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var read = JsonSerializer.Deserialize<JsonObjectText>(File.ReadAllText(path), JsonOptions);
        if (read?.Version is { } version && version != KeysVersion)
            throw new InvalidDataException($"{path} is of version {version}, and this host reads version {KeysVersion}; give the host its vault node's keys again.");
        return read;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private sealed record JsonObjectText
    {
        public int? Version { get; set; }
        public bool? Configured { get; set; }
        public bool? Reported { get; set; }
        public string? Cluster { get; set; }
        public bool? Reset { get; set; }
        public string? Zone { get; set; }
        public string? Certificate { get; set; }
        public string? Authority { get; set; }
        public string? Wrapped { get; set; }
    }
}

/// <summary>
/// The record of a zone's cluster that the host of its first node set up: <paramref name="Configured"/> once the certificate sign-in is on and the root
/// token revoked, <paramref name="Reported"/> once the signer was told, <paramref name="Cluster"/> the cluster's id as OpenBao answers it (null in a
/// record written before the host kept it), and <paramref name="Reset"/> while a person asked the host to set the cluster up again.
/// </summary>
public sealed record HostVaultRecovery(string Zone, bool Configured, bool Reported, string? Cluster, bool Reset);

/// <summary>
/// Where the trust policy places this machine's OpenBao node. Each zone of the policy names its vault: an OpenBao zone lists the machines of its nodes
/// by the names they joined the console with, or names none and has one node on the console's machine. The host finds this machine among them by the
/// name its suite certificate was issued for (the name it joined with), and runs that zone's node: the node's name and address are the machine's name,
/// its peers are the zone's other machines, and it votes unless the policy says <c>voter: false</c>. The policy is the one the host holds, checked
/// against the suite's root; a host that holds none, or no certificate, runs no node.
/// Design: docs/host-service.md#the-vault-node
/// </summary>
public sealed class HostVaultPlace(HostSettings settings, DbDataKit.Trust.SuiteTrustFolder folder, ILogger? log = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;

    // the last problem of the held policy, so its exception is logged once and again only when it changes
    private string? lastProblem;

    /// <summary>The node the policy the host holds places on this machine, or null with why not.</summary>
    public (HostVaultNodeSettings? Node, string? Why) Current()
    {
        if (settings.VaultImage is not { } image) return (null, "the host's settings name no OpenBao image (`vault.image`).");
        DbDataKit.Trust.PublishedPolicy? policy;
        try { policy = folder.Policy(); }
        catch (DbDataKit.Trust.PublishedPolicyException e)
        {
            // recovery: no node runs while the policy the host holds cannot be read; the host reads it again at its next look, and logs it once
            if (e.Message != lastProblem) log.LogWarning(e, "The host cannot use the trust policy it holds, so it runs no {Word}.", HostVaultNode.Word);
            lastProblem = e.Message;
            return (null, e.Message);
        }
        if (policy is null) return (null, "the host holds no trust policy yet; it fetches one from the console once it has joined.");
        if (Machine() is not { } machine) return (null, "the host holds no suite certificate yet, so it does not know the name this machine joined the console with.");
        return Of(policy.Policy, machine, settings.Services.Any(s => s.Service == Hosting.Startup.SuiteServices.Console), image);
    }

    /// <summary>
    /// The node <paramref name="policy"/> places on <paramref name="machine"/>, run from <paramref name="image"/>; <paramref name="consoleMachine"/> is
    /// true on the machine that runs the console, which holds the node of a zone that names no machine.
    /// </summary>
    public static (HostVaultNodeSettings? Node, string? Why) Of(DbDataKit.Trust.TrustPolicy policy, string machine, bool consoleMachine, string image)
    {
        if (policy.VaultNodeOn(machine, consoleMachine) is not { } placed) return (null, $"the trust policy places no zone's OpenBao node on this machine ({machine}).");
        var (zone, node) = placed;
        return (new HostVaultNodeSettings(image, zone.Name, node.Machine, node.Machine,
            [.. zone.Keeps.Nodes.Where(n => n != node).Select(n => n.Machine)]) { Voter = node.Voter, First = zone.Keeps.IsFirst(node) }, null);
    }

    // the machine's name as it joined the console: the settings' console section on a machine that joined one elsewhere, and otherwise the name the
    // host's suite certificate was issued for
    private string? Machine()
    {
        if (settings.Console is { } console) return console.Machine;
        using var certificate = folder.Certificate();
        if (certificate?.Extensions.OfType<System.Security.Cryptography.X509Certificates.X509SubjectAlternativeNameExtension>().FirstOrDefault() is not { } names) return null;
        return names.EnumerateDnsNames().FirstOrDefault() ?? names.EnumerateIPAddresses().FirstOrDefault()?.ToString();
    }
}

/// <summary>
/// Keeps the vault node's certificate of the kind <c>vault</c> (<c>spiffe://&lt;trust domain&gt;/vault/&lt;zone&gt;/&lt;machine&gt;</c>) current: when the host holds none for
/// the node the policy places here, holds one of another zone or machine, holds one two thirds of the way through its life, or holds one made with an
/// issuing key the host's key list no longer names, it makes a new key and asks the console for a certificate
/// (<see cref="DbDataKit.Trust.SuiteTrustKeeper.VaultCertificateAsync"/>), and keeps it with its key wrapped under the master key. The reconciler's
/// certificate is renewed for a replaced issuing key only when the host asks (<c>replaced</c>), after the zone's reconciler moved the cluster's roles
/// with it. A request that fails is tried again after <see cref="DbDataKit.Trust.SuiteTrustKeeper.Interval"/>.
/// Design: docs/vaults.md#the-nodes-certificate
/// </summary>
/// <param name="secrets">Where the host keeps the certificate and its key.</param>
/// <param name="keeper">Asks the console for the certificate, signed with the host's own key.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where the certificates kept and the failures are written.</param>
/// <param name="kind">The kind of certificate kept: the node's (<see cref="DbDataKit.Trust.SuiteKinds.Vault"/>), or the zone's reconciler's on this machine
/// (<see cref="DbDataKit.Trust.SuiteKinds.Reconciler"/>), which only the host holds and with which it writes the cluster's rules.</param>
/// <param name="keys">The key list the host holds; null, or a function that returns null, renews for no replaced key.</param>
public sealed class HostVaultCertificate(HostVaultSecrets secrets, DbDataKit.Trust.SuiteTrustKeeper keeper, TimeProvider? clock = null, ILogger? log = null,
    string kind = DbDataKit.Trust.SuiteKinds.Vault, Func<DbDataKit.Trust.SuiteKeyList?>? keys = null)
{
    // how the host's log names the certificate's holder
    private string What => kind == DbDataKit.Trust.SuiteKinds.Vault ? "its vault node" : "the zone's reconciler on this machine";

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset failedAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Asks for a certificate when the one held is missing, of another node or due, or, for the node's, made with an issuing key the key list no longer
    /// names; with <paramref name="replaced"/>, also when the one held was made with such a key. Returns true when it stored a new one, so the running
    /// node is given it. A refusal or a console out of reach is logged, and the node keeps the certificate it holds until it ends.
    /// </summary>
    public async Task<bool> EnsureAsync(HostVaultNodeSettings node, CancellationToken cancel, bool replaced = false)
    {
        var name = DbDataKit.Trust.SuiteName.Of(keeper.Folder.TrustDomain() ?? throw new InvalidOperationException("The host holds no suite root yet, so it cannot name its vault node."),
            kind, node.Zone, node.Node);
        var now = clock.GetUtcNow();
        using (var held = secrets.Certificate(kind))
            if (held is not null && string.Equals(DbDataKit.Trust.SuiteCertificates.NameOf(held)?.ToString(), name.ToString(), StringComparison.OrdinalIgnoreCase)
                && now < DbDataKit.Trust.SuiteCredential.RenewalAtOf(held) && !((replaced || kind == DbDataKit.Trust.SuiteKinds.Vault) && Unlisted()))
                return false;
        if (now - failedAt < DbDataKit.Trust.SuiteTrustKeeper.Interval) return false;
        using var key = DbDataKit.Trust.SuiteCredential.NewKey();
        try
        {
            using var chain = await keeper.VaultCertificateAsync(key, name, cancel);
            secrets.StoreCertificate(chain.Certificate.ExportCertificatePem() + "\n" + chain.Issuing.ExportCertificatePem() + "\n", key.ExportPkcs8PrivateKeyPem(),
                chain.Root.ExportCertificatePem() + "\n", kind);
            failedAt = DateTimeOffset.MinValue;
            log.LogInformation("The host keeps the certificate of {What} {Name}, until {End:u}.", What, name, chain.Certificate.NotAfter.ToUniversalTime());
            return true;
        }
        catch (DbDataKit.Trust.SuiteTrustException e)
        {
            // retry: asked again at a look after the keeper's interval; the node keeps the certificate it holds until it ends
            failedAt = now;
            log.LogWarning(e, "The host could not get a certificate for {What} {Name}: {Problem}", What, name, e.Message);
            return false;
        }
    }

    // whether the certificate held was made with an issuing key the host's key list does not name: a key that was replaced
    private bool Unlisted()
    {
        DbDataKit.Trust.SuiteKeyList? list;
        try { list = keys?.Invoke(); }
        // recovery: a key list that does not read names no key, and the host's own renewal says why
        catch (DbDataKit.Trust.SuiteKeyListException) { return false; }
        if (list is null) return false;
        var issuing = secrets.ClientIntermediates(kind);
        try { return issuing.Count > 0 && !issuing.Any(list.ListsIssuing); }
        finally { foreach (var each in issuing) each.Dispose(); }
    }
}

/// <summary>
/// Gets the zone's seal key for this host and gives it to the other hosts of the cluster. A host whose node has no seal key of its zone makes a P-256
/// key for the request, signs the request with its suite certificate's key and asks the console (<see cref="DbDataKit.Trust.SuiteTrustKeeper.SealKeyAsync"/>):
/// the signer makes the key for the cluster's first node, and any other request waits at the console until a host of the cluster answers it. A host
/// that keeps the key looks for waiting requests of its zone at each look, checks each one itself against the suite's root, its revocation list and
/// the policy it holds, and answers it with the key sealed for the request's key. The console carries only sealed keys.
/// Design: docs/vaults.md#the-seal-key
/// </summary>
public sealed class HostVaultSealKey(HostVaultSecrets secrets, DbDataKit.Trust.SuiteTrustKeeper keeper, DbDataKit.Trust.SuiteTrustFolder folder, TimeProvider? clock = null,
    ILogger? log = null) : IDisposable
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset failedAt = DateTimeOffset.MinValue;
    private (string Zone, System.Security.Cryptography.ECDiffieHellman Key)? asking;
    private bool waitLogged;

    /// <summary>
    /// Asks for the seal key of <paramref name="node"/>'s zone when the host keeps none of it; true when it kept one now. The same request key is used
    /// until an answer comes, so an answer a host of the cluster gave opens with it. A refusal or a console out of reach is logged and asked again after
    /// <see cref="DbDataKit.Trust.SuiteTrustKeeper.Interval"/>.
    /// </summary>
    public async Task<bool> EnsureAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (secrets.SealZone() == node.Zone) return false;
        var now = clock.GetUtcNow();
        if (now - failedAt < DbDataKit.Trust.SuiteTrustKeeper.Interval) return false;
        if (asking is not { } current || current.Zone != node.Zone)
        {
            asking?.Key.Dispose();
            asking = current = (node.Zone, DbDataKit.Trust.VaultSealKey.NewRequestKey());
            waitLogged = false;
        }
        var request = new DbDataKit.Trust.VaultSealRequest(node.Zone, node.Node, Convert.ToBase64String(current.Key.ExportSubjectPublicKeyInfo()));
        try
        {
            var answer = await keeper.SealKeyAsync(request, cancel);
            if (answer.Wrapped is not { } wrapped)
            {
                if (!waitLogged) log.LogInformation("The host asked for the seal key of the zone {Zone}; a host of the zone's cluster gives it at its next look.", node.Zone);
                waitLogged = true;
                return false;
            }
            var key = DbDataKit.Trust.VaultSealKey.Unwrap(wrapped, current.Key, node.Zone);
            try { secrets.StoreSealKey(node.Zone, key); }
            finally { CryptographicOperations.ZeroMemory(key); }
            current.Key.Dispose();
            asking = null;
            failedAt = DateTimeOffset.MinValue;
            log.LogInformation("The host keeps the seal key of the zone {Zone}, wrapped under its master key.", node.Zone);
            return true;
        }
        catch (Exception e) when (e is DbDataKit.Trust.SuiteTrustException or CryptographicException)
        {
            // retry: asked again at a look after the keeper's interval; the node waits for the key
            failedAt = now;
            log.LogWarning(e, "The host could not get the seal key of the zone {Zone}: {Problem}", node.Zone, e.Message);
            return false;
        }
    }

    /// <summary>
    /// Answers the requests for the seal key of <paramref name="node"/>'s zone that wait at the console, when this host keeps the key; the number
    /// answered. A request is answered only when its host's certificate chains to the suite's root, is not revoked, names one machine, the one the
    /// request names, which the policy the host holds places a node of the same zone on, and the request is signed with that certificate's key for a
    /// seal key's request within the last hour (<see cref="DbDataKit.Trust.VaultSealRequest.Waits"/>). The
    /// signer writes into a host's certificate the machine its join token named, so a host cannot take another machine's name at its join.
    /// Design: docs/vaults.md#the-seal-key
    /// </summary>
    public async Task<int> GiveAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (secrets.SealZone() != node.Zone) return 0;
        var now = clock.GetUtcNow();
        if (now - failedAt < DbDataKit.Trust.SuiteTrustKeeper.Interval) return 0;
        try
        {
            var waiting = await keeper.SealWaitingAsync(node.Zone, cancel);
            if (waiting.Asked.Count == 0) return 0;
            var sealKey = secrets.SealKey(node.Zone);
            if (sealKey is null) return 0;
            var given = 0;
            try
            {
                foreach (var asked in waiting.Asked)
                {
                    if (Problem(asked, node.Zone, out var recipient) is { } problem)
                    {
                        log.LogWarning("The host did not give the seal key of the zone {Zone} for a request that waits at the console: {Problem}", node.Zone, problem);
                        continue;
                    }
                    using (recipient)
                        await keeper.GiveSealKeyAsync(new DbDataKit.Trust.SealGiven(asked.Id, DbDataKit.Trust.VaultSealKey.Wrap(sealKey, node.Zone, recipient!)), cancel);
                    given++;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sealKey);
            }
            if (given > 0) log.LogInformation("The host gave the seal key of the zone {Zone} to {Count} host(s) of the cluster that asked for it.", node.Zone, given);
            return given;
        }
        catch (DbDataKit.Trust.SuiteTrustException e)
        {
            // retry: the requests wait at the console, and the host looks again after the keeper's interval
            failedAt = now;
            log.LogWarning(e, "The host could not look for requests for the seal key of the zone {Zone}: {Problem}", node.Zone, e.Message);
            return 0;
        }
    }

    // why the host does not answer this request; null with the request's key when it does
    private string? Problem(DbDataKit.Trust.SealAsked asked, string zone, out System.Security.Cryptography.ECDiffieHellman? recipient)
    {
        recipient = null;
        X509Certificate2 certificate;
        try { certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(asked.Certificate)); }
        catch (Exception e) when (e is FormatException or CryptographicException) // recovery: a request that does not read is not answered; the reason is logged
        {
            return "its certificate does not read: " + e.Message;
        }
        using (certificate)
        {
            if (folder.Peers() is not { } peers) return "this host holds no suite root";
            var check = peers.Check(certificate, DbDataKit.Trust.SuiteExpectation.Exactly(DbDataKit.Trust.SuiteKinds.Host, null));
            if (!check.Ok) return $"its host's certificate is refused: {check.Problem}";
            if (!asked.Proof.SignedBy(certificate, DbDataKit.Trust.ProofCalls.Seal, check.Peer!.ToString(), asked.Request))
                return $"it is not signed with the key of {check.Peer}'s certificate for a seal key's request";
            // a request older than the console keeps one is a copy the console kept or carried again: the requesting host signs a new one at each look
            var now = clock.GetUtcNow();
            if (now - asked.Proof.Time > DbDataKit.Trust.VaultSealRequest.Waits + DbDataKit.Trust.SuiteClock.Tolerance || asked.Proof.Time - now > DbDataKit.Trust.SuiteClock.Tolerance)
                return $"it was signed at {asked.Proof.Time:u}, and a host answers a request signed within the last {DbDataKit.Trust.VaultSealRequest.Waits.TotalMinutes:0} minutes";
            DbDataKit.Trust.VaultSealRequest request;
            try { request = DbDataKit.Trust.VaultSealRequest.Read(asked.Request); }
            catch (ArgumentException e) // recovery: a request that does not read is not answered; the reason is logged
            {
                return e.Message;
            }
            // a host's certificate names one machine, the one its join token named; one that names more is not taken for any of them
            var machines = DbDataKit.Trust.SuiteCertificates.AddressesOf(certificate);
            if (machines.Count != 1) return $"the certificate of {check.Peer} names {machines.Count} machines, and a host's certificate names one";
            var machine = machines[0];
            DbDataKit.Trust.TrustPolicy? policy;
            try { policy = folder.Policy()?.Policy; }
            catch (DbDataKit.Trust.PublishedPolicyException e) // recovery: with no policy that reads, no request is answered; the reason is logged
            {
                return e.Message;
            }
            if (policy?.VaultNodeOn(machine, consoleMachine: false) is not { } placed || placed.Zone.Name != zone || request.Zone != zone
                || !string.Equals(request.Node, machine, StringComparison.OrdinalIgnoreCase))
                return $"the policy this host holds places no node of the zone '{zone}' on the machine {machine} of {check.Peer}";
            try { recipient = DbDataKit.Trust.VaultSealKey.ReadRequest(request.Key); }
            catch (ArgumentException e) // recovery: a request whose key does not read is not answered; the reason is logged
            {
                return e.Message;
            }
            return null;
        }
    }

    public void Dispose() => asking?.Key.Dispose();
}
