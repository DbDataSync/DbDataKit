using DbDataKit.Config;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Connections;

/// <summary>Whether a connection may write. A <see cref="Readonly"/> connection forbids a write login (Build DDB-455).</summary>
public enum AccessMode { Readwrite, Readonly }

/// <summary>How the connection authenticates.</summary>
public enum AuthMode { Sql, Integrated, None, Token }

/// <summary>Which login a caller wants. <see cref="Read"/> never falls back to the write login.</summary>
public enum LoginRole { Default, Read, Write }

/// <summary>Host/port/database form of an address. Mutually exclusive with a connection string.</summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase)]
public sealed class AddressSpec
{
    public string? Host { get; set; }
    [ConfigKey(Min = 1, Max = 65535)]
    public int? Port { get; set; }
    public string? Database { get; set; }
}

/// <summary>One login: a user plus a secret reference, a whole-string secret, or a token secret. Never a literal password.</summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase)]
public sealed class LoginSpec
{
    public AuthMode Mode { get; set; } = AuthMode.Sql;
    public string? User { get; set; }
    public string? PasswordSecret { get; set; }
    public string? ConnectionStringSecret { get; set; }
    public string? TokenSecret { get; set; }

    /// <summary>
    /// An <c>integrated</c> login of SQL Server or PostgreSQL: the Kerberos account of the service (its name on the service's Kerberos accounts card) that the
    /// process signs in to the domain as, on Linux. PostgreSQL's role is <see cref="User"/>, or the account's sAMAccountName when no user is written.
    /// Design: docs/kerberos.md#connections-that-sign-in-with-an-account
    /// </summary>
    [ConfigKey(Pattern = DbDataKit.Kerberos.KerberosAccountRequest.NamePatternText)]
    public string? KerberosAccount { get; set; }
}

/// <summary>TLS: encrypt and verify by default. Opting out is explicit and per connection.</summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase)]
public sealed class TlsSpec
{
    public bool Encrypt { get; set; } = true;
    public bool Verify { get; set; } = true;
    public string? CaFile { get; set; }
    public bool TrustServerCertificate { get; set; }

    /// <summary>True when certificate validation is on: <see cref="Verify"/> and not <see cref="TrustServerCertificate"/>.</summary>
    [ConfigIgnore]
    public bool EffectiveVerify => Verify && !TrustServerCertificate;
}

/// <summary>Timeouts in seconds. Never null: an unset timeout is the default, not "forever" (Gateway gap).</summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase)]
public sealed class TimeoutSpec
{
    [ConfigKey(Min = 1, Max = 86400)]
    public int ConnectS { get; set; } = 15;
    [ConfigKey(Min = 1, Max = 86400)]
    public int CommandS { get; set; } = 300;
}

/// <summary>Per-product settings (<c>extensions.sync</c>, <c>extensions.gateway</c>, ...), kept as nodes so each product binds its own part.</summary>
[ConfigSchema(UnknownKeys = UnknownKeyPolicy.Preserve)]
public sealed class ExtensionBag
{
    [ConfigExtra]
    public Dictionary<string, YamlNode> Items { get; set; } = [];
}

/// <summary>
/// The <c>cache:</c> section of a connection definition used as a serving data source (plan 24a UC03; <c>connection/2</c>): whether results of this data source are cached in the serving layer, at most for how long, who may
/// share an entry and which dataset it is about. Off unless <see cref="Enabled"/>. The values are checked by <see cref="ConnectionDefinitionLoader"/> with <see cref="CacheSection"/>'s rules.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "The cache setting of a serving data source (connection/2).")]
public sealed class CacheSpec
{
    public bool Enabled { get; set; }

    /// <summary>A whole number and a unit (<c>90s</c>, <c>5m</c>, <c>2h</c>), at most <c>24h</c>.</summary>
    [ConfigKey(Pattern = CacheSection.TtlPattern)]
    public string Ttl { get; set; } = "5m";

    /// <summary>caller | rules | shared.</summary>
    [ConfigKey(Pattern = "caller|rules|shared")]
    public string Scope { get; set; } = "caller";

    public string? Dataset { get; set; }
}

/// <summary>
/// The <c>grants:</c> section of a connection definition used as a serving data source (plan 22a GP03, owner decision of 2026-11-08; <c>connection/2</c>): which people of the identity home may read the data source, by home group, or everyone.
/// The grants are part of the definition a Build project publishes: a publish replaces them completely, and the Gateway that serves the data source enforces exactly what the definition says (it has no grants of its own to add or take away).
/// A data source with no <c>grants</c> (or an empty one) is used by no home user.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "Who may read a serving data source: home groups, or everyone (connection/2).")]
public sealed class GrantsSpec
{
    /// <summary>The identity home's groups whose members may use the data source (names match ignoring case). Not together with <see cref="Everyone"/>.</summary>
    public List<string> Groups { get; set; } = [];

