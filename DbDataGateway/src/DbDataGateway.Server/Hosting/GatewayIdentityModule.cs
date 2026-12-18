using System.Net;
using System.Security.Cryptography;
using DbDataKit.Identity;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Serving;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.State;
using DbDataGateway.Server.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Hosting;

/// <summary>
/// The <c>identity</c> module of the serving layer (plan 20, section 6; O06): <see cref="IdentityHome"/>, the shared identity home, served by the Gateway on the public listener (or a listener of its own when <c>identity.port</c> is set), so people sign in without reaching
/// the private console. It is a web application of its own inside the Gateway's process (its own pipeline, sign-in and fallback policy, none of which touch the Flight or management listeners), over the Gateway's
/// state database, with the Gateway's certificate.
/// <para>
/// The signing keys live in the state, protected with the group's key (<see cref="GroupSessionKey"/>), which the console hands every instance at its join, so no
/// key is copied between instances by hand. Keys protected with the earlier secret <see cref="SigningKeySecret"/> are protected again with the group's key by the
/// first start of an instance that holds that secret, which then removes it. An instance whose state still has such keys and which does not hold the secret refuses
/// to start, naming it.
/// Design: docs/install.md#groups
/// </para>
/// </summary>
public sealed class GatewayIdentityModule(
    IOptionsMonitor<GatewayOptions> options, StateDatabase state, GatewayOwnCertificate certificate, SecretsRuntime secrets, GroupSessionKey sessionKey, ILoggerFactory loggers, PublicMounts? mounts = null, PublicCertificates? publicCertificates = null, GatewayHostNames? hostNames = null,
    DbDataGateway.Server.Management.GatewayKerberosAccounts? kerberos = null) : IHostedService, IServingModule, IAsyncDisposable
{
    /// <summary>The secret that held the key the signing keys were protected with before the group's key protected them; an instance that holds it moves the keys and removes it.</summary>
    public const string SigningKeySecret = "dbdatakit:gateway:identity:signing-keys";

    /// <summary>The home's own sign-in: its cookie, its configuration section, and what a person is told to run for an invitation.</summary>
    public static readonly AuthProduct Auth = new("DbDataGatewayIdentity", "dbdatakit-gateway identity invite --email <address>");

    private readonly ILogger _log = loggers.CreateLogger("DbDataGateway.Identity");
    private WebApplication? _app;

    /// <inheritdoc />
    public string Name => GatewayModules.Identity;

    // the module starts itself as a hosted service (its listener is its own); the contract's start is that start
    Task IServingModule.StartAsync(IServingServices services, CancellationToken cancellationToken) => StartAsync(cancellationToken);

    public Task DrainAsync(CancellationToken cancellationToken = default)
    {
        _draining = true;
        return Task.CompletedTask;
    }

    public ServingHealth Health() => ServingModuleHealth.Of(_app is not null, _draining, state, ServingHealthState.Down);

    private volatile bool _draining;

    /// <summary>
    /// The address people reach the home at, which is its issuer: the sign-in host of the group's host-name list (localhost when none is marked) on the list's public port (the module's port when it has none), and the home's path on the public listener
    /// (<c>https://data.example.com:7820/identity</c>; <c>identity.path</c> moves it). A home with a <c>listen</c> of its own has no path.
    /// Design: docs/serving-layer.md#host-names
    /// </summary>
    public static Uri PublicUrlOf(GatewayOptions options, HostNameList names)
    {
        var origin = new UriBuilder(Uri.UriSchemeHttps, names.SignInHost ?? "localhost", names.PublicPort ?? GatewayListeners.PortOf(options.Identity.Listen, options)).Uri;
        return PublicPaths.Of(options, GatewayModules.Identity) is { Length: > 0 } prefix ? new Uri(origin.GetLeftPart(UriPartial.Authority) + prefix + "/") : origin;
    }

    /// <inheritdoc cref="PublicUrlOf(GatewayOptions, HostNameList)"/>
    public static Uri PublicUrlOf(GatewayOptions options, GatewayHostNames names) => PublicUrlOf(options, names.Current());

    /// <summary>The home's own path for one of the browser's under its prefix: the pages and the provider's endpoints are the home's <c>/identity/...</c>, the sign-in API, the invitations and the discovery document its root paths.</summary>
    internal static string HomePath(string rest) =>
        rest.StartsWith("/.well-known/", StringComparison.Ordinal) || rest == "/invite" || rest.StartsWith("/api/", StringComparison.Ordinal) ? rest : "/identity" + rest;

    /// <summary>Where the first-run invitation is written while the home has nobody: <c>&lt;data folder&gt;/identity</c>.</summary>
    public static string DirectoryOf(GatewayOptions options) => Path.Combine(GatewayHost.ResolveHostDirectory(options), "identity");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var current = options.CurrentValue;
        var publicUrl = PublicUrlOf(current, hostNames?.Current() ?? HostNameList.Empty);
        var protector = await ProtectorAsync(current, cancellationToken);

        // the Flight listener loads the certificate when Kestrel starts, which is after the hosted services: the home may be first
        certificate.Load();

        // Its settings are the Gateway's (passed in here), so it reads no settings files of its own and watches none: a file watcher is an inotify instance on Linux, of which a user has 128.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = ["--hostBuilder:reloadConfigOnChange=false"], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ForwardingLoggerProvider(loggers));
        var inProcess = ModuleListener.Configure(builder, current.Identity.Listen, (_, name) => publicCertificates?.Select(name) ?? certificate.Current);
        var directory = DirectoryOf(current);
        Directory.CreateDirectory(directory);
        // the upstreams people may sign in through besides a passkey (O06b)
        var entra = current.Identity.Entra is { Authority: { Length: > 0 } authority } e
            ? new EntraUpstream(authority, e.ClientId!, secrets.ResolveSecret(SecretsRuntime.EntraSecretKey, e.ClientSecret), e.TrustEmail)
            : null;
        var windows = current.Identity.Windows.Enabled ? new WindowsUpstream(Linux: LinuxWindowsSignIn(current)) : null;
        // what the approved manifest of an app instance allows: with it the home makes the instance's access token (plan 26 AP19)
        builder.Services.AddSingleton<DbDataKit.Identity.IAppGrants>(new DbDataKit.Apps.AppInstanceGrants(new DbDataKit.Apps.AppInstanceStore(new DbDataKit.State.DefinitionStore(state)), new DbDataKit.Apps.AppApprovalStore(new DbDataKit.State.DefinitionStore(state))));
        // no first-run invitation: people come to the home by the invitations a console (or `identity invite` here) makes, and what they may do is assigned at the home
        builder.AddIdentityHome(new IdentityHomeOptions(publicUrl, FirstRunDirectory: null, _ => state, _ => protector, Auth, Entra: entra, Windows: windows, Tokens: new AccessTokenPolicy(current.Identity.AccessTokenMaxDays),
            // the apps host's own client may trade a person's refresh token for an instance's token (plan 26 AP19)
            AppHosts: id => !string.IsNullOrWhiteSpace(options.CurrentValue.Apps.Home.ClientId) && id == options.CurrentValue.Apps.Home.ClientId));

        var app = builder.Build();
        app.MapGet("/health/live", () => Results.Text("Healthy")).AllowAnonymous();
        app.MapIdentityHome(line => _log.LogWarning("{Problem}", line));
        app.MapFallback(() => Results.Text("The identity home of this DbDataGateway. Its discovery document is at /.well-known/openid-configuration under this address's path.", "text/plain")).AllowAnonymous();
        await app.StartAsync(cancellationToken);
        _app = app;
        _draining = false;
        // on the public listener the home is under its prefix: the provider's endpoints, the sign-in pages, the invitation page and the shared sign-in API
        ModuleListener.Mount(mounts, inProcess, host => new PublicMount { Name = Name, Server = host, Prefix = PublicPaths.Of(current, GatewayModules.Identity), Inner = HomePath });
        // on Linux the sign-in's account, its SPN and its encryption types are checked now, so a mistake is in the log before anyone signs in
        if (windows?.Linux is { } linux && await linux.ProblemAsync(publicUrl.Host, cancellationToken) is { } problem)
            _log.LogError("The identity home's Windows sign-in cannot take tickets yet, and each sign-in says so until it can: {Problem}", problem);
        _log.LogInformation("Identity home on {Address}; its issuer is {Issuer}; sign-in with a passkey{Entra}{Windows}.", string.Join(", ", inProcess is null ? current.Identity.Listen : current.Public.Listen), publicUrl.GetLeftPart(UriPartial.Authority),
            entra is null ? "" : ", through Entra ID", windows is null ? "" : ", with Windows");
    }

    /// <summary>On Linux, the Windows sign-in with the Gateway's Kerberos account <c>identity.windows.kerberosAccount</c>; null on Windows, where the service's own account takes the tickets.</summary>
    private DbDataKit.Identity.WindowsSignInOnLinux? LinuxWindowsSignIn(GatewayOptions current)
    {
        if (OperatingSystem.IsWindows()) return null;
        var account = current.Identity.Windows.KerberosAccount
            ?? throw new InvalidOperationException("identity.windows.kerberosAccount is not set: on Linux the identity home's Windows sign-in takes tickets with one of the Gateway's Kerberos accounts.");
        var accounts = kerberos ?? throw new InvalidOperationException("The Gateway's Kerberos accounts were not given to the identity module.");
        return new DbDataKit.Identity.WindowsSignInOnLinux(account, accounts.ProcessSource(), current.Identity.Windows.Ldap);
    }

    /// <summary>
    /// The group's key, checked against the signing keys in the state. Keys protected with the earlier secret <see cref="SigningKeySecret"/> are protected again with
    /// the group's key when this instance holds that secret, and the secret is removed; without it, such keys stop the start, naming the secret.
    /// </summary>
    private async Task<ISigningKeyProtector> ProtectorAsync(GatewayOptions current, CancellationToken cancellationToken)
    {
        sessionKey.Ensure();
        var keys = new SigningKeys(state, sessionKey);
        var store = SecretsRuntime.OpenStore(current);
        using (var held = await store.TryResolveAsync(SecretRef.Parse("secret:" + SigningKeySecret), cancellationToken))
        {
            if (held is not null)
            {
                KeySigningKeyProtector previous;
                try { previous = KeySigningKeyProtector.FromBase64(held.RevealString()); }
                catch (FormatException ex) { throw new SecretConfigurationException(SigningKeySecret, $"The secret {SigningKeySecret} is not a key: {ex.Message} Remove it, if the identity home's signing keys are protected with the group's key {GroupSessionKey.Secret} already.", ex); }
                int moved;
                try { moved = keys.Reprotect(previous); }
                catch (CryptographicException ex)
                {
                    throw new SecretConfigurationException(SigningKeySecret,
                        $"The identity home's signing keys in the state database open neither with the key in {SigningKeySecret} nor with the group's key {GroupSessionKey.Secret}. " +
                        $"Start the instance that holds the key they were made with first, or join this instance to the group from the console that manages it.", ex);
                }
                await store.DeleteAsync(SecretName.Parse(SigningKeySecret), cancellationToken);
                _log.LogInformation("The identity home's signing keys are protected with the group's key {GroupKey} now ({Moved} protected again); the secret {Earlier} is removed.", GroupSessionKey.Secret, moved, SigningKeySecret);
            }
        }
        try
        {
            keys.Current();
        }
        catch (CryptographicException ex)
        {
            throw new SecretConfigurationException(SigningKeySecret,
                $"The identity home's signing keys in the state database are protected with the key in {SigningKeySecret}, which this instance does not hold. Start once an instance of the group " +
                $"that holds it (it protects them with the group's key {GroupSessionKey.Secret} and removes that secret), or set it in this instance's store (dbdatakit-gateway secret set {SigningKeySecret} --stdin).", ex);
        }
        return sessionKey;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _draining = true;
        mounts?.Remove(Name);
        // a module that was stopped is not running: its line on /health says so
        if (_app is { } running)
        {
            _app = null;
            await running.StopAsync(cancellationToken);
            await running.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }

    /// <summary>The home's log lines go to the Gateway's log (with its redaction), under their own categories.</summary>
    private sealed class ForwardingLoggerProvider(ILoggerFactory target) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => target.CreateLogger(categoryName);
        public void Dispose() { }
    }
}
