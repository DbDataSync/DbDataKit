using DbDataKit.Hosting.Startup;

namespace DbDataKit.Recovery;

/// <summary>
/// One kind of key or certificate the suite keeps: what it protects, where it is kept, who makes it, how it rotates or expires, and what losing it
/// costs, with the way back. The texts are the bullets of its section in <c>docs/configuration.md</c>, word for word (Markdown: backticks for commands
/// and names, a line starting <c>- </c> for each item of a list), and a test holds the two together; the console's Keys and certificates screen shows them.
/// Design: docs/configuration.md#keys-key-rings-and-certificates
/// </summary>
/// <param name="Id">The kind as a report names it, such as <c>service-key-ring</c>.</param>
/// <param name="Title">The heading of its section in <c>docs/configuration.md</c>.</param>
/// <param name="Protects">What it protects.</param>
/// <param name="Kept">Where it is kept, and how it is protected there.</param>
/// <param name="Made">Who makes it, and when.</param>
/// <param name="Rotates">How it is rotated; null when its section says it is not, or says nothing.</param>
/// <param name="Expires">When it expires; null when its section says nothing.</param>
/// <param name="Lost">What losing it costs, and the way back.</param>
public sealed record RecoveryKeyKind(string Id, string Title, string Protects, string Kept, string Made, string? Rotates, string? Expires, string Lost);

/// <summary>Every kind of key and certificate, in the order <c>docs/configuration.md</c> lists them.</summary>
public static class RecoveryKeys
{
    public const string HostMasterKey = "host-master-key";
    public const string ServiceKeyRing = "service-key-ring";
    public const string ConsoleManagementKey = "console-management-key";
    public const string PublisherKey = "publisher-key";
    public const string ConsoleIdentityClientSecret = "console-identity-client-secret";
    public const string GroupKey = "group-key";
    public const string GatewayMaskKey = "gateway-mask-key";
    public const string ServiceCertificate = "service-certificate";
    public const string SuiteAuthority = "suite-authority";
    public const string ConsoleDataProtection = "console-data-protection";
    public const string IdentityHomeSigningKeys = "identity-home-signing-keys";
    public const string StateLoginPassword = "state-login-password";
    public const string StateLoginKerberosAccount = "state-login-kerberos-account";

    // a file in the host service's settings folder, as a message names it
    private static string HostFile(string relativePath) => ServicePaths.FileIn(relativePath, ServiceFolder.Settings, ServicePaths.HostService);