    /// <summary>Every user of the identity home may use the data source, whatever their groups. Say it explicitly: leaving the groups out opens nothing.</summary>
    public bool Everyone { get; set; }
}

/// <summary>
/// How a connection of an outside kind (<c>http</c>, <c>model-provider</c>) signs in (plan 27a IX01 and IX02; <c>connection/2</c>, additive). Every secret is a <b>reference</b> (<c>secret:</c>, <c>env:</c>, <c>file:</c>, <c>keyring:</c>, <c>dpapi:</c>), never the value.
/// <c>method</c> is <c>none</c>, <c>api_key</c> (<see cref="KeySecret"/> sent in the header or query parameter <see cref="Name"/>, after <see cref="Prefix"/>), <c>basic</c> (<see cref="User"/> and <see cref="PasswordSecret"/>),
/// <c>oauth2_client_credentials</c> (<see cref="TokenUrl"/>, <see cref="ClientId"/>, <see cref="ClientSecretSecret"/>, <see cref="Scope"/>; the token is cached and refreshed), <c>oauth2_authorization_code</c> (plan 27a IX03: a person gives consent once on the console, the refresh token is kept as the
/// secret <see cref="RefreshTokenSecret"/> and every access token is got from it), <c>client_certificate</c> (a PKCS#12 file or a secret holding it as Base64)
/// <c>windows</c> (kind <c>report-catalog</c> only; NTLM or Negotiate: <see cref="User"/> and <see cref="PasswordSecret"/>) and <c>integrated</c> (kinds <c>http</c> and <c>report-catalog</c>: no key in the file, the service's Kerberos account <see cref="KerberosAccount"/> or the identity the host process runs as),
/// or <c>signed_webhook</c> (plan 22a GP18 fold: the request body is signed with HMAC-SHA256 and a timestamp using the shared secret <see cref="KeySecret"/>, sent in the header <see cref="Name"/>, default <c>X-DbData-Signature</c>).
/// A vault signs in with what the service is: <c>client_certificate</c> with the service's own suite certificate (kinds <c>openbao</c> and <c>hashicorp-vault</c>), and
/// <c>integrated</c>, the managed identity of the Azure machine it runs on (kind <c>azure-key-vault</c>).
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "How a connection of an outside kind signs in (connection/2).")]
public sealed class SignInSpec
{
    [ConfigKey(Pattern = "none|api_key|basic|oauth2_client_credentials|oauth2_authorization_code|client_certificate|signed_webhook|ssh_key|kerberos|windows|integrated|access_key|shared_key|sas_token")]
    public string Method { get; set; } = "none";

    /// <summary>api_key: where the key goes, <c>header</c> or <c>query</c>.</summary>
    [ConfigKey(Pattern = "header|query")]
    public string In { get; set; } = "header";

    /// <summary>api_key: the header or query parameter name (default <c>X-Api-Key</c>, or <c>api_key</c> in a query).</summary>
    public string? Name { get; set; }

    /// <summary>api_key: text written before the key in a header, such as <c>Bearer </c>.</summary>
    public string? Prefix { get; set; }

    public string? KeySecret { get; set; }
    public string? User { get; set; }
    public string? PasswordSecret { get; set; }
    public string? TokenUrl { get; set; }

    /// <summary>oauth2_authorization_code: the address where a person gives consent (the provider's authorization endpoint).</summary>
    public string? AuthorizeUrl { get; set; }

    /// <summary>oauth2_authorization_code: the address that revokes a token (RFC 7009); none: revoking only forgets the token here.</summary>
    public string? RevokeUrl { get; set; }

