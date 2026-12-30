# DbDataKit.Jobs.Api

The services a running job calls on the Runner, as interfaces, plain records, enums and plain exception classes. `DbDataKit.Jobs` implements
them and hands them to a job as members of `RunnerJob`. A library that a job calls can take these interfaces, and its own tests can fake them,
without referencing `DbDataKit.Jobs` or the Runner.

The package references the .NET framework and `Microsoft.Extensions.Logging.Abstractions` only, because the run's log is an `ILogger`. Library
code that logs through `ILogger` takes `Run.Log` as it is. A test in `DbDataKit.Jobs.Api.Tests` fails in each of these cases:

- The project gains another reference.
- A public type is not an interface, a record, an enum or an exception class with only constructors and read-only properties.
- A public type is outside the namespace `DbDataKit.Jobs.Api`.

Every type is in the namespace `DbDataKit.Jobs.Api`. A job file starts with both namespaces:

```csharp
using DbDataKit.Jobs;      // RunnerJob, Progress, Slots, Step.Value, Unit.Of, the attributes
using DbDataKit.Jobs.Api;  // IRun, the services, the step and unit definitions, Counter, the exceptions
```

A csx integration in the Workspace gets both namespaces without a `using`.

## The services

| Interface | What it does | The job's member |
| --- | --- | --- |
| `IRun` | The run's id, attempt, channel, package and task; its log; lineage; whether it is a dry run, and `WouldDo` for the log line a dry run writes in place of a write. The calls a job makes on its run: steps, units, counts, the status line, the answer, refused records and saving progress | `Run`, and the short forms `Step`, `ForEachAsync`, `Count`, `Status`, `AnswerAsync`, `RejectAsync` and `SaveProgressAsync` |
| `IStepCall<TOut>`, `IValueRunner<TOut>` | A value step's call: choose what a crash in the middle means (`Repeatable`, `Ask` or `Check`), then `RunAsync` | `Step(step, input)` |
| `IStreamStepCall`, `IStreamRunner`, `IPayload` | A streaming step's call, and the payload it writes and reads back | `Step(step, input)` |
| `IFileLedger`, `IFileClaim` | Claims a file by its content hash on a connection, so a file that arrives twice is processed once; marks it processed | `Files` |
| `IInbox<T>`, `IInboxItem<T>` | Takes the next item the Runner received for the task, parsed as `T`; completes or rejects it | `Inbox<T>()` |
| `IWorkQueue` | Queues, claims, starts, finishes and releases the task's own items of work that outlive a process; reads the queue's state | `Work` |
| `IRemoteTrackingCopy` | The Runner's copy of Build's tracking for the connections the run holds | `Tracking` |
| `IRunAgents`, `IModelConnection` | The agents and skills the run was given (the active versions its package depends on in the channel) and their files; opens the model the Runner holds for an agent, whose calls the Runner makes and records; keeps an evaluation's result for the Runner's built-in package. `DbDataKit.Agents.Runner` runs an agent over it ([docs/agent-tools.md](../../../docs/agent-tools.md#unattended-agents-on-a-runner)) | `Agents` |
| `IQualityResults` | Reads the baselines of data quality checks and records their results in the Runner's quality module, under the run's id | `Quality` |

The records and enums these pass are in the package too:

- the step and unit definitions `ValueStep<TIn, TOut>`, `StreamStep<TIn>` and `Unit<T>`, with `Counter`, `UnitOptions` and `OnFailure`;
- the work queue's `RunnerWorkItem`, `WorkFinish`, `WorkSubject` and `WorkSnapshot`;
- the tracking copy's `TrackingStream`, `TrackingRow`, `TrackingPosition`, `TrackingDivergence` and `TrackingCopyState`;
- the quality results' `CheckResultRecord`, `CheckStatusRow` and `CheckOutcome`.

`DbDataKit.State` uses the same tracking and quality records for its own stores.

## The exceptions a job sees

| Exception | When it is thrown |
| --- | --- |
| `TaskFailureException` | A job throws it to say whether its failure is worth a retry: `TaskFailureKind.Temporary` or `TaskFailureKind.Permanent`, with the record it failed on as `Item` |
| `UnitFailedException` | `ForEachAsync` with `OnFailure.Stop` throws it at the first unit that fails; `Unit` is the unit's name and `Item` its key |
| `ProgressConflictException` | `SaveProgressAsync` throws it when another run moved a checkpoint first; the job stops, and the run is recorded `Stopped` |
| `WorkNotOwnedException` | The Runner refused a work queue call for an item of another task |

## Examples

A helper that copies new files takes the ledger as an interface, and its test passes a fake.

```csharp
using DbDataKit.Jobs.Api;

public static async Task<int> CopyNewAsync(IFileLedger ledger, IEnumerable<RemoteFile> files, CancellationToken ct)
{
    var copied = 0;
    foreach (var file in files)
    {
        if (await ledger.ClaimAsync("supplier", file.Path, file.Size, file.Modified, file.Sha256, ct) is not { } claim) continue;
        // ... copy the file ...
        await claim.CompleteAsync(ct: ct);
        copied++;
    }
    return copied;
}
```

In a job, `await CopyNewAsync(Files, listing, ct)` passes the job's own ledger.

A helper that loads pages, counts their rows and saves progress after each one takes the run:

```csharp
using DbDataKit.Jobs.Api;

public static async Task LoadPagesAsync(IRun run, Counter rows, IAsyncEnumerable<Page> pages, CancellationToken ct)
{
    await foreach (var page in pages.WithCancellation(ct))
    {
        // ... write the page ...
        run.Count(rows, page.Rows.Count);
        run.Status($"loaded up to {page.Last}");
        await run.SaveProgressAsync(ct);
    }
}
```

In a job, `await LoadPagesAsync(Run, OrdersCounters.Rows, pages, ct)` passes the job's own run.

## Versions

The interfaces change in place while the suite is before its first stable release. Rebuild a package against the current packages when they change.
