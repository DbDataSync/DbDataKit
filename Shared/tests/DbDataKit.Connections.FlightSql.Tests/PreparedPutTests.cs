using Apache.Arrow;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Client;
using Apache.Arrow.Flight.Sql;
using Apache.Arrow.Flight.Sql.Client;
using Google.Protobuf;
using Grpc.Core;

namespace DbDataKit.Connections.FlightSql.Tests;

/// <summary>
/// The DoPut of a statement's parameters against a call that behaves as the transport sometimes does: the server has refused, and the write
/// still waiting for flow-control window never ends, ending the call or not. That is a race with a real server, so the call is made by hand here.
/// </summary>
public class PreparedPutTests
{
    private sealed class StuckWriter<T> : IClientStreamWriter<T>
    {
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(T message) => new TaskCompletionSource().Task;
        public Task CompleteAsync() => Task.CompletedTask;
    }

    private sealed class Refusal<T> : IAsyncStreamReader<T>
    {
        public T Current => throw new InvalidOperationException();
        public Task<bool> MoveNext(CancellationToken cancellationToken) =>
            Task.FromException<bool>(new RpcException(new Status(StatusCode.Unimplemented, "no DoPut here")));
    }

    private sealed class RefusingInvoker : CallInvoker
    {
        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) =>
            new(new StuckWriter<TRequest>(), new Refusal<TResponse>(),
                Task.FromResult(new Metadata()), () => new Status(StatusCode.Unimplemented, ""), () => new Metadata(), () => { });

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_write_that_never_ends_does_not_hold_back_the_servers_refusal()
    {
        var flight = new FlightClient(new RefusingInvoker());
        var handle = new PreparedHandle(new FlightSqlClient(flight), flight, ByteString.CopyFromUtf8("h"), null);
        var batch = new RecordBatch.Builder().Append("p", false, c => c.Int32(v => v.Append(1))).Build();

        var put = handle.BindAndExecuteAsync(batch, new FlightCallOptions(), TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<RpcException>(() => put.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.Unimplemented, ex.StatusCode);
    }
}
