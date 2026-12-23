using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Client;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>Calls to the proxy made by hand, to send what a well-behaved connection never sends: no certificate, another version, a certificate of another suite, an upload.</summary>
internal sealed class RawCalls : IDisposable
{
    private readonly GrpcChannel _channel;

    /// <param name="endpoint">The proxy.</param>
    /// <param name="handler">The caller's TLS (<see cref="ProxyRig.HandlerAsync"/>), or <see cref="Bare"/>'s.</param>
    public RawCalls(OdbcProxyEndpoint endpoint, SocketsHttpHandler handler)
    {
        _channel = GrpcChannel.ForAddress(endpoint.Address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        Client = new FlightClient(_channel);
        Invoker = _channel.CreateCallInvoker();
    }

    /// <summary>TLS that presents <paramref name="clientCertificate"/> (none when null) and takes the proxy's certificate by its SHA-256 hash, <paramref name="proxyCertificate"/>.</summary>
    public static SocketsHttpHandler Bare(X509Certificate2? clientCertificate, string proxyCertificate)
    {
        var handler = new SocketsHttpHandler();
        if (clientCertificate is not null) handler.SslOptions.ClientCertificates = [clientCertificate];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate is not null && certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256) == proxyCertificate;
        return handler;
    }

    public FlightClient Client { get; }

    public CallInvoker Invoker { get; }

    public static Grpc.Core.Metadata Headers(int? version = OdbcProxyProtocol.Version, string? compression = null)
    {
        var headers = new Grpc.Core.Metadata();
        if (version is { } v) headers.Add(OdbcProxyProtocol.VersionHeader, v.ToString(CultureInfo.InvariantCulture));
        if (compression is not null) headers.Add(OdbcProxyProtocol.CompressionHeader, compression);
        return headers;
    }

    /// <summary>Runs a query and reads its whole stream as the client gets it, for the refusal it ends with.</summary>
    public async Task<RpcException> QueryFailsAsync(OdbcProxyQuery query, Grpc.Core.Metadata headers)
    {
        using var call = Client.GetStream(new FlightTicket(OdbcProxyProtocol.Serialize(query)), headers);
        return await Assert.ThrowsAsync<RpcException>(async () =>
        {
            while (await call.ResponseStream.MoveNext(CancellationToken.None)) { }
        });
    }

    /// <summary>
    /// The bytes of the record batches' bodies a query's stream carries, read from the wire with no Arrow reader in between, so the size of what was
    /// sent is measured rather than the size of what it decodes to.
    /// </summary>
    public async Task<long> BodyBytesAsync(OdbcProxyQuery query, Grpc.Core.Metadata headers)
    {
        var method = new Method<byte[], byte[]>(MethodType.ServerStreaming, "arrow.flight.protocol.FlightService", "DoGet",
            Marshallers.Create<byte[]>(b => b, b => b), Marshallers.Create<byte[]>(b => b, b => b));
        using var call = Invoker.AsyncServerStreamingCall(method, null, new CallOptions(headers), TicketMessage(OdbcProxyProtocol.Serialize(query)));
        long total = 0;
        while (await call.ResponseStream.MoveNext(CancellationToken.None)) total += BodyLength(call.ResponseStream.Current);
        return total;
    }

    /// <summary><c>message Ticket { bytes ticket = 1; }</c></summary>
    private static byte[] TicketMessage(byte[] ticket)
    {
        using var buffer = new MemoryStream();
        var output = new CodedOutputStream(buffer);
        output.WriteTag(1, WireFormat.WireType.LengthDelimited);
        output.WriteBytes(ByteString.CopyFrom(ticket));
        output.Flush();
        return buffer.ToArray();
    }

    /// <summary>The length of field 1000 (<c>data_body</c>) of a <c>FlightData</c> message.</summary>
    private static long BodyLength(byte[] flightData)
    {
        var input = new CodedInputStream(flightData);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            if (WireFormat.GetTagFieldNumber(tag) == 1000) return input.ReadBytes().Length;
            input.SkipLastField();
        }
        return 0;
    }

    public void Dispose() => _channel.Dispose();
}