    /// <summary>Every kind, in the order of the docs.</summary>
    public static IReadOnlyList<RecoveryKeyKind> All { get; } =
    [
        new(HostMasterKey, "The host's master key",
            Protects: "every service's key ring in its volume, on a machine the host service runs. Each service's key is HKDF-SHA256 of the master key and the service's name, so one service's key tells nothing of another's.",
            Kept: $"a file only root can read in {HostFile(HostFolderNames.KeyFolder + "/")} (mode 0700). With `master_key: tpm` the file is sealed to the machine's TPM by `systemd-creds`, so a copy of the disk does not open it elsewhere.",
            Made: "by the host at its first start.",
            Rotates: "`sudo dbdatakit key rotate` makes a new master key and writes every service's key ring again under the keys derived from it ([host-service.md](host-service.md#rotating-the-master-key)). The old key is deleted when every service is done. A rotation that stops halfway leaves every ring readable, and running the command again finishes it. `dbdatakit status` shows the date of the last rotation. Export the key again after a rotation: an export made before it holds the old key.",
            Expires: null,
            Lost: "no service's key ring opens, so every secret in every volume of the machine is lost with it: the state passwords, the certificates' passwords, the copies of the group keys and every secret stored on the service. The way back is `dbdatakit key import <file>` from an export. Without an export, each service's secrets are made or set again: `dbdatakit state reset <service>` for the state password, a new certificate and a new join for each service, and every stored secret entered again."),
        new(ServiceKeyRing, "A service's key ring",
            Protects: "the service's secret store, `secrets/secrets.yaml` in its volume, where every value is encrypted with AES-256-GCM.",
            Kept: "in `secrets/keys/` of the volume, protected one of four ways:\n- In a container the host started: wrapped with the key the host derives for that service, so it opens only in that service's container on a host that holds the same master key.\n- On Windows: under DPAPI for the machine, in a folder only the service's account, SYSTEM and Administrators can reach.\n- On Linux or macOS without the host: a file only the service's account can read (mode 0600 in a 0700 folder).\n- From outside: `secrets.keyFile` in the settings, or `DBDATAKIT_SECRETS_KEY_FILE`, naming a key the platform provides.",
            Made: "by the service at its first start.",
            Rotates: "`secret rotate-key` makes a new key and encrypts every value again under it.",
            Expires: null,
            Lost: "every secret in the store is lost. Back it up with `secret key-backup <file>`, which seals the keys under a passphrase, and restore it with `secret key-restore <file>`. Under the host, a copy of the volume, taken while the service is stopped, is the backup; it opens only on a host that holds the same master key or its import. What each lost secret costs is below: the state password is set again, the certificate is made again and the service joins again, which also gives it back its group's key."),
        new(ConsoleManagementKey, "The console's management key",
            Protects: "who the console is to the servers it manages. The console signs each call's token with it, and each server checks the token against the public half, which the token carries signed by the suite's policy key for one hour.",
            Kept: "in the console's memory only. The signer signs its public half for an hour ([suite-trust.md](suite-trust.md#the-consoles-management-key)).",
            Made: "by the console at its start, and again every 40 minutes.",
            Rotates: "every 40 minutes, with no step by anyone.",
            Expires: "one hour after the signer signed it.",
            Lost: "with the console's process, and made again at its next start. A console that cannot reach the signer keeps its last key until its hour ends, and then its calls to the servers stop until it can."),
        new(PublisherKey, "The suite's publisher key",
            Protects: "the versions the console deploys. The policy the signer signs names its public half, and every Runner and Gateway group checks the signature of each version against the keys the policy names.",
            Kept: "in the signer's secret store, `dbdatakit:server:trust:publisher`, beside the suite's issuing and policy keys.",
            Made: "at the signer's first start.",
            Rotates: "`dbdatakit signer replace-keys` makes a new one with the issuing and policy keys. The policy names the old one as replaced: the versions it signed stay, and no new version signed with it is taken.",
            Expires: null,
            Lost: "with the signer's secret store, and with it the suite's issuing and policy keys ([The suite's authority](#the-suites-authority-and-each-trusted-suite-peers-suite-certificate)). A signer that holds its other keys and lost only this one makes a new one at its next start."),
        new(ConsoleIdentityClientSecret, "The console's client secret at the identity home",
            Protects: "the console's sign-in through the identity home. The console sends it to the home when it trades a person's sign-in or refresh token.",
            Kept: "in the console's secret store, `dbdatakit:server:identity-home:client-secret`. It is never in an environment variable or a settings file.",
            Made: "by the console, when it registers itself at the home of the first Gateway that joins it ([How a console signs people in](../Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in)).",
            Rotates: null,
            Expires: null,
            Lost: "at its next start the console registers itself at the same home again, as a new client with a new secret. Until then nobody signs in through the home, and the sessions through the old client end. The break-glass administrators sign in as before."),
        new(GroupKey, "The group keys",
            Protects: "what a group keeps encrypted in its shared state.\n- A Gateway group, `dbdatakit:gateway:state:session-key`: its clients' sessions and secrets, its identity home's signing keys and the mask key.\n- A Runner group, `dbdatakit:runner:state:group-key`: the logins sent to the group.",
            Kept: "a copy in each instance's secret store, and a copy in the console's store under `dbdatakit:server:group-key:<instance id>`. The state holds a check value, so an instance given another key is refused at its start, naming the secret.",
            Made: "by the console at the first join of an instance of the group, and handed to each instance in the join's answer. A Gateway that ran alone first made its own key and sends it with its join; the console keeps that one when it holds no copy for the group.",
            Rotates: null,
            Expires: "never. It is not rotated.",
            Lost: "- On one instance: the instance joins again, and the console hands it the key.\n- In the console only: the instances keep working. Take the key from an instance that holds it (`group-key take`, above). A join is refused until then, and no new key is made.\n- Everywhere: what the group encrypted cannot be read. A Gateway group loses its sessions, its clients' secrets, its identity home's signing keys and the mask key, so every hashed mask changes. A Runner group loses the logins sent to it. `group-key reset --yes`, run on a machine of the group, removes those values and the group's check value; the next join gives the group a new key, and the logins and secrets are sent again. The reset is refused on an instance that holds the key, and each reset is written to the group's audit as `group.key.reset`."),
        new(GatewayMaskKey, "The Gateway's mask key",
            Protects: "nothing secret. It is the key of the keyed hash that masks a column with `mask: hash`, so every instance gives the same mask.",
            Kept: "in the group's state, encrypted with the group's key.",
            Made: "at its first use.",
            Rotates: "the Gateway's **Access rules** screen, or `POST /api/v1/access/mask-key/rotate`, by an administrator. Every hashed mask then changes.",
            Expires: null,
            Lost: "with the group's key. A new one is made, and every hashed mask changes."),
        new(ServiceCertificate, "Each service's own certificate",
            Protects: "the listeners people reach, such as the console's web address and the Gateway's public listener and Flight SQL, when an administrator bound no certificate to them, and a service's management listener before it has joined a console. Once a service has joined, its management listener and its calls to other trusted suite peers use its suite certificate instead; no list of certificates is kept on either side ([suite-trust.md](suite-trust.md#every-call-between-trusted-suite-peers)).",
            Kept: "a self-signed PFX in the volume (`tls.pfx` for the console, the Runner and the Workspace; `dbdatagateway-selfsigned.pfx` for the Gateway), encrypted with a random password kept in the service's own store under `dbdatakit:server:tls:pfx-password`. A Gateway's certificate for the names of its host-name list is `dbdatagateway-public-selfsigned.pfx`, with its password under `dbdatakit:server:tls:public-pfx-password`.",
            Made: "by the service at its first start.",
            Rotates: null,
            Expires: "after 365 days.",
            Lost: "the service makes a new certificate at its next start. No trusted suite peer checks this certificate, so every link stays up; a person's browser or BI tool that was told to trust the old certificate asks again."),
        new(SuiteAuthority, "The suite's authority and each trusted suite peer's suite certificate",
            Protects: "the certificates trusted suite peers present to each other and the policy the console publishes ([suite-trust.md](suite-trust.md)).",
            Kept: $"the signer keeps the suite's root, issuing key and policy key in its secret store, with the publisher key: in {HostFile(HostFolderNames.SignerFolder + "/")} when the host service runs it, otherwise in the console's store. The console keeps their certificates in its `trust/` folder. Each trusted suite peer keeps the suite's root, the issuing key's certificate, its own certificate and the policy it holds in `trust/` of its volume, and its certificate's key in its own store under `dbdatakit:server:trust:key`. A host service keeps its key in {HostFile(HostFolderNames.KeyFolder + "/" + HostFolderNames.SuiteFolder + "/" + HostFolderNames.SuiteKeyFile)}, wrapped under its master key.",
            Made: "the authority at the signer's first start; a trusted suite peer's key and certificate when it joins.",
            Rotates: null,
            Expires: "the root after ten years; a trusted suite peer's certificate after 30 days.",
            Lost: "a lost root means every trusted suite peer joins again. A lost issuing or policy key means a new root too, and every trusted suite peer joins again: `dbdatakit signer replace-keys` replaces a stolen one, not a lost one ([suite-trust.md](suite-trust.md#the-signer)). A peer that lost its key or certificate joins again."),
        new(ConsoleDataProtection, "The framework's key ring of the console",
            Protects: "the refresh tokens of people who signed in through an identity home.",
            Kept: "`dataprotection/` in the console's volume.",
            Made: "at the console's first start.",
            Rotates: null,
            Expires: null,
            Lost: "each person signed in through the home signs in again."),
        new(IdentityHomeSigningKeys, "The identity home's signing keys",
            Protects: "the tokens the home issues. A console or an app that trusts the home checks them against the home's published keys.",
            Kept: "in the Gateway group's state, encrypted with the group's key.",
            Made: "at the home's first use.",
            Rotates: null,
            Expires: null,
            Lost: "with the group's key: the Gateway's home does not start, naming the group's key."),
        new(StateLoginPassword, "The state login's password",
            Protects: "the service's login to its state database.",
            Kept: "in the service's own store, `dbdatakit:server:state:host`. The secrets screens and the secrets API leave it out.",
            Made: "by the host when it starts a state container or is given an administrator's login; otherwise by the database's administrator.",
            Rotates: null,
            Expires: null,
            Lost: "`dbdatakit state reset <service>` makes a new one under the host. Without the host, set a new password on the login and store it with `<program> secret set dbdatakit:server:state:host`, which asks for it."),
        new(StateLoginKerberosAccount, "The state login's Kerberos account",
            Protects: "the service's login to its state database when the login signs in to the domain as a Kerberos account (`Kerberos Account=<name>` in the state connection, in place of a password).",
            Kept: "in the service's own store, `dbdatakit:server:kerberos:<name>:keytab` and `dbdatakit:server:kerberos:<name>:account`.",
            Made: "by `<program> secret kerberos <name> --account <sAMAccountName> --domain <dns name>`, which asks for the account's password (`docs/kerberos.md`, \"The state login\").",
            Rotates: null,
            Expires: null,
            Lost: "run the same command again with the account's password."),
    ];

    /// <summary>The kind a report names, or null.</summary>
    public static RecoveryKeyKind? Find(string id) => All.FirstOrDefault(k => k.Id == id);
}
