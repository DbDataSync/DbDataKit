using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Secrets.Store;
using Xunit;

namespace DbDataKit.Secrets.Store.Tests;

/// <summary>
/// Key protection kind 4: a service's key ring wrapped with the key the host service gives the container through its endpoint. A small endpoint
/// in the test stands in for the host: it answers each <c>key</c> request with the key it was given, or with a refusal.
/// </summary>
public sealed class HostKeyProtectorTests : IDisposable
{
    // a short folder of its own: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("hk-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void A_key_ring_wrapped_with_the_host_key_opens_again_with_the_same_key_and_never_holds_it()
    {
        var hostKey = RandomNumberGenerator.GetBytes(32);
        using var host = new FakeHost(Path.Combine(root, "host.sock"), hostKey);
        var data = Path.Combine(root, "data");

        var ring = new KeyRing(Path.Combine(data, "keys"), new HostKeyProtector(host.Endpoint, "DbDataRunner"u8));
        ring.EnsureActiveKey();
        var first = ring.GetKey(ring.ActiveKeyId);

        // a new process of the service: the same key opens the ring again
        var again = new KeyRing(Path.Combine(data, "keys"), new HostKeyProtector(host.Endpoint, "DbDataRunner"u8));
        Assert.Equal(first, again.GetKey(again.ActiveKeyId));

        // the key file is kind 4 and holds neither the host's key nor the data key as they are
        var file = File.ReadAllBytes(Path.Combine(data, "keys", ring.ActiveKeyId + ".key"));
        Assert.Equal(HostKeyProtector.KindValue, file[6]);
        Assert.Equal(-1, file.AsSpan().IndexOf(hostKey));
        Assert.Equal(-1, file.AsSpan().IndexOf(first));
        // each process asks the host once and keeps the key in memory
        Assert.Equal(2, host.Calls);
    }

    [Fact]
    public void During_a_rotation_a_ring_opens_with_either_key_and_a_rewrap_leaves_every_file_under_the_new_one()
    {
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var newKey = RandomNumberGenerator.GetBytes(32);
        var keys = Path.Combine(root, "data", "keys");
        string first, second;
        byte[] firstKey, secondKey;
        using (var before = new FakeHost(Path.Combine(root, "old.sock"), oldKey))
        {
            var ring = new KeyRing(keys, new HostKeyProtector(before.Endpoint, "DbDataRunner"u8));
            ring.EnsureActiveKey();
            first = ring.ActiveKeyId;
            second = ring.CreateKey();
            firstKey = ring.GetKey(first);
            secondKey = ring.GetKey(second);
        }

        // the host gives the new key with the old one as the other: every file still opens, and a rewrap that wrote one file and stopped leaves both readable
        using var during = new FakeHost(Path.Combine(root, "during.sock"), newKey, oldKey);
        var rotating = new KeyRing(keys, new HostKeyProtector(during.Endpoint, "DbDataRunner"u8));
        Assert.Equal(firstKey, rotating.GetKey(first));
        var copy = Path.Combine(root, "copy");
        Directory.CreateDirectory(copy);
        File.Copy(Path.Combine(keys, second + ".key"), Path.Combine(copy, second + ".key"));
        Assert.Equal(2, rotating.Rewrap());
        File.Copy(Path.Combine(copy, second + ".key"), Path.Combine(keys, second + ".key"), overwrite: true);
        Assert.Equal(secondKey, rotating.GetKey(second));
        Assert.Equal(2, rotating.Rewrap());

        // once the rotation ended the host gives the new key alone, and every file opens with it
        using var after = new FakeHost(Path.Combine(root, "after.sock"), newKey);
        var rotated = new KeyRing(keys, new HostKeyProtector(after.Endpoint, "DbDataRunner"u8));
        Assert.Equal(firstKey, rotated.GetKey(first));
        Assert.Equal(secondKey, rotated.GetKey(second));
        // and the old key alone opens none
        using var stale = new FakeHost(Path.Combine(root, "stale.sock"), oldKey);
        Assert.Throws<InvalidDataException>(() => new KeyRing(keys, new HostKeyProtector(stale.Endpoint, "DbDataRunner"u8)).GetKey(first));
    }

    [Fact]
    public void Another_key_or_another_purpose_cannot_open_the_ring_and_says_where_the_file_comes_from()
    {
        using var host = new FakeHost(Path.Combine(root, "host.sock"), RandomNumberGenerator.GetBytes(32));
        var keys = Path.Combine(root, "data", "keys");
        var ring = new KeyRing(keys, new HostKeyProtector(host.Endpoint, "DbDataRunner"u8));
        ring.EnsureActiveKey();

        using var other = new FakeHost(Path.Combine(root, "other.sock"), RandomNumberGenerator.GetBytes(32));
        var stolen = new KeyRing(keys, new HostKeyProtector(other.Endpoint, "DbDataRunner"u8));
        var e = Assert.Throws<InvalidDataException>(() => stolen.GetKey(ring.ActiveKeyId));
        Assert.Contains("another service's volume, or from a host with another master key", e.Message);

        var otherStore = new KeyRing(keys, new HostKeyProtector(host.Endpoint, "DbDataGateway"u8));
        Assert.Throws<InvalidDataException>(() => otherStore.GetKey(ring.ActiveKeyId));
    }