    /// <summary>oauth2_authorization_code: the reference of the secret that keeps the refresh token the consent gave (the console writes it; it is never typed). Convention: <c>secret:dbdatakit:server:connection:&lt;name&gt;:refresh_token</c>.</summary>
    public string? RefreshTokenSecret { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecretSecret { get; set; }
    public string? Scope { get; set; }

    /// <summary>oauth2_client_credentials: how the client signs in to the token address, <c>basic</c> (default) or <c>body</c>.</summary>
    [ConfigKey(Pattern = "basic|body")]
    public string ClientAuth { get; set; } = "basic";

    /// <summary>client_certificate: a PKCS#12 (.pfx) file on this machine ...</summary>
    public string? CertificateFile { get; set; }

    /// <summary>... or a secret reference that holds it as Base64.</summary>
    public string? CertificateSecret { get; set; }
    public string? CertificatePasswordSecret { get; set; }

    /// <summary>ssh_key (plan 27a IX04): the reference of the secret that holds the private key (OpenSSH or PEM text, RSA, ECDSA or Ed25519) ...</summary>
    public string? PrivateKeySecret { get; set; }

    /// <summary>... and, when the key is encrypted, the reference of its passphrase.</summary>
    public string? PassphraseSecret { get; set; }

    /// <summary>
    /// <c>integrated</c> (kinds <c>http</c> and <c>report-catalog</c>): the Kerberos account of the service that signs in with Negotiate, on Linux; without it,
    /// the identity the process runs as.
    /// Design: docs/kerberos.md#connections-that-sign-in-with-an-account
    /// </summary>
    [ConfigKey(Pattern = DbDataKit.Kerberos.KerberosAccountRequest.NamePatternText)]
    public string? KerberosAccount { get; set; }
}

/// <summary>
/// The <c>object_store:</c> section of a connection of kind <c>s3</c> or <c>azure-blob</c> (plan 27a IX06; <c>connection/2</c>, additive): the bucket (S3) or container (Azure), a folder prefix every path is under, and for S3 the region and the style of the address. The address of the service is the connection's <c>endpoint</c>.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "An object store (connection/2, kinds s3 and azure-blob).")]
public sealed class ObjectStoreSpec
{
    /// <summary>The S3 bucket or the Azure container.</summary>
    [ConfigKey(Required = true)]
    public string Bucket { get; set; } = "";

    /// <summary>A folder in the bucket every path is under (<c>incoming/</c>); none: the whole bucket.</summary>
    public string Prefix { get; set; } = "";

    /// <summary>s3: the region that signs the request (<c>us-east-1</c> by default; an S3-compatible server usually accepts the default).</summary>
    public string Region { get; set; } = "us-east-1";

    /// <summary>s3: the bucket is in the path (<c>https://host/bucket/key</c>, what S3-compatible servers expect) and not in the host name (<c>https://bucket.host/key</c>, what Amazon's own endpoints expect).</summary>
    public bool PathStyle { get; set; }
}

/// <summary>
/// The <c>report_catalog:</c> section of a connection of kind <c>report-catalog</c> (plan 32 RC01; <c>connection/2</c>, additive): which report server the connection's <c>endpoint</c> (the web portal, <c>https://reports.example.com/Reports</c>) is, and where its URL access is
/// when that is not the portal's address with <c>Reports</c> replaced by <c>ReportServer</c>.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "An external report server (connection/2, kind report-catalog).")]
public sealed class ReportCatalogSpec
{
    /// <summary><c>ssrs</c> (SQL Server Reporting Services) or <c>pbirs</c> (Power BI Report Server, which also holds Power BI reports).</summary>
    [ConfigKey(Required = true, Pattern = "ssrs|pbirs")]
    public string Provider { get; set; } = "ssrs";

    /// <summary>The name that prefixes the keys of the catalog's items (<c>ssrs:/Sales/Monthly</c>); the provider's name when left out. Letters, digits, dashes and underscores.</summary>
    [ConfigKey(Pattern = "[A-Za-z][A-Za-z0-9_-]{0,31}")]
    public string? Name { get; set; }

    /// <summary>The report server's URL-access address (<c>https://reports.example.com/ReportServer</c>) when it is not the portal's address with the last segment <c>Reports</c> replaced by <c>ReportServer</c>.</summary>
    public string? ReportServerAddress { get; set; }
}

/// <summary>
/// The <c>vault:</c> section of a connection of kind <c>openbao</c>, <c>hashicorp-vault</c> or <c>azure-key-vault</c> (<c>connection/2</c>, additive): a vault the suite reads
/// secrets from by <c>vault:&lt;connection&gt;/&lt;path&gt;#&lt;field&gt;</c> references. The vault's address is the connection's <c>endpoint</c>; how the suite signs in to it is <c>sign_in</c>.
/// Design: docs/vaults.md#a-vault-connection
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "A vault the suite reads secrets from (connection/2, kinds openbao, hashicorp-vault, azure-key-vault).")]
public sealed class VaultSpec
{
    /// <summary>The zone of an <c>openbao</c> connection: a node's suite certificate must be of the kind <c>vault</c> and name this zone, or the service does not connect.</summary>
    [ConfigKey(Pattern = "[A-Za-z0-9][A-Za-z0-9_.-]{0,63}")]
    public string? Zone { get; set; }

    /// <summary>The key-value engine (version 2) the paths are in (OpenBao and HashiCorp Vault); <c>secret</c> when left out. Azure Key Vault has none.</summary>
    [ConfigKey(Pattern = "[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*")]
    public string? Mount { get; set; }

    /// <summary>The namespace the paths and the sign-in are in (OpenBao and HashiCorp Vault Enterprise); none when left out.</summary>
    [ConfigKey(Pattern = "[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*")]
    public string? Namespace { get; set; }

