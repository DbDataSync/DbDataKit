using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DbDataKit.Web.Trust;

namespace DbDataKit.Join.Tests;

/// <summary>
/// A console stand-in on loopback: TLS with a peer certificate of a suite of its own, one answer per connection, and the request it read. It
/// answers the suite's root at its path and the same answer for any other path, so the tests check what the host sends and how it reads the answer.
/// </summary>
internal sealed class FakeConsole : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly DbDataKit.Trust.LocalSuiteIssuer _suite = new();
    private readonly DbDataKit.Trust.SuiteCredential _credential;
    private readonly SslStreamCertificateContext _context;
    private readonly int _status;
    private readonly string _answer;
    private readonly Task _serving;

    public FakeConsole(int status, object answer)
    {
        _credential = _suite.Peer(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "console", null, "console-1"), "127.0.0.1", "localhost");
        _context = SslStreamCertificateContext.Create(_credential.WithKey(), _credential.Chain(), offline: true);
        Thumbprint = _suite.RootFingerprint;
        _status = status;
        _answer = answer as string ?? JsonSerializer.Serialize(answer, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _listener.Start();
        _serving = ServeAsync();
    }

    public Uri Address => new($"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

    /// <summary>The suite root's fingerprint as a join names it: 64 lower-case hex digits.</summary>
    public string Thumbprint { get; }

    /// <summary>The bodies of the requests read past the suite's root, in order; a connection whose TLS did not complete adds nothing.</summary>
    public List<string> Bodies { get; } = [];

    public string? Path { get; private set; }

    /// <summary>A host machine of this fake console's suite: its trust folder in <paramref name="directory"/>, holding a suite certificate of the kind <c>host</c>.</summary>
    public async Task<DbDataKit.Trust.SuiteTrustFolder> HostAsync(string directory)
    {
        var folder = new DbDataKit.Trust.SuiteTrustFolder(directory, new DbDataKit.Trust.FileSuiteKeys(System.IO.Path.Combine(directory, "keys.json")));
        await _suite.AdmitAsync(folder, DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "host", null, "machine-1"), ["127.0.0.1"], []);
        return folder;
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            // a listener stopped while the loop was between two accepts answers the next one with InvalidOperationException ("Not listening")
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException) { return; }
            using (client)
            {
                try
                {
                    await using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = _context });
                    var (path, body) = await ReadAsync(tls);
                    var root = path == DbDataKit.Trust.SuiteRootPin.RootPath;
                    if (!root)
                    {
                        Path = path;
                        lock (Bodies) Bodies.Add(body);
                    }
                    var bytes = Encoding.UTF8.GetBytes(root ? _suite.RootPem : _answer);
                    var head = $"HTTP/1.1 {(root ? 200 : _status)} X\r\nContent-Type: {(root ? "application/x-pem-file" : "application/json")}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                    await tls.WriteAsync(Encoding.ASCII.GetBytes(head));
                    await tls.WriteAsync(bytes);
                    await tls.FlushAsync();
                }
                catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
                {
                    // the client refused the certificate: nothing was read
                }
            }
        }
    }

    private static async Task<(string Path, string Body)> ReadAsync(Stream stream)
    {
        var data = new List<byte>();
        var buffer = new byte[4096];
        int end;
        while ((end = IndexOf(data, "\r\n\r\n"u8.ToArray())) < 0)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0) throw new IOException("the request ended before its headers did");
            data.AddRange(buffer.AsSpan(0, read).ToArray());
        }
        var head = Encoding.ASCII.GetString([.. data.Take(end)]);
        var rest = data.Skip(end + 4).ToList();
        var path = head.Split(' ')[1];
        if (head.StartsWith("GET ", StringComparison.Ordinal)) return (path, "");
        var length = head.Split("\r\n").Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(p => (int?)int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
        if (length is { } n)
        {
            while (rest.Count < n) rest.AddRange(buffer.AsSpan(0, await ReadSomeAsync(stream, buffer)).ToArray());
            return (path, Encoding.UTF8.GetString([.. rest.Take(n)]));
        }
        // chunked: read to the last, empty chunk, then join the chunks
        while (IndexOf(rest, "0\r\n\r\n"u8.ToArray()) < 0) rest.AddRange(buffer.AsSpan(0, await ReadSomeAsync(stream, buffer)).ToArray());
        var text = Encoding.UTF8.GetString([.. rest]);
        var body = new StringBuilder();
        var at = 0;
        while (true)
        {
            var line = text.IndexOf("\r\n", at, StringComparison.Ordinal);
            var size = Convert.ToInt32(text[at..line], 16);
            if (size == 0) break;
            body.Append(text, line + 2, size);
            at = line + 2 + size + 2;
        }
        return (path, body.ToString());
    }

    // a read that ends the stream before the body did is an error, never a loop that waits for more
    private static async Task<int> ReadSomeAsync(Stream stream, byte[] buffer)
    {
        var read = await stream.ReadAsync(buffer);
        return read > 0 ? read : throw new IOException("the request ended before its body did");
    }

    private static int IndexOf(List<byte> data, byte[] what)
    {
        for (var i = 0; i + what.Length <= data.Count; i++)
            if (what.AsSpan().SequenceEqual(data.Skip(i).Take(what.Length).ToArray())) return i;
        return -1;
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _serving;
        _credential.Dispose();
        _suite.Dispose();
    }
}

