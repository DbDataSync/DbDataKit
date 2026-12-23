using DbDataKit.Serving;
using DbDataKit.Secrets;
using DbDataKit.Serving.FlightSql;
using DbDataGateway.Server.Serving;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace DbDataGateway.Server.Secrets;

/// <summary>Redacts the detail text of every <see cref="RpcException"/> before it reaches the client.</summary>
public sealed class RedactingInterceptor(SecretsRuntime secrets) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try { return await continuation(request, context); }
        catch (RpcException ex) { throw Scrub(ex, context); }
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try { await continuation(request, responseStream, context); }
        catch (RpcException ex) { throw Scrub(ex, context); }
    }

    public override async Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream, ServerCallContext context,
        ClientStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try { return await continuation(requestStream, context); }
        catch (RpcException ex) { throw Scrub(ex, context); }
    }

    public override async Task DuplexStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream, IServerStreamWriter<TResponse> responseStream, ServerCallContext context,
        DuplexStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try { await continuation(requestStream, responseStream, context); }
        catch (RpcException ex) { throw Scrub(ex, context); }
    }

    private RpcException Scrub(RpcException ex, ServerCallContext context)
    {
        string? password = context.UserState.TryGetValue(FlightCallContext.ContextKey, out var c) && c is ServingContext { Caller: GatewayCaller caller }
            ? caller.Principal.Credentials?.Password
            : null;
        string redacted = secrets.Redact(ex.Status.Detail, password);
        return string.Equals(redacted, ex.Status.Detail, StringComparison.Ordinal)
            ? ex
            : new RpcException(new Status(ex.Status.StatusCode, redacted, ex), ex.Trailers); // the original stays in the server as the debug exception
    }
}