    /// <summary>Where the sign-in method is mounted (OpenBao and HashiCorp Vault): <c>cert</c> when left out.</summary>
    [ConfigKey(Pattern = "[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*")]
    public string? AuthMount { get; set; }

    /// <summary>The role of the certificate sign-in (<c>client_certificate</c>); left out, the vault picks the role the certificate matches.</summary>
    [ConfigKey(Pattern = "[A-Za-z0-9_.-]+")]
    public string? Role { get; set; }

    /// <summary>How long a value read is kept in the reading part's memory: <c>90s</c>, <c>5m</c> (the default), <c>2h</c>, at most <c>24h</c>; <c>off</c> reads the vault every time. Never on disk.</summary>
    [ConfigKey(Pattern = "off|[1-9][0-9]{0,5}(s|m|h)")]
    public string Cache { get; set; } = "5m";

    /// <summary>The default key-value engine.</summary>
    public const string DefaultMount = "secret";

    /// <summary>The key-value engine of the connection (<see cref="Mount"/>, or <see cref="DefaultMount"/>).</summary>
    [ConfigIgnore]
    public string MountName => Mount ?? DefaultMount;
}

/// <summary>
/// The <c>odbc_proxy:</c> section of a database connection of engine <c>odbc</c> (<c>connection/2</c>, additive): the connection is reached through the ODBC proxy a Windows machine runs, named by the name the console lists it under,
/// and the source on it. The connection keeps its engine, so its dialect and its connection API are those of any ODBC database; it is read-only, since the proxy never writes, and it has no address, connection string or login of its own:
/// the proxy holds the source's login. The caller takes the proxy's address from the console's list of joined proxies, takes only that proxy's suite certificate, and the console's policy says which groups may read the source.
/// Design: docs/odbc-proxy.md#reading-through-the-proxy
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "The ODBC proxy an odbc connection is reached through (connection/2).")]
public sealed class OdbcProxySpec
{
    /// <summary>The joined proxy: the name the console lists it under (<c>winsrv01</c>, <c>winsrv01-x32</c> for the 32-bit program), or its instance id.</summary>
    [ConfigKey(Required = true, Pattern = "[A-Za-z0-9][A-Za-z0-9._-]{0,99}")]
    public string Proxy { get; set; } = "";

    /// <summary>The name of the source on the proxy (its screen in the console lists them).</summary>
    [ConfigKey(Required = true, Pattern = "[A-Za-z0-9][A-Za-z0-9_.-]{0,63}")]
    public string Source { get; set; } = "";

    /// <summary>The proxy's address that this section had before it named a joined proxy; a file that still has it is refused, naming the file and the key.</summary>
    public string? Address { get; set; }

    /// <summary>The proxy's group that this section had before it named a joined proxy; a file that still has it is refused, naming the file and the key.</summary>
    public string? Group { get; set; }

    /// <summary>The pin of the proxy's certificate that this section had before the proxy was known by its suite certificate; a file that still has it is refused, naming the file and the key.</summary>
    public string? Certificate { get; set; }
}

/// <summary>
/// The <c>file_server:</c> section of a connection of kind <c>sftp</c>, <c>scp</c>, <c>ftps</c> or <c>smb</c> (plan 27a IX04; <c>connection/2</c>, additive): the server, the folder every path is relative to, and what the server is <b>pinned</b> to. An SSH server is known by the fingerprint of its host key
/// (<see cref="HostKeys"/>, <c>SHA256:...</c> as <c>ssh-keygen -lf</c> prints it); a changed key is refused naming it. An FTPS server is trusted by the machine's roots, by <c>tls.ca_file</c> or by <see cref="CertificateSha256"/>, the SHA-256 of its certificate.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "A file server (connection/2, kinds sftp, scp, ftps, smb).")]
public sealed class FileServerSpec
{
    [ConfigKey(Required = true)]
    public string Host { get; set; } = "";

    /// <summary>Default: 22 for sftp and scp, 21 for explicit FTPS and 990 for implicit.</summary>
    [ConfigKey(Min = 1, Max = 65535)]
    public int? Port { get; set; }

    /// <summary>The folder every path of a call is under (<c>/</c> by default, or <c>/upload</c>). A path that leaves it is refused.</summary>
    public string Root { get; set; } = "/";

    /// <summary>sftp, scp: the pinned host keys as <c>SHA256:&lt;base64&gt;</c>. Required unless <c>tls.verify: false</c> says on purpose that any key is taken.</summary>
    public List<string> HostKeys { get; set; } = [];

    /// <summary>ftps: the SHA-256 of the server's certificate (64 hex digits) the connection is pinned to, besides or instead of a chain the machine trusts.</summary>
    public List<string> CertificateSha256 { get; set; } = [];

    /// <summary>smb (plan 27a IX05): the share on the server, such as <c>data</c> (the address is <c>\\host\share</c>; <see cref="Root"/> is the folder in it).</summary>
    public string? Share { get; set; }

