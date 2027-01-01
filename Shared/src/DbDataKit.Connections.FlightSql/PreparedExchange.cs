using Apache.Arrow;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Client;
using Apache.Arrow.Flight.Sql;
using Apache.Arrow.Flight.Sql.Client;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace DbDataKit.Connections.FlightSql;

/// <summary>
/// A server-side prepared statement: its opaque handle, and the schema of its rows when the server said it.
/// <para>
/// The exchange is made from the protocol's own messages (the <c>CreatePreparedStatement</c> and <c>ClosePreparedStatement</c> actions, a DoPut of the parameters, a FlightInfo for the handle) instead of with the library's
/// <c>PreparedStatement</c>, which refuses a server that leaves the dataset or the parameter schema empty (the protocol allows it, and a gateway may well do it) and holds the handle as UTF-8 text.
/// </para>
/// </summary>
public sealed class PreparedHandle(FlightSqlClient client, FlightClient flight, ByteString handle, Schema? datasetSchema)
{
    public ByteString Handle { get; } = handle;

    public Schema? DatasetSchema { get; } = datasetSchema;

    public static async Task<PreparedHandle> CreateAsync(FlightSqlConnection connection, string sql, FlightCallOptions options, CancellationToken ct)
    {
        var client = connection.Client;
        var action = new FlightAction("CreatePreparedStatement", Any.Pack(new Arrow.Flight.Protocol.Sql.ActionCreatePreparedStatementRequest { Query = sql }).ToByteString());
        Arrow.Flight.Protocol.Sql.ActionCreatePreparedStatementResult? created = null;
        await foreach (var result in client.DoActionAsync(action, options, ct).ConfigureAwait(false))
            created ??= Any.Parser.ParseFrom(result.Body).Unpack<Arrow.Flight.Protocol.Sql.ActionCreatePreparedStatementResult>();
        if (created is null || created.PreparedStatementHandle.IsEmpty) throw new InvalidOperationException("The Flight SQL server returned no prepared statement.");
        var schema = created.DatasetSchema.IsEmpty ? null : SchemaExtensions.DeserializeSchema(new ReadOnlyMemory<byte>(created.DatasetSchema.ToByteArray()));
        return new PreparedHandle(client, connection.Flight, created.PreparedStatementHandle, schema);
    }

    /// <summary>Sends the parameters (a one-row batch, a column per marker) and asks for the statement's FlightInfo.</summary>
    public async Task<FlightInfo> BindAndExecuteAsync(RecordBatch parameters, FlightCallOptions options, CancellationToken ct)
    {
        var descriptor = FlightDescriptor.CreateCommandDescriptor(Any.Pack(new Arrow.Flight.Protocol.Sql.CommandPreparedStatementQuery { PreparedStatementHandle = Handle }).ToByteArray());
        await PutAsync(descriptor, parameters, options, ct).ConfigureAwait(false);
        return await client.GetFlightInfoAsync(descriptor, options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The DoPut of the parameters. The server's answer is read while the parameters are written: a server that does not take them (or does not
    /// offer DoPut) answers before it has read them, and the write then either waits on the connection's flow control for good (a batch larger
    /// than the server's receive window) or fails with a cancellation that hides the answer. The server's own status is what the caller sees,
    /// so a refusal is the refusal it is (gRPC <c>Unimplemented</c>). Ending the call does not always stop such a write (nothing grants it more
    /// window once the server has answered), so the write is waited for only briefly and then left to fail when the connection closes.
    /// </summary>
    private async Task PutAsync(FlightDescriptor descriptor, RecordBatch parameters, FlightCallOptions options, CancellationToken ct)
    {
        using var call = flight.StartPut(descriptor, options.Headers, deadline: null, ct);
        var answer = ReadAnswerAsync(call.ResponseStream, ct);
        var write = WriteAsync(call.RequestStream, parameters);
        if (await Task.WhenAny(write, answer).ConfigureAwait(false) == answer)
        {
            if (answer.IsFaulted) call.Dispose();     // the server has ended the call: stop the write
            if (await Task.WhenAny(write, Task.Delay(EndedCallWriteWait, ct)).ConfigureAwait(false) != write)
            {
                ct.ThrowIfCancellationRequested();
                _ = write.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                await answer.ConfigureAwait(false);     // the server's refusal, when that is how it ended the call
                return;
            }

            if (answer.IsFaulted)
            {
                Exception? stopped = null;
                try { await write.ConfigureAwait(false); }
                catch (Exception ex) { stopped = ex; }
                throw stopped is null ? answer.Exception!.InnerException! : new AggregateException("The server ended the DoPut of the parameters before it read them: its answer first, then the stopped write.", answer.Exception!.InnerException!, stopped);
            }
        }

        try
        {
            await write.ConfigureAwait(false);
        }
        catch (Exception failed) when (!ct.IsCancellationRequested)
        {
            try { await answer.ConfigureAwait(false); }
            catch (RpcException refused) when (refused.StatusCode != StatusCode.Cancelled)
            {
                throw new AggregateException("The server ended the DoPut of the parameters before it read them: its answer first, then the failed write.", refused, failed);
            }

            throw;
        }

        await answer.ConfigureAwait(false);
    }

    /// <summary>How long the write of the parameters may still take once the server has ended the call.</summary>
    private static readonly TimeSpan EndedCallWriteWait = TimeSpan.FromSeconds(2);

    private static async Task WriteAsync(FlightClientRecordBatchStreamWriter request, RecordBatch parameters)
    {
        await request.WriteAsync(parameters).ConfigureAwait(false);
        await request.CompleteAsync().ConfigureAwait(false);
    }

    private static async Task ReadAnswerAsync(IAsyncStreamReader<FlightPutResult> response, CancellationToken ct)
    {
        while (await response.MoveNext(ct).ConfigureAwait(false)) { /* a put result per batch; none is used */ }
    }

    /// <summary>Releases the statement on the server; one that cannot be released goes with the connection.</summary>
    public async Task CloseQuietlyAsync(FlightCallOptions options)
    {
        try
        {
            var action = new FlightAction("ClosePreparedStatement", Any.Pack(new Arrow.Flight.Protocol.Sql.ActionClosePreparedStatementRequest { PreparedStatementHandle = Handle }).ToByteString());
            await foreach (var _ in client.DoActionAsync(action, options, CancellationToken.None).ConfigureAwait(false)) { /* no result */ }
        }
        catch (Exception) { /* the statement is gone with the connection */ }
    }
}
