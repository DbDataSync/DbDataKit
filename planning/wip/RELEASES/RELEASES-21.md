# RELEASES-21 (work in progress)

Built: the protocol call `StartTask`, `Run.StartTaskAsync` in DbDataKit.Jobs, the check against the calling package's `rendered/replications.json`
(`ReplicationStarts` in DbDataKit.Build.Models), the scheduler's start, wait, lent slot, cancel and chain guard, the parent on the run record and in
`run show`, the run list and the Runner's run detail.

Not yet: the tests, the docs (`docs/channel-bindings.md`, the Runner README), the release note.

Choices:
- Only a run in a process of its own gets the call; a run with hosted connections (the sandbox, or its no-sandbox fallback) is refused.
- A start while the task is queued or running waits for that run's end, then starts its own pass (RELEASES-23 needs it).