    /// <summary>ftps: <c>explicit</c> (AUTH TLS on the usual port, the default) or <c>implicit</c> (TLS from the first byte, usually port 990).</summary>
    [ConfigKey(Pattern = "explicit|implicit")]
    public string FtpsMode { get; set; } = "explicit";
}

/// <summary>
/// The <c>webhook:</c> section of a connection of kind <c>http</c> that a delivery channel sends through (plan 22a GP09 and the GP18 fold; <c>connection/2</c>, additive): which message the receiver takes (<c>slack</c> Block Kit, <c>teams</c> Adaptive Card, <c>signed</c> a JSON document
/// signed with <c>sign_in.method: signed_webhook</c>), and the private addresses it may reach. The address of a webhook carries a token, so the secret parts are <c>{placeholders}</c> of the <c>endpoint</c> template bound in <see cref="ConnectionDefinition.EndpointSecrets"/>.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "A webhook a delivery channel sends through (connection/2, kind http).")]
public sealed class WebhookSpec
{
    [ConfigKey(Required = true, Pattern = "slack|teams|signed")]
    public string Format { get; set; } = "";

    /// <summary>Hosts, addresses or CIDR ranges (<c>10.1.0.0/16</c>) that may be private (loopback, 10/8, 192.168/16, ...); an address in a private range that is not listed is refused. A plain <c>http</c> address is used only for a listed host.</summary>
    public List<string> AllowPrivate { get; set; } = [];

    [ConfigKey(Min = 1, Max = 100000)]
    public int? LimitPerMinute { get; set; }

    [ConfigKey(Min = 1, Max = 600)]
    public int TimeoutSeconds { get; set; } = 20;
}

/// <summary>
/// The <c>smtp:</c> section of a connection of kind <c>smtp</c> (plan 22a GP08 and the GP18 fold; <c>connection/2</c>, additive): the mail server, how the connection is protected, the sender address. The login is <c>sign_in</c> (<c>basic</c>, the password a reference).
/// <c>tls: none</c> is refused unless the host is this machine (<c>localhost</c>, <c>127.x</c>, <c>::1</c>) or <see cref="AllowPlainText"/> says so on purpose.
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "A mail server a delivery channel sends through (connection/2, kind smtp).")]
public sealed class SmtpSpec
{
    [ConfigKey(Required = true)]
    public string Host { get; set; } = "";

    /// <summary>Default: 587 for starttls, 465 for implicit, 25 for none.</summary>
    [ConfigKey(Min = 1, Max = 65535)]
    public int? Port { get; set; }

    /// <summary>The port a mail server is reached on when the connection names none, for a value of <c>tls</c>.</summary>
    public static int DefaultPort(string tls) => tls switch { "implicit" => 465, "none" => 25, _ => 587 };

    [ConfigKey(Pattern = "starttls|implicit|none")]
    public string Tls { get; set; } = "starttls";

    /// <summary>The sender address: <c>ana@example.com</c> or <c>Name &lt;ana@example.com&gt;</c>.</summary>
    [ConfigKey(Required = true)]
    public string Sender { get; set; } = "";

    /// <summary>A certificate file (PEM or DER) the server's chain is checked against instead of the machine's roots. The name is checked either way.</summary>
    public string? TrustedCertificate { get; set; }

    public string? Helo { get; set; }

    [ConfigKey(Min = 1, Max = 100000)]
    public int? LimitPerMinute { get; set; }

    [ConfigKey(Min = 1, Max = 600)]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Allows <c>tls: none</c> for a host that is not this machine (a relay on a private network): said on purpose, never the default.</summary>
    public bool AllowPlainText { get; set; }
}

/// <summary>One model of a provider: its id as the provider names it, its window and largest answer, its price per million tokens (null: not priced, as a local model).</summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase)]
public sealed class ModelSpec
{
    [ConfigKey(Required = true)]
    public string Id { get; set; } = "";
    [ConfigKey(Min = 1000, Max = 10000000)]
    public int? Window { get; set; }
    [ConfigKey(Min = 16, Max = 1000000)]
    public int? MaxOutput { get; set; }
    public PriceSpec? Price { get; set; }
}

[ConfigSchema(Naming = KeyNaming.SnakeCase)]
public sealed class PriceSpec
{
    [ConfigKey(Required = true, Min = 0)]
    public decimal Input { get; set; }
    [ConfigKey(Required = true, Min = 0)]
    public decimal Output { get; set; }
}