    [Fact]
    public void A_ring_another_protection_wrote_is_refused_naming_both_kinds()
    {
        using var host = new FakeHost(Path.Combine(root, "host.sock"), RandomNumberGenerator.GetBytes(32));
        var keys = Path.Combine(root, "data", "keys");
        var plain = new KeyRing(keys);
        plain.EnsureActiveKey();

        var e = Assert.Throws<InvalidDataException>(() => new KeyRing(keys, new HostKeyProtector(host.Endpoint, "DbDataRunner"u8)).GetKey(plain.ActiveKeyId));
        Assert.Contains("written by key protection kind 1", e.Message);
        Assert.Contains("the host service's key for this container", e.Message);
    }

    [Fact]
    public void A_refusal_from_the_host_is_thrown_at_once_with_its_reason()
    {
        using var host = new FakeHost(Path.Combine(root, "host.sock"), RandomNumberGenerator.GetBytes(32)) { Refusal = "the endpoint of the gateway's container gives the gateway's key only" };

        var e = Assert.Throws<InvalidOperationException>(() => HostApiProtocol.GetKey(host.Endpoint, "runner", TimeSpan.FromSeconds(30)));

        Assert.Equal("The host service refused this container its key: the endpoint of the gateway's container gives the gateway's key only", e.Message);
        Assert.Equal("runner", host.LastRequest!["service"]!.GetValue<string>());
        Assert.Equal(HostApiProtocol.Version, host.LastRequest!["api"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_endpoint_that_is_not_there_yet_is_waited_for_and_one_that_never_comes_fails_naming_it()
    {
        var path = Path.Combine(root, "late.sock");
        var key = RandomNumberGenerator.GetBytes(32);
        FakeHost? late = null;
        var starting = Task.Run(async () =>
        {
            // on purpose: the endpoint appears only after the first tries, as a relay the host starts after the container does
            await Task.Delay(700);
            late = new FakeHost(path, key);
        });
        try
        {
            Assert.Equal(key, HostApiProtocol.GetKey("unix:" + path, null, TimeSpan.FromSeconds(30)));
        }
        finally
        {
            await starting;
            late?.Dispose();
        }

        var e = Assert.Throws<IOException>(() => HostApiProtocol.GetKey("unix:" + Path.Combine(root, "none.sock"), null, TimeSpan.FromMilliseconds(500)));
        Assert.Contains($"The host service's endpoint unix:{Path.Combine(root, "none.sock")} did not answer within", e.Message);
    }

    [Fact]
    public void An_endpoint_that_is_not_a_unix_socket_is_refused()
    {
        var e = Assert.Throws<ArgumentException>(() => new HostKeyProtector("tcp://127.0.0.1:1", "x"u8));
        Assert.Contains("is not a Unix socket", e.Message);
        Assert.Contains("is not a Unix socket", Assert.Throws<ArgumentException>(() => HostApiProtocol.SocketPath("unix:host.sock")).Message);
        Assert.Contains("is not a Unix socket", Assert.Throws<ArgumentException>(() => HostApiProtocol.SocketPath("unix:")).Message);
    }

    [Fact]
    public void An_endpoint_names_an_absolute_path_in_the_form_of_the_system_it_runs_on()
    {
        var path = Path.Combine(root, "host.sock");
        Assert.Equal(path, HostApiProtocol.SocketPath("unix:" + path));
        // A path from the root of the current drive is not absolute on Windows, so the container's endpoint is a Linux path only.
        if (OperatingSystem.IsWindows())
            Assert.Throws<ArgumentException>(() => HostApiProtocol.SocketPath("unix:/tmp/dbdatakit-host/host.sock"));
        else
            Assert.Equal("/tmp/dbdatakit-host/host.sock", HostApiProtocol.SocketPath("unix:/tmp/dbdatakit-host/host.sock"));
    }

    /// <summary>The host's side of the endpoint, as the test needs it: each request line is answered with the key, or with <see cref="Refusal"/>.</summary>
    private sealed class FakeHost : IDisposable
    {
        private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly byte[] key;
        private readonly CancellationTokenSource stop = new();
        private int calls;

        private readonly byte[]? other;

        public FakeHost(string path, byte[] key, byte[]? other = null)
        {
            this.key = key;
            this.other = other;
            Endpoint = "unix:" + path;
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(8);
            _ = Task.Run(AcceptAsync);
        }

        public string Endpoint { get; }

        public string? Refusal { get; init; }

        public int Calls => calls;

        public JsonObject? LastRequest { get; private set; }

        private async Task AcceptAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync(stop.Token);
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    return;
                }
                _ = Task.Run(() =>
                {
                    using var stream = new NetworkStream(client, ownsSocket: true);
                    while (HostApiProtocol.ReadLine(stream) is { } line)
                    {
                        Interlocked.Increment(ref calls);
                        LastRequest = JsonNode.Parse(line)!.AsObject();
                        var answer = Refusal is null ? new JsonObject { ["key"] = Convert.ToBase64String(key) } : new JsonObject { ["error"] = Refusal };
                        if (Refusal is null && other is not null) answer["other"] = Convert.ToBase64String(other);
                        stream.Write(Encoding.UTF8.GetBytes(answer.ToJsonString() + "\n"));
                    }
                });
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Dispose();
        }
    }
}
