using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Secrets;

namespace DbDataKit.Connections.Http;

/// <summary>What a caller can give: a handler to send through instead of the platform's (a test's recorded answers), and a clock (a test's, to move past a token's expiry).</summary>
public sealed record HttpConnectionOptions(HttpMessageHandler? InnerHandler = null, TimeProvider? Time = null, IRefreshTokenStore? RefreshTokens = null, Action<string, string>? ConsentLost = null, Action<string>? TokenRefreshed = null)
{
    /// <summary>Whether a connection whose <c>hosts.extra</c> holds <c>*</c> (an open connection) may be opened here; false by default, and the caller passes what its administrator set.</summary>
    public bool AllowAnyHost { get; init; }

    /// <summary>The setting that allows open connections where this caller runs, named in the refusal (<c>connections.allow_any_host: true in the Runner's server.yaml</c>); null: the refusal names no setting.</summary>
    public string? AnyHostSetting { get; init; }

    /// <summary>A certificate the caller holds itself, offered for <c>client_certificate</c> in place of one the connection names (a service's own suite certificate); null: the connection's.</summary>
    public X509Certificate2? ClientCertificate { get; init; }

    /// <summary>
    /// What is presented in place of <see cref="ClientCertificate"/> alone: that certificate with the certificates sent after it, for a server that trusts only
    /// the root it was issued under (a service's suite certificate with its issuing certificate, at OpenBao's certificate sign-in); null: the certificate alone.
    /// It is offered to every host the connection reaches, so it is for a connection with one host, such as a vault's.
    /// </summary>
    public SslStreamCertificateContext? ClientCertificateContext { get; init; }

    /// <summary>The caller's own check of the server's certificate, in place of the platform's and the connection's <c>tls</c> rules (a trusted suite peer checks a node's suite certificate); null: those rules.</summary>
    public Func<X509Certificate2, X509Chain?, SslPolicyErrors, bool>? ServerCertificate { get; init; }

    /// <summary>
    /// A handler the caller's requests pass through first, above the connection's redirects, host lists and sign-in: it sees each request as the caller sent it, before it is signed in, and the answer the caller
    /// gets after every redirect was followed (a Runner records a run's exchanges this way). The connection sets its inner handler; null: none.
    /// </summary>
    public DelegatingHandler? Observer { get; init; }
}

/// <summary>An <see cref="HttpClient"/> of a connection of kind <c>http</c>: its base address is the endpoint, every request signs in as the connection says, and the client's timeouts are the connection's.</summary>
public sealed class HttpConnectionClient : IDisposable
{
    private readonly ITokenSource? _tokens;

    private readonly bool _ownsCertificate;

    internal HttpConnectionClient(HttpClient client, ITokenSource? tokens, X509Certificate2? certificate, IReadOnlyList<string>? secrets = null, HttpHostList? hosts = null, bool ownsCertificate = true)
    {
        Client = client;
        Hosts = hosts;
        _tokens = tokens;
        Certificate = certificate;
        _ownsCertificate = ownsCertificate;
        // the composed address and its secret parts are secrets of the process: every redaction of it hides them, the host's log included
        foreach (var secret in secrets ?? []) Redactor.Process.Register(secret);
    }

    /// <summary>
    /// The text with the composed address and each secret part of it (plain and escaped) replaced by <c>***</c>, by the process's redactor. An <see cref="HttpClient"/> failure can carry the request address; a caller that shows or logs the words of one passes them through here first
    /// (the Test result and the failure classes never carry them at all).
    /// </summary>
    public string Redact(string? text) => string.IsNullOrEmpty(text) ? "" : Redactor.Process.Redact(text);

    public HttpClient Client { get; }

    /// <summary>The hosts the client may reach and sign in to (an API connection of kind <c>http</c>); null: every request goes where it is sent, signed in (a webhook, a report server).</summary>
    public HttpHostList? Hosts { get; }

    /// <summary>How many times the token address of OAuth 2 was called by this client; 0 for another sign-in.</summary>
    public int TokenRequests => _tokens?.Fetches ?? 0;

    internal X509Certificate2? Certificate { get; }