/// <summary>
/// The <c>model_provider:</c> section of a connection of kind <c>model-provider</c> (plan 27a AG05): which wire it speaks, cloud or local, what it is for and the models it allows. Its key is <c>sign_in.key_secret</c>.
/// The provider <c>external</c> makes an <b>external model connection</b>: the model runs outside the product, in an outside agent that connects through an MCP client registered through this connection, so the
/// connection has no endpoint, no key and no models, only its <see cref="Locality"/>, which the agent data rules match on. Design: docs/agent-tools.md#mcp-clients
/// The provider <c>builtin</c> is a model the product runs in its own process from files it keeps (the built-in embedding models): no endpoint, no key, local, for embeddings only. A server that holds the files offers it as the connection
/// named <c>builtin</c> without a file, so a slot binds <c>builtin/all-minilm-l6-v2</c> the way it binds a model of any other provider. Design: docs/knowledge.md#the-gateways-knowledge-module
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "A model provider (connection kind model-provider).")]
public sealed class ModelProviderSpec
{
    /// <summary>The provider whose model runs outside the product: an outside agent's, through an MCP client.</summary>
    public const string External = "external";

    /// <summary>The provider whose model runs in the product's own process, from files the product keeps; also the name of the connection a server that holds those files offers without a file.</summary>
    public const string BuiltIn = "builtin";

    /// <summary>anthropic | openai | foundry | ollama | openai-compatible | external | builtin.</summary>
    [ConfigKey(Required = true, Pattern = "anthropic|openai|foundry|ollama|openai-compatible|external|builtin")]
    public string Provider { get; set; } = "";

    /// <summary>cloud | local; required for openai-compatible and external, otherwise cloud (local for ollama and builtin).</summary>
    [ConfigKey(Pattern = "cloud|local")]
    public string? Locality { get; set; }

    /// <summary>chat | embeddings.</summary>
    [ConfigKey(Pattern = "chat|embeddings")]
    public string Purpose { get; set; } = "chat";

    /// <summary>bearer | api-key | none; the provider's usual one when left out.</summary>
    [ConfigKey(Pattern = "bearer|api-key|none")]
    public string? AuthStyle { get; set; }

    public List<ModelSpec> Models { get; set; } = [];

    /// <summary>Where a provider is when no endpoint is written (a Foundry deployment and a compatible server have no default).</summary>
    public static string? DefaultEndpoint(string provider) => provider switch
    {
        "anthropic" => "https://api.anthropic.com",
        "openai" => "https://api.openai.com/v1",
        "ollama" => "http://localhost:11434/v1",
        _ => null,
    };
}

/// <summary>The kinds of a connection (plan 27a IX01): a database (the default), an HTTP API, a model provider, a mail server.</summary>
public static class ConnectionKinds
{
    public const string Database = "database";
    public const string Http = "http";
    public const string ModelProvider = "model-provider";

    /// <summary>A mail server a delivery channel sends through (plan 22a GP08, folded into connections by GP18).</summary>
    public const string Smtp = "smtp";

    /// <summary>A server that keeps files and is reached over SSH (plan 27a IX04): SFTP lists, reads and writes; SCP reads and writes (it cannot list).</summary>
    public const string Sftp = "sftp";
    public const string Scp = "scp";

    /// <summary>A file server reached over FTP with TLS (plan 27a IX04).</summary>
    public const string Ftps = "ftps";

    /// <summary>A Windows file share (SMB, plan 27a IX05), signed in to with the Windows identity of the process (Kerberos). It works on a Windows host only.</summary>
    public const string Smb = "smb";

    /// <summary>Amazon S3 and the servers that speak its API (MinIO, Ceph, ...); plan 27a IX06, decision SD13.</summary>
    public const string S3 = "s3";

    /// <summary>Azure Blob Storage; plan 27a IX06, decision SD13.</summary>
    public const string AzureBlob = "azure-blob";

    /// <summary>An external report server (SSRS, Power BI Report Server) whose reports the report catalog lists (plan 32 RC01): an <c>endpoint</c> (the portal), a <c>report_catalog</c> section and a sign-in.</summary>
    public const string ReportCatalog = "report-catalog";

    /// <summary>An OpenBao server or cluster the suite reads secrets from (<c>vault:</c> references); every install runs one.</summary>
    public const string OpenBao = DbDataKit.Secrets.VaultKinds.OpenBao;

    /// <summary>A HashiCorp Vault server: the same API as <see cref="OpenBao"/>, kept by the customer.</summary>
    public const string HashiCorpVault = DbDataKit.Secrets.VaultKinds.HashiCorpVault;

    /// <summary>An Azure Key Vault the suite reads secrets from.</summary>
    public const string AzureKeyVault = DbDataKit.Secrets.VaultKinds.AzureKeyVault;

    public static readonly string[] All = [Database, Http, ModelProvider, Smtp, Sftp, Scp, Ftps, Smb, S3, AzureBlob, ReportCatalog, OpenBao, HashiCorpVault, AzureKeyVault];

