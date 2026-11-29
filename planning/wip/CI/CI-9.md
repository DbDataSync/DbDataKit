# CI-9 work in progress

Fixing the seven flakes `docs/ci-flakes.md` lists with "fix task: CI-9" (owner, 2026-11-29: "Yes, fix the flakes").

## Built so far

1. `SyncOnRunnerLoadsTests`: the kill takes only the top of each task process tree and tolerates a process that ended (code pushed; not yet looped:
   needs the Servers suite's programs and both engines).
2. Gateway port clash: `TestPorts.Free()` for every Gateway test (looped 20 times, entry updated).
3. Runner scheduler claim test: ticks wait as long as each tick took (looped 20 times on Linux, entry updated).
4. Gateway install button: `ConfigFileReplace.Replace` for every Gateway configuration write (install tests looped 20 times, entry updated).
5. Federation sign-in (Windows): the token endpoint reads its form asynchronously, the console test process raises the thread-pool minimum
   (in progress).
6. Relay viewer test (Windows): the fake runner answers the console's trust pass (in progress).

## Not built

7. `workspace-publish.spec.ts:130` preview write 401: cause not found yet.

## Open questions

None.

## Defaults taken

None.