    public void Dispose()
    {
        Client.Dispose();
        (_tokens as IDisposable)?.Dispose();
        // a certificate the caller gave stays the caller's: a service's suite certificate outlives each client made with it
        if (_ownsCertificate) Certificate?.Dispose();
    }
}

/// <summary>
/// Makes the client of a connection of kind <c>http</c> (plan 27a IX02). Sign-in is one of: nothing, an API key (in a header or the query), basic, OAuth 2 client credentials (the token cached and refreshed once when it expires or the system refuses it), or a client certificate
/// (a PKCS#12 file or a secret that holds it as Base64). TLS is verified unless the connection opts out, and then only for that connection; <c>tls.ca_file</c> trusts that authority's certificates for this connection alone. The secrets are references, read when a request is sent.
/// </summary>
public static class HttpConnections
{
    /// <summary>The invoker that reaches the token and revoke addresses of a connection the way its requests are reached (its TLS rules, a test's handler): the console uses it for the consent flow.</summary>
    public static HttpMessageInvoker TokenInvoker(ConnectionDefinition definition, HttpConnectionOptions? options = null) =>
        new(options?.InnerHandler ?? Sockets(definition, null), disposeHandler: options?.InnerHandler is null);

    public static HttpConnectionClient Create(ConnectionDefinition definition, ISecretResolver secrets, HttpConnectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.KindName is not (ConnectionKinds.Http or ConnectionKinds.ReportCatalog) || definition.Endpoint is null)
            throw new ArgumentException("The connection is not of kind http (or report-catalog) with an endpoint.", nameof(definition));
        options ??= new();
        var spec = definition.SignIn ?? new SignInSpec();
        var time = options.Time ?? TimeProvider.System;

        var (composed, parts) = ComposeEndpoint(definition, secrets);
        // an API's address is a base for relative paths (a trailing slash); a webhook's is the whole address, which a slash would change
        var endpoint = composed.EndsWith('/') || composed.Contains('?', StringComparison.Ordinal) || definition.Webhook is not null ? composed : composed + "/";
        var baseAddress = new Uri(endpoint);
        // an API connection reaches the hosts its file lists and signs in to the marked ones only; a webhook and a report server keep their one address
        var hosts = definition.KindName == ConnectionKinds.Http && definition.Webhook is null ? new HttpHostList(baseAddress, definition.Hosts) : null;
        X509Certificate2? certificate = null;
        HttpMessageHandler inner;
        if (options.InnerHandler is { } given) inner = given;
        else
        {
            if (spec.Method == "client_certificate") certificate = options.ClientCertificate ?? LoadCertificate(spec, secrets);
            inner = Sockets(definition, certificate, WindowsCredentials(definition, composed, spec, secrets), hosts, options.ServerCertificate, options.ClientCertificateContext);
        }

        ITokenSource? tokens = spec.Method switch
        {
            "oauth2_client_credentials" => new OAuthTokenSource(spec, secrets, new HttpMessageInvoker(inner, disposeHandler: false), time),
            "oauth2_authorization_code" => new AuthorizationCodeTokenSource(definition.Name, spec, secrets, new HttpMessageInvoker(inner, disposeHandler: false), time, options.RefreshTokens, options.ConsentLost, options.TokenRefreshed),
            _ => null,
        };
        HttpMessageHandler handler = new SignInHandler(spec, secrets, tokens, inner, time, hosts is null ? null : hosts.SignsIn);
        if (hosts is not null) handler = new HostListHandler(hosts, handler, definition.Name);
        // an API's redirects are followed here, each hop checked against the lists and signed in only where they say
        if (hosts is not null) handler = new RedirectHandler(hosts, handler);
        if (options.Observer is { } observer)
        {
            observer.InnerHandler = handler;
            handler = observer;
        }

