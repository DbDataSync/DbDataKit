using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Client;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>Calls to the proxy made by hand, to send what a well-behaved connection never sends: no credential, another version, a console's token, an upload.</summary>
internal sealed class RawCalls : IDisposable
{
    private readonly GrpcChannel _channel;

    public RawCalls(OdbcProxyEndpoint endpoint, X509Certificate2? clientCertificate)
    {
        var handler = new SocketsHttpHandler();
        if (clientCertificate is not null) handler.SslOptions.ClientCertificates = [clientCertificate];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && OdbcProxyGrant.Fingerprint(certificate) == endpoint.CertificateFingerprint;
        _channel = GrpcChannel.ForAddress(endpoint.Address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        Client = new FlightClient(_channel);
        Invoker = _channel.CreateCallInvoker();
    }

    public FlightClient Client { get; }

    public CallInvoker Invoker { get; }

    public static Grpc.Core.Metadata Headers(string? grant, int? version = OdbcProxyProtocol.Version, string? compression = null)
    {
        var headers = new Grpc.Core.Metadata();
        if (version is { } v) headers.Add(OdbcProxyProtocol.VersionHeader, v.ToString(CultureInfo.InvariantCulture));
        if (grant is not null) headers.Add(OdbcProxyProtocol.GrantHeader, grant);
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
