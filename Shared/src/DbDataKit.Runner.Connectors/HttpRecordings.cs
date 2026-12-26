using System.Text;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Jobs.Testing;
using DbDataKit.State;

namespace DbDataKit.Runner.Connectors;

/// <summary>Where the connector runtime keeps what a recorded run's HTTP slot sent and got, when the slot's connection closes.</summary>
public interface IHttpRecordingSink
{
    /// <summary>Keeps <paramref name="recording"/> for <paramref name="slot"/> of run <paramref name="runId"/>, after what the slot recorded before in the same run. <paramref name="stopped"/> says why recording stopped early.</summary>
    Task SaveAsync(Guid runId, string slot, string connection, HttpRecording recording, string? stopped, CancellationToken ct);
}

/// <summary>
/// Keeps recordings in the runner group's state (<see cref="HttpRecordingStore"/>): one <c>http-recording/1</c> file per run and slot. A slot opened twice in a run adds the second connection's exchanges after
/// the first's, so the file replays the run in order.
/// Design: docs/integrations.md#recordings-from-a-trial-run
/// </summary>
public sealed class StateHttpRecordings(StateDatabase database) : IHttpRecordingSink
{
    private readonly object _gate = new();

    public Task SaveAsync(Guid runId, string slot, string connection, HttpRecording recording, string? stopped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var store = new HttpRecordingStore(database);
        // one slot's connections of a run may close together: the earlier file is read and replaced by one at a time
        lock (_gate)
        {
            var kept = recording;
            if (store.Get(runId, slot) is { } before && store.Read(runId, slot) is { } earlier)
            {
                kept = HttpRecording.Parse(Encoding.UTF8.GetString(earlier), $"the recording of slot '{slot}'");
                foreach (var entry in recording.Entries) kept.Add(entry);
                kept.Endpoint ??= recording.Endpoint;
                kept.Channel ??= recording.Channel;
                stopped = before.Stopped ?? stopped;
            }

            store.Save(runId, slot, connection, Encoding.UTF8.GetBytes(kept.ToJson()), kept.Entries.Count, stopped);
        }

        return Task.CompletedTask;
    }
}

/// <summary>An HTTP connection whose exchanges a <see cref="HttpRecorder"/> keeps: when it closes, the recording goes to the sink.</summary>
internal sealed class RecordedHttpConnection(IHttpConnection inner, HttpRecorder recorder, Func<HttpRecorder, Task> save) : IHttpConnection
{
    public Task<HttpApiResponse> SendAsync(HttpApiRequest request, CancellationToken cancellationToken = default) => inner.SendAsync(request, cancellationToken);

    public IAsyncEnumerable<HttpApiPage> PagesAsync(string path, HttpPaging paging, IReadOnlyList<KeyValuePair<string, string?>>? query = null, string? resumeFrom = null, CancellationToken cancellationToken = default) =>
        inner.PagesAsync(path, paging, query, resumeFrom, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try { await inner.DisposeAsync().ConfigureAwait(false); }
        finally { await save(recorder).ConfigureAwait(false); }
    }
}