        var client = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(definition.Timeouts.CommandS) };
        return new HttpConnectionClient(client, tokens, certificate, [composed, .. parts], hosts, ownsCertificate: options.ClientCertificate is null);
    }

    /// <summary>The address of a connection with its placeholders filled from the secrets (or the whole address when it is a secret), and the secret values used: the address is secret, and exists only in the call.</summary>
    internal static (string Address, IReadOnlyList<string> Parts) ComposeEndpoint(ConnectionDefinition definition, ISecretResolver secrets)
    {
        var endpoint = definition.Endpoint!;
        if (EndpointTemplate.IsHidden(endpoint))
        {
            var whole = SecretText.ReadAsync(secrets, endpoint, default).GetAwaiter().GetResult().Trim();
            return (whole, [whole]);
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in EndpointTemplate.Names(endpoint))
            values[name] = definition.EndpointSecrets.TryGetValue(name, out var reference) ? SecretText.ReadAsync(secrets, reference, default).GetAwaiter().GetResult().Trim() : throw new ArgumentException($"The placeholder {{{name}}} of the endpoint is not bound.", nameof(definition));
        return (EndpointTemplate.Compose(endpoint, n => values[n]), [.. values.Values]);
    }

    /// <summary>
    /// The Windows sign-in of a connection of kind <c>report-catalog</c> or <c>http</c>: <c>windows</c> is the user and the password the secret holds (<c>DOMAIN\user</c> or <c>user@domain</c>), <c>integrated</c> is the service's Kerberos account
    /// (<c>kerberos_account</c>, Negotiate only) or the identity the process runs as (nothing in the file).
    /// The credential is offered for NTLM and Negotiate <b>only</b>, never for Basic, so a server that asks for Basic is not given the password in clear text. Null for every other sign-in.
    /// </summary>
    internal static ICredentials? WindowsCredentials(ConnectionDefinition definition, string composedEndpoint, SignInSpec spec, ISecretResolver secrets)
    {
        if (spec.Method is not ("windows" or "integrated")) return null;
        NetworkCredential credential;
        // a Kerberos account: the process signs in to the domain as it, and the server is offered Negotiate (Kerberos) only
        var schemes = spec.KerberosAccount is null ? new[] { "Negotiate", "NTLM" } : ["Negotiate"];
        if (spec.KerberosAccount is { } account) DbDataKit.Kerberos.KerberosProcessAccount.Current.Use(account, $"The connection '{definition.Name}'");
        if (spec.Method == "integrated") credential = CredentialCache.DefaultNetworkCredentials;
        else
        {
            var password = SecretText.ReadAsync(secrets, spec.PasswordSecret!, default).GetAwaiter().GetResult();
            var user = spec.User!;
            var slash = user.IndexOf('\\', StringComparison.Ordinal);
            credential = slash > 0 ? new NetworkCredential(user[(slash + 1)..], password, user[..slash]) : new NetworkCredential(user, password);
        }

        var cache = new CredentialCache();
        // the prefix is the address the credential may be sent to: the host and port of the portal (the report server's address is on the same host in the usual setup, and a different one is added)
        foreach (var address in WindowsPrefixes(definition, composedEndpoint))
            foreach (var scheme in schemes)
                cache.Add(address, scheme, credential);
        return cache;
    }

    private static IEnumerable<Uri> WindowsPrefixes(ConnectionDefinition d, string composed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in new[] { composed, d.ReportCatalog?.ReportServerAddress })
            if (text is not null && Uri.TryCreate(text, UriKind.Absolute, out var uri) && seen.Add(uri.GetLeftPart(UriPartial.Authority) + "/"))
                yield return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
    }

    private static SocketsHttpHandler Sockets(ConnectionDefinition d, X509Certificate2? certificate, ICredentials? credentials = null, HttpHostList? hosts = null, Func<X509Certificate2, X509Chain?, SslPolicyErrors, bool>? serverCheck = null,
        SslStreamCertificateContext? context = null)
    {
        var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(d.Timeouts.ConnectS), PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };
        if (certificate is not null && context is not null) handler.SslOptions.ClientCertificateContext = context;
        else if (certificate is not null && hosts is not null)
            // the client certificate is a sign-in too: it is offered only to a host that gets the sign-in
            handler.SslOptions.LocalCertificateSelectionCallback = (_, targetHost, _, _, _) => hosts.SignsInHost(targetHost) ? certificate : null!;
        else if (certificate is not null) handler.SslOptions.ClientCertificates = [certificate];
        if (credentials is not null) handler.Credentials = credentials;
        if (serverCheck is not null) handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) => cert is not null && serverCheck(new X509Certificate2(cert), chain, errors);
        #pragma warning disable CA5359 // verify: false or trust_server_certificate is the connection author's own choice, for a host whose certificate is not trusted here
        else if (!d.Tls.EffectiveVerify) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        #pragma warning restore CA5359
        else if (d.Tls.CaFile is { Length: > 0 } caFile)
        {
            var roots = new X509Certificate2Collection();
            roots.ImportFromPemFile(caFile);
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            {
                if (cert is null) return false;
                if (errors == SslPolicyErrors.None) return true;
                if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0) return false;
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.AddRange(roots);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(new X509Certificate2(cert));
            };
        }
        return handler;
    }

    private static X509Certificate2 LoadCertificate(SignInSpec spec, ISecretResolver secrets)
    {
        try
        {
            var password = spec.CertificatePasswordSecret is null ? null : SecretText.ReadAsync(secrets, spec.CertificatePasswordSecret, default).GetAwaiter().GetResult();
            if (spec.CertificateFile is { } file) return X509CertificateLoader.LoadPkcs12FromFile(file, password);
            var base64 = SecretText.ReadAsync(secrets, spec.CertificateSecret!, default).GetAwaiter().GetResult();
            return X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(base64.Trim()), password);
        }
        catch (SecretNotSetException) { throw; }
        // the message people see is the kind; the loader's own message (it can hold a path or part of the file) stays in the inner exception
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or FormatException or UnauthorizedAccessException)
        {
            throw new ConnectionFailureException(new ConnectionFailure(ConnectionFailureKind.Tls, "client-certificate", HttpFailures.Engine), e);
        }
    }
}

