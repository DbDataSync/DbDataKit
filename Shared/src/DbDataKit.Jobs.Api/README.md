# DbDataKit.Jobs.Api

The services a running job calls on the Runner, as interfaces and plain records. `DbDataKit.Jobs` implements them and hands them to a job as
members of `RunnerJob`. A library that a job calls can take these interfaces, and its own tests can fake them, without referencing
`DbDataKit.Jobs` or the Runner.

The package references the .NET framework and `Microsoft.Extensions.Logging.Abstractions` only, because the run's log is an `ILogger`. A test in
`DbDataKit.Jobs.Api.Tests` fails when the project gains another reference, or a public type that is not an interface, a record or an enum.

| Interface | What it does | The job's member |
| --- | --- | --- |
| `IRun` | The run's id, attempt, channel, package and task; its log; lineage; whether it is a dry run, and `WouldDo` for the log line a dry run writes in place of a write | `Run` |
| `IFileLedger`, `IFileClaim` | Claims a file by its content hash on a connection, so a file that arrives twice is processed once; marks it processed | `Files` |
| `IInbox<T>`, `IInboxItem<T>` | Takes the next item the Runner received for the task, parsed as `T`; completes or rejects it | `Inbox<T>()` |
| `IWorkQueue` | Queues, claims, starts, finishes and releases the task's own items of work that outlive a process; reads the queue's state | `Work` |

The types are in the namespace `DbDataKit.Jobs`, so a job's `using DbDataKit.Jobs;` finds them.

Example: a helper that copies new files takes the ledger as an interface, and its test passes a fake.

```csharp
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

Progress, steps, units, counters, the payloads of streaming steps, Build's tracking copy and the quality results are still types of
`DbDataKit.Jobs` and `DbDataKit.State`.

The interfaces change in place while the suite is before its first stable release. Rebuild a package against the current packages when they change.