    /// <summary>The kinds that are a vault (<see cref="ConnectionKindGroup.Vault"/>): an <c>endpoint</c>, a <c>vault</c> section and a sign-in.</summary>
    public static bool IsVault(string? kind) => kind is OpenBao or HashiCorpVault or AzureKeyVault;

    /// <summary>The vault kinds that speak OpenBao's API (OpenBao and HashiCorp Vault).</summary>
    public static bool SpeaksOpenBao(string? kind) => kind is OpenBao or HashiCorpVault;

    /// <summary>The kinds that are a file store (<see cref="ConnectionKindGroup.FileStore"/>): they have a <c>file_server</c> section and no <c>endpoint</c>.</summary>
    public static bool IsFileServer(string? kind) => kind is Sftp or Scp or Ftps or Smb;

    /// <summary>The kinds that are an object store (<c>s3</c>, <c>azure-blob</c>): an <c>endpoint</c> and an <c>object_store</c> section.</summary>
    public static bool IsObjectStore(string? kind) => kind is S3 or AzureBlob;

    /// <summary>Every kind that keeps files (<see cref="ConnectionKindGroup.FileStore"/>).</summary>
    public static bool IsFileStore(string? kind) => IsFileServer(kind) || IsObjectStore(kind);

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);
}

/// <summary>
/// The shared connection definition, schema <c>connection/2</c> (and <c>connection/1</c>, which is read as before). Load it with <see cref="ConnectionDefinitionLoader"/>, which also enforces the rules a binder cannot.
/// Format 2 adds the optional sections <c>cache</c>, <c>checks</c> (plan 24a D5 and UC03) and <c>grants</c> (plan 22a GP03); a file that says <c>connection/1</c> and has either is refused naming the file and line.
/// </summary>
[ConfigSchema("connection", Naming = KeyNaming.SnakeCase, VersionKey = "schema", Version = 2, Description = "A database connection (connection/2; connection/1 is read as well).")]
public sealed class ConnectionDefinition
{
    /// <summary>The format every program reads and writes by default: files are written as <c>connection/1</c> until they use a section of the next format.</summary>
    public const string SchemaId = "connection/1";

    /// <summary>The next format: <see cref="SchemaId"/> plus the optional sections <c>cache</c> and <c>checks</c>.</summary>
    public const string SchemaIdV2 = "connection/2";

    /// <summary>The newest format this reads.</summary>
    public const int CurrentVersion = 2;

    /// <summary>The id a save or a publish writes (plan 33 6d, rules 3 and 5): <c>connection/</c> and <see cref="CurrentVersion"/>.</summary>
    public static string CurrentSchemaId => "connection/" + CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The format the file was read in (1 or 2); set by the loader. Its sections <c>cache</c> and <c>checks</c> need 2.</summary>
    [ConfigIgnore]
    public int SchemaVersion { get; set; } = CurrentVersion;

    [ConfigKey(Required = true, Pattern = "[A-Za-z][A-Za-z0-9_.-]{0,63}")]
    public string Name { get; set; } = "";
    /// <summary>
    /// What the connection is (format 2, plan 27a IX01): <c>database</c> (also when the key is left out), <c>http</c>, <c>model-provider</c> or <c>smtp</c>. Only the loader's <c>outsideKinds</c> option lets a program read the last two; a program that keeps database connections refuses
    /// such a file naming it. A format-1 file cannot say it.
    /// </summary>
    public string? Kind { get; set; }

    /// <summary>The kind, with <c>database</c> for a file that does not say.</summary>
    [ConfigIgnore]
    public string KindName => Kind ?? ConnectionKinds.Database;

    /// <summary>True for a kind that is not a database (<c>http</c>, <c>model-provider</c>, <c>smtp</c>).</summary>
    [ConfigIgnore]
    public bool IsOutside => KindName != ConnectionKinds.Database;

    /// <summary>The address of an outside system, as a template (<see cref="EndpointTemplate"/>): an http or https address with no user name or password and no secret in plain sight; the secret parts are <c>{placeholders}</c> bound in <see cref="EndpointSecrets"/>. Or wholly a secret reference (<c>secret:...</c>), for a service nothing classifies, shown as "address hidden".</summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// The secret parts of <see cref="Endpoint"/> as <c>{placeholder}</c> names bound to secret references (<c>token: secret:...</c>): a webhook's address carries a token, so the file keeps the visible template and the secrets stay in the store (see <see cref="EndpointTemplate"/>).
    /// Every placeholder is bound and every binding used.
    /// </summary>
    public Dictionary<string, string> EndpointSecrets { get; set; } = [];

    /// <summary>The webhook section (kind <c>http</c> that a delivery channel sends through); null: an ordinary API connection.</summary>
    public WebhookSpec? Webhook { get; set; }

    /// <summary>The mail server (kind <c>smtp</c>).</summary>
    public SmtpSpec? Smtp { get; set; }