/// <summary>
/// Refuses a request whose address is not one the connection may reach (<see cref="HttpHostList"/>) before anything is sent: a request a caller makes, a paging link the API gave and the retry of either. The failure is a permanent
/// <see cref="ConnectionFailureKind.Permission"/> with the code <c>address-outside-connection</c> (no entry covers the address), <c>host-denied</c>, <c>host-scheme</c> or <c>path-outside-connection</c>.
/// Its message names the connection and the refused host, never a path or a query, and not the endpoint's host, which can be a secret.
/// </summary>
public sealed class HostListHandler(HttpHostList hosts, HttpMessageHandler inner, string connection = "http") : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { IsAbsoluteUri: true } address && Code(hosts.Check(address)) is { } code)
            throw Refused(code, connection, address, hosts.EndpointHost);
        return base.SendAsync(request, cancellationToken);
    }

    /// <summary>The refusal of a request of <paramref name="connection"/> to <paramref name="address"/> for the reason <paramref name="code"/>: nothing was sent.</summary>
    public static ConnectionFailureException Refused(string code, string connection, Uri address, string? endpointHost)
    {
        var host = endpointHost is not null && HttpHostList.Normal(address.Host) == HttpHostList.Normal(endpointHost) || address.Host.Length == 0
            ? "its own host" : $"the host '{Redactor.Process.Redact(address.IdnHost)}'";
        var why = code switch
        {
            "host-denied" => $"denies {host} (`hosts.deny`)",
            "host-scheme" => $"reaches {host} with `https` or the endpoint's own scheme only",
            "path-outside-connection" => $"does not reach that path on {host}: a full address there stays under the connection's address, unless `hosts.extra` lists it",
            _ => $"does not reach that address on {host}: name a path under the connection's address, or list the address in `hosts.extra`",
        };
        return new ConnectionFailureException(new ConnectionFailure(ConnectionFailureKind.Permission, code, HttpFailures.Engine)
        {
            Explanation = $"Nothing was sent: the connection '{connection}' {why}.",
        });
    }

    /// <summary>The failure code of a verdict that refuses, or null when the address is allowed.</summary>
    public static string? Code(HttpHostVerdict verdict) => verdict switch
    {
        HttpHostVerdict.NotListed => "address-outside-connection",
        HttpHostVerdict.Denied => "host-denied",
        HttpHostVerdict.Scheme => "host-scheme",
        HttpHostVerdict.OutsidePath => "path-outside-connection",
        _ => null,
    };
}
