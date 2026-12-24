using System.Threading.Channels;
using DbDataKit.Secrets;
using DbDataKit.State;

namespace DbDataKit.Runner.Execution;

/// <summary>
/// Turns a task process's output lines into the run's log (plan 28a R06): each line goes through the shared redactor first (so a secret cut by the size cap is never half shown), is cut at the per-line cap, and
/// is written in order by one writer, so a chatty task never blocks on the state database and a slow database never loses the order. A run keeps at most a set number of lines; the rest are counted.
/// </summary>
internal sealed class OutputLogger
{
    private readonly RunStore _runs;
    private readonly Guid _runId;
    private readonly IRedactor? _redactor;
    private readonly int _maxChars;
    private readonly int _maxLines;
    private readonly Microsoft.Extensions.Logging.ILogger? _failureLog;
    private readonly Channel<(string Level, string Text)> _lines = Channel.CreateUnbounded<(string, string)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writer;
    private long _stdout;
    private long _stderr;
    private long _kept;
    private long _dropped;
    private long _truncated;

    public OutputLogger(RunStore runs, Guid runId, IRedactor? redactor, int maxChars, int maxLines, Microsoft.Extensions.Logging.ILogger? failureLog = null)
    {
        _failureLog = failureLog;
        _runs = runs;
        _runId = runId;
        _redactor = redactor;
        _maxChars = Math.Max(16, maxChars);
        _maxLines = Math.Max(1, maxLines);
        _writer = Task.Run(WriteAsync);
    }

    public long StdoutLines => Interlocked.Read(ref _stdout);

    public long StderrLines => Interlocked.Read(ref _stderr);

    public long DroppedLines => Interlocked.Read(ref _dropped);

    public long TruncatedLines => Interlocked.Read(ref _truncated);

    public void Stdout(string line)
    {
        Interlocked.Increment(ref _stdout);
        Add("Information", line);
    }

    public void Stderr(string line)
    {
        Interlocked.Increment(ref _stderr);
        if (line.StartsWith(DbDataKit.Runner.Protocol.RunnerProtocolNames.FailureLinePrefix, StringComparison.Ordinal)) line = KeepHostFailure(line);
        Add("Warning", line);
    }

    /// <summary>The id of the task host's own failure, kept with the run from its line on standard error; null when it reported none.</summary>
    public string? HostFailureId { get; private set; }

    /// <summary>
    /// The task host's own failure: its detail is kept with the run, redacted again with what this runner knows, and the log gets the words and the id in place of the line, since the log is read
    /// by everyone who may read the run. A line that does not hold a detail is written as it came.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a failure the task host wrote")]
    private string KeepHostFailure(string line)
    {
        var json = line[DbDataKit.Runner.Protocol.RunnerProtocolNames.FailureLinePrefix.Length..];
        if (DbDataKit.Failures.FailureDetailJson.Read(json) is not { } sent) return "[a line that named a failure of the task host was withheld: it held no failure's detail]";
        var detail = DbDataKit.Failures.FailureDetailJson.Redacted(sent, _redactor);
        if (_failureLog is not null) DbDataKit.Failures.FailureLog.Received(_failureLog, detail);
        try
        {
            if (_runs.KeepFailure(_runId, detail.Id, DbDataKit.Failures.FailureDetailJson.Write(detail), detail.At)) HostFailureId ??= detail.Id;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or IOException)
        {
            // the line still says what failed in words; the detail is lost with the database's failure
            return $"dbdatakit-taskhost: {detail.Words} (its detail could not be kept: {ex.GetType().Name})";
        }

        return $"dbdatakit-taskhost: {detail.Answer}";
    }

    private void Add(string level, string line)
    {
        if (Interlocked.Increment(ref _kept) > _maxLines)
        {
            // the first line over the cap says so, once; the rest are only counted
            if (Interlocked.Increment(ref _dropped) == 1)
                _lines.Writer.TryWrite(("Warning", $"The task wrote more than {_maxLines:N0} lines; the rest of its output is not kept in this log."));
            return;
        }

        string text;
        try
        {
            text = _redactor is null ? line : _redactor.Redact(line);
        }
        catch (Exception)
        {
            // a line that cannot be redacted is never written as it is
            text = "[a line of output was withheld: the redactor failed on it]";
        }

        if (text.Length > _maxChars)
        {
            Interlocked.Increment(ref _truncated);
            text = string.Concat(text.AsSpan(0, _maxChars), $" ... [{line.Length - _maxChars:N0} more characters not kept]");
        }

        _lines.Writer.TryWrite((level, text));
    }

    /// <summary>The executor's own line in the run's log, in order with the output.</summary>
    public void Note(string level, string message)
    {
        try
        {
            _lines.Writer.TryWrite((level, _redactor is null ? message : _redactor.Redact(message)));
        }
        catch (Exception)
        {
            _lines.Writer.TryWrite((level, "[a line was withheld: the redactor failed on it]"));
        }
    }

    /// <summary>Waits until every queued line is written.</summary>
    public async Task CompleteAsync()
    {
        _lines.Writer.TryComplete();
        await _writer.ConfigureAwait(false);
    }

    private async Task WriteAsync()
    {
        await foreach (var (level, text) in _lines.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                _runs.Log(_runId, level, text);
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or IOException)
            {
                // a log line that cannot be written is lost; the run goes on and ends with its own outcome
            }
        }
    }
}