    /// <summary>The file server (kinds <c>sftp</c>, <c>scp</c>, <c>ftps</c>, <c>smb</c>; plan 27a IX04, IX05).</summary>
    public FileServerSpec? FileServer { get; set; }

    /// <summary>The bucket or container (kinds <c>s3</c> and <c>azure-blob</c>; plan 27a IX06).</summary>
    public ObjectStoreSpec? ObjectStore { get; set; }

    /// <summary>The report server (kind <c>report-catalog</c>; plan 32 RC01).</summary>
    public ReportCatalogSpec? ReportCatalog { get; set; }

    /// <summary>The vault (kinds <c>openbao</c>, <c>hashicorp-vault</c>, <c>azure-key-vault</c>).</summary>
    public VaultSpec? Vault { get; set; }

    /// <summary>Set: the connection is reached through an ODBC proxy (<c>docs/odbc-proxy.md</c>), on a Windows machine, and not by this program's own ODBC drivers. A database connection of engine <c>odbc</c> that is read-only; it has no address, connection string or login of its own.</summary>
    public OdbcProxySpec? OdbcProxy { get; set; }

    /// <summary>How an outside kind signs in; null: it does not.</summary>
    public SignInSpec? SignIn { get; set; }

    /// <summary>The hosts a connection of kind <c>http</c> may reach besides its endpoint's, and the hosts its sign-in also goes to; null: the endpoint's host alone.</summary>
    public HttpHostsSpec? Hosts { get; set; }

    /// <summary>An address beneath the endpoint that <b>Test</b> calls (a health or a cheap read), such as <c>/v1/ping</c>; none: the endpoint itself. A relative path, with no query: a key is never part of it.</summary>
    public string? TestPath { get; set; }

    /// <summary>The model provider section (kind <c>model-provider</c>).</summary>
    public ModelProviderSpec? ModelProvider { get; set; }

    /// <summary>sqlserver | postgres | mysql | oracle | duckdb | odbc | flightsql | jdbc | descriptor id. Required for a database; an outside kind has none.</summary>
    [ConfigKey]
    public string Engine { get; set; } = "";
    /// <summary>Optional dialect id override (Plan 05).</summary>
    public string? Dialect { get; set; }
    /// <summary>The id of the paired server client that created this connection (a client publishing it); empty for one made by hand. The server that keeps the file checks it on every change by a client (<c>OwnerScope</c>).</summary>
    public string? ManagedBy { get; set; }
    public AccessMode Access { get; set; } = AccessMode.Readwrite;
    public AddressSpec? Address { get; set; }
    /// <summary>A connection string without credentials. Plaintext credentials are refused.</summary>
    public string? ConnectionString { get; set; }
    /// <summary>Reference to a secret holding the whole connection string (Build style).</summary>
    public string? ConnectionStringSecret { get; set; }
    public LoginSpec? Auth { get; set; }
    public LoginSpec? ReadLogin { get; set; }
    public LoginSpec? WriteLogin { get; set; }
    public TlsSpec Tls { get; set; } = new();
    public TimeoutSpec Timeouts { get; set; } = new();
    /// <summary>Extra connection-string properties. Credential, host and identity keys are refused (see <see cref="CredentialPolicy"/>).</summary>
    public Dictionary<string, string> Properties { get; set; } = [];
    public ExtensionBag Extensions { get; set; } = new();

    /// <summary>The cache setting of a serving data source (format 2); null: the cache is off.</summary>
    public CacheSpec? Cache { get; set; }

    /// <summary>Who may read a serving data source (format 2, plan 22a GP03): home groups, or everyone. Null: no home user may use it. Travels with the published definition; a republish replaces it.</summary>
    public GrantsSpec? Grants { get; set; }

    /// <summary>
    /// The checks of this data source (format 2) as the binder sees them: a list of mappings. <c>ConnectionDefinitionLoader</c> reads them strictly as <c>check/1</c> entries (<see cref="CheckDefinitions"/>); null when the file has none.
    /// </summary>
    public List<ExtensionBag>? Checks { get; set; }

    /// <summary>The <c>check/1</c> entries of <see cref="Checks"/>, read and validated by the loader (23a FQ01): each names the table it is about in <c>dataset</c>. Null when the file has none or when it was not made by the loader.</summary>
    [ConfigIgnore]
    public IReadOnlyList<DbDataKit.Quality.CheckDefinition>? CheckDefinitions { get; set; }

    /// <summary>The login spec for <paramref name="role"/>. Read never returns the write login.</summary>
    public LoginSpec? LoginFor(LoginRole role) => role switch
    {
        LoginRole.Read => ReadLogin ?? Auth,
        LoginRole.Write => WriteLogin ?? Auth,
        _ => Auth,
    };
}