public sealed class HostJoinClientTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly HostJoinService[] Services = [new("runner", "eu"), new("gateway", null)];

    [Fact]
    public async Task A_join_sends_a_proof_made_from_the_token_and_never_the_token_and_reads_the_services_it_may_join()
    {
        var answer = new HostJoinAnswer("console-1", "dbdatakit console", "runner-1", [new HostGrant("runner", "eu", ["admin"])]);
        await using var console = new FakeConsole(200, answer);
        var token = JoinTokenText.New();
        var machine = ConsoleSigningKey.Generate();

        var joined = await HostJoinClient.JoinAsync(console.Address, console.Thumbprint, token, "runner-1", machine, Services, TestContext.Current.CancellationToken);

        Assert.Equal("console-1", joined.ConsoleId);
        Assert.Equal(["runner"], joined.Grants.Select(g => g.Service));
        Assert.Equal(HostJoinPaths.Join, console.Path);
        var body = Assert.Single(console.Bodies);
        Assert.DoesNotContain(token, body, StringComparison.OrdinalIgnoreCase);
        var sent = JsonSerializer.Deserialize<HostJoinRequest>(body, Json)!;
        Assert.Equal(JoinTokenText.VerifierFor(token), sent.TokenKey);
        Assert.Equal("runner-1", sent.Machine);
        Assert.True(ConsoleSigningKey.Verify(JoinTokenText.KeyFor(token)!.PublicKey, HostJoinProof.Join(console.Thumbprint, sent with { Proof = null }),
            Convert.FromBase64String(Pad(sent.Proof!))));
    }

    [Fact]
    public async Task A_console_that_refuses_is_named_with_what_it_said()
    {
        await using var console = new FakeConsole(403, new { error = "The join token was already used." });

        var refused = await Assert.ThrowsAsync<HostJoinException>(() => HostJoinClient.JoinAsync(console.Address, console.Thumbprint, JoinTokenText.New(), "runner-1",
            ConsoleSigningKey.Generate(), Services, TestContext.Current.CancellationToken));

        Assert.True(refused.Refused);
        Assert.Equal("The join token was already used.", refused.Answer);
        Assert.Contains("refused: The join token was already used.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_console_of_another_suite_gets_nothing_and_both_roots_are_named()
    {
        await using var console = new FakeConsole(200, new { });
        var expected = new string('a', 64);

        var refused = await Assert.ThrowsAsync<HostJoinException>(() => HostJoinClient.JoinAsync(console.Address, expected, JoinTokenText.New(), "runner-1",
            ConsoleSigningKey.Generate(), Services, TestContext.Current.CancellationToken));

        Assert.False(refused.Refused);
        Assert.Contains(Thumbprints.Format(console.Thumbprint), refused.Message, StringComparison.Ordinal);
        Assert.Contains(Thumbprints.Format(expected), refused.Message, StringComparison.Ordinal);
        Assert.Empty(console.Bodies);
    }

    [Fact]
    public async Task Text_that_is_not_a_token_is_refused_before_anything_is_sent()
    {
        await using var console = new FakeConsole(200, new { });

        var refused = await Assert.ThrowsAsync<HostJoinException>(() => HostJoinClient.JoinAsync(console.Address, console.Thumbprint, "not a token", "runner-1",
            ConsoleSigningKey.Generate(), Services, TestContext.Current.CancellationToken));

        Assert.Contains("not a join token", refused.Message, StringComparison.Ordinal);
        Assert.Empty(console.Bodies);
    }

    [Fact]
    public async Task A_service_s_token_is_asked_for_with_the_machine_s_suite_certificate_and_an_answer_with_no_token_is_refused()
    {
        var issued = JoinTokenText.New();
        var directory = Directory.CreateTempSubdirectory("host-trust-").FullName;
        try
        {
            await using (var console = new FakeConsole(200, new HostTokenAnswer(false, issued, DateTimeOffset.UtcNow.AddMinutes(15))))
            {
                var host = await console.HostAsync(directory);

                var answer = await HostJoinClient.TokenAsync(console.Address, host, "runner", "eu", null, TestContext.Current.CancellationToken);

                Assert.Equal(issued, answer.Token);
                Assert.Equal(HostJoinPaths.Token, console.Path);
                var sent = JsonSerializer.Deserialize<HostTokenRequest>(Assert.Single(console.Bodies), Json)!;
                Assert.Equal(("runner", "eu"), (sent.Service, sent.Group));
            }

            await using (var console = new FakeConsole(200, new HostTokenAnswer(false, null, null)))
            {
                var host = await console.HostAsync(Directory.CreateDirectory(System.IO.Path.Combine(directory, "second")).FullName);
                var refused = await Assert.ThrowsAsync<HostJoinException>(() => HostJoinClient.TokenAsync(console.Address, host, "runner", "eu", null, TestContext.Current.CancellationToken));
                Assert.Contains("not a token", refused.Message, StringComparison.Ordinal);
            }

            // a machine that holds no suite certificate sends nothing
            await using (var console = new FakeConsole(200, new HostTokenAnswer(false, issued, null)))
            {
                var empty = new DbDataKit.Trust.SuiteTrustFolder(Directory.CreateDirectory(System.IO.Path.Combine(directory, "none")).FullName,
                    new DbDataKit.Trust.FileSuiteKeys(System.IO.Path.Combine(directory, "none", "keys.json")));
                var refused = await Assert.ThrowsAsync<HostJoinException>(() => HostJoinClient.TokenAsync(console.Address, empty, "runner", "eu", null, TestContext.Current.CancellationToken));
                Assert.Contains("holds no suite certificate", refused.Message, StringComparison.Ordinal);
                Assert.Empty(console.Bodies);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string Pad(string base64Url)
    {
        var text = base64Url.Replace('-', '+').Replace('_', '/');
        return text + new string('=', (4 - text.Length % 4) % 4);
    }
}
