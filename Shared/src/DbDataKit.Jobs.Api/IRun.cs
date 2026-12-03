using Microsoft.Extensions.Logging;

namespace DbDataKit.Jobs;

/// <summary>The few things of a run that the job does not type itself: who the run is, its log, its lineage and whether it is a dry run.</summary>
public interface IRun
{
    Guid Id { get; }

    /// <summary>The attempt number, 1 for the first run of an attempt chain.</summary>
    int Attempt { get; }

    string Channel { get; }

    string Package { get; }

    /// <summary>The task's name.</summary>
    string Task { get; }

    /// <summary>The run's log: lines go to the run's log on the Runner, with secrets redacted.</summary>
    ILogger Log { get; }

    /// <summary>What this job reads and writes, for lineage. Sent to the Runner one way; the job does not wait for it.</summary>
    void Lineage(IEnumerable<string> reads, IEnumerable<string> writes);

    /// <summary>
    /// True when this run is a dry run (<c>tasks run --dry-run</c>): it reads the outside system and writes nothing. The run's own services already behave (progress is not saved, the file ledger and the inbox
    /// are not changed, a refused record is listed instead of kept); a job gives its own clients the same word.
    /// </summary>
    bool DryRun { get; }

    /// <summary>Says in the run's log what a dry run would have sent or written (nothing is written by this call but the log line); a job calls it where it skips a write because <see cref="DryRun"/> is true.</summary>
    void WouldDo(string what);
}
