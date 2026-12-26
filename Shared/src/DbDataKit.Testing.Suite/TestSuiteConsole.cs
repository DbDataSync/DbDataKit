using System.Buffers.Text;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Testing.Suite;

/// <summary>
/// A console for a server's tests, held in the test's process: a suite authority (<see cref="Issuer"/>), the console's own suite certificate, its
/// token key with the management key the authority signs for it, and the publisher key every policy it publishes names. <see cref="AdmitAsync"/> leaves in a server's trust folder what a join leaves there; the server then
/// serves its suite certificate, takes the console's certificate and takes its tokens, and <see cref="HandlerAsync"/> and <see cref="Token"/> call it as the
/// console does.
/// <code>
/// using var console = new TestSuiteConsole();
/// await console.AdmitAsync(server.Folder, SuiteKinds.Runner, "main", instanceId, ServerRole.Admin);
/// using var http = new HttpClient(await console.HandlerAsync(SuiteKinds.Runner, "main")) { BaseAddress = url };
/// request.Headers.Add(ManagementAuthentication.TokenHeader, console.Token(instanceId, "ada", ServerRole.Viewer));
/// </code>
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public sealed class TestSuiteConsole : IDisposable
{
    /// <summary>The console's instance id, which its certificate names.</summary>
    public const string InstanceId = "console-test";

    private readonly string _directory = Directory.CreateTempSubdirectory("test-console").FullName;
    private readonly List<SuiteTrustFolder> _admitted = [];
    private readonly SuiteTrustFolder _own;
    private bool _ownKept;

    private readonly TimeProvider _clock;
    private readonly ConsoleSigningKey _key = ConsoleSigningKey.Generate();
    private ConsoleIdentity? _identity;
    private DateTimeOffset _signedAt;

    public TestSuiteConsole(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        Issuer = new LocalSuiteIssuer(clock: clock);
        Issuer.Publishers = [new PolicyPublisher(Publisher.Fingerprint, Base64Url.EncodeToString(Publisher.PublicKey), _clock.GetUtcNow())];
        _own = new SuiteTrustFolder(SuiteTrustFolder.In(_directory), new FileSuiteKeys(Path.Combine(_directory, "key.pem")));
    }

    /// <summary>The suite authority; its <see cref="LocalSuiteIssuer.Rules"/> are the policy's rules.</summary>
    public LocalSuiteIssuer Issuer { get; }

    /// <summary>The console's token key, with a management key the authority signed in the last 40 minutes of the console's clock.</summary>
    public ConsoleIdentity Identity
    {
        get
        {
            var now = _clock.GetUtcNow();
            if (_identity is null || now - _signedAt >= ManagementKey.RenewAfter || now < _signedAt)
            {
                _identity = new ConsoleIdentity(InstanceId, _key) { ManagementKey = Issuer.ManagementKey(InstanceId, _key.PublicKey) };
                _signedAt = now;
            }
            return _identity;
        }
    }

    /// <summary>
    /// The console's token key under the id <paramref name="id"/>, with a management key the authority signed for that id: a test that stands for
    /// several consoles, or records what it publishes under an owner of its own, names each.
    /// </summary>
    public ConsoleIdentity IdentityOf(string id) => new(id, _key) { ManagementKey = Issuer.ManagementKey(id, _key.PublicKey) };

    /// <summary>The publisher key every policy names, as the signer's: what a test signs a version with.</summary>
    public ConsoleSigningKey Publisher { get; } = ConsoleSigningKey.Generate();

    /// <summary>The console's own trust folder: its suite certificate, which its calls present.</summary>
    public SuiteTrustFolder Folder => _own;

    /// <summary>
    /// Admits the server whose trust folder is <paramref name="folder"/> as the peer <paramref name="kind"/>/<paramref name="group"/>/<paramref name="instance"/>,
    /// with the role ceiling a join token of <paramref name="ceiling"/> gives (every role when null, so a test's tokens may carry the publisher role too),
    /// and publishes the policy to every folder admitted so far.
    /// </summary>
    public async Task AdmitAsync(SuiteTrustFolder folder, string kind, string? group, string instance, ServerRole? ceiling = null, CancellationToken ct = default)
    {
        await OwnAsync(ct).ConfigureAwait(false);
        await Issuer.AdmitAsync(folder, SuiteName.Of(kind, group, instance), ["127.0.0.1", "localhost"], ServerRoles.Names(ServerRoles.Close(ceiling ?? ServerRoles.All)), ct).ConfigureAwait(false);
        lock (_admitted) _admitted.Add(folder);
        Publish();
    }

    /// <summary>Signs a new policy (after a change to <see cref="LocalSuiteIssuer.Rules"/>) and keeps it in every folder admitted, as the console's push does.</summary>
    public void Publish()
    {
        SuiteTrustFolder[] folders;
        lock (_admitted)
        {
            // a server a finished test removed is forgotten: its folder is gone with its root
            _admitted.RemoveAll(f => { using var root = f.Root(); return root is null; });
            folders = [_own, .. _admitted];
        }
        Issuer.Publish(folders);
    }

    /// <summary>A handler for calls to a server of <paramref name="kind"/> and <paramref name="group"/>, presenting the console's suite certificate; the caller disposes it.</summary>
    public async Task<SocketsHttpHandler> HandlerAsync(string kind, string? group, CancellationToken ct = default)
    {
        await OwnAsync(ct).ConfigureAwait(false);
        return await new SuiteClient(_own).HandlerAsync(SuiteExpectation.Exactly(kind, group), ct: ct).ConfigureAwait(false);
    }

    /// <summary>A console token for the server <paramref name="audience"/> (its instance id), as the person <paramref name="subject"/> holding <paramref name="roles"/>.</summary>
    public string Token(string audience, string subject, ServerRole roles, string? name = null) =>
        Identity.Issuer().Issue(new ConsoleTokenRequest(audience, subject, name ?? subject, roles));

    /// <summary>
    /// A link to the server at <paramref name="url"/> (its peer <paramref name="kind"/>/<paramref name="group"/>, instance <paramref name="audience"/>)
    /// that sends each call under <c>api/v1/</c> as the person <paramref name="person"/> holding <paramref name="roles"/>, as the console does for a person.
    /// </summary>
    public DbDataKit.State.IDefinitionsLink Link(Uri url, string kind, string? group, string audience, string person, ServerRole roles) =>
        new ConsoleLink(this, url, kind, group, audience, person, roles);

    private sealed class ConsoleLink(TestSuiteConsole console, Uri url, string kind, string? group, string audience, string person, ServerRole roles) : DbDataKit.State.IDefinitionsLink
    {
        private HttpClient? _http;

        public string Name => url.Authority;

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
        {
            _http ??= new HttpClient(await console.HandlerAsync(kind, group, ct).ConfigureAwait(false));
            using var request = new HttpRequestMessage(method, new Uri(url, "api/v1/" + path)) { Content = content };
            request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, console.Token(audience, person, roles));
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
    }

    private async Task OwnAsync(CancellationToken ct)
    {
        lock (_admitted) if (_ownKept) return;
        await Issuer.AdmitAsync(_own, SuiteName.Of(SuiteKinds.Console, null, InstanceId), ["127.0.0.1", "localhost"], [], ct).ConfigureAwait(false);
        lock (_admitted) _ownKept = true;
    }

    public void Dispose()
    {
        Issuer.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }   // a handler still open holds nothing here; the folder is in the temporary directory either way
    }
}
