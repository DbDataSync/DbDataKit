# TRUSTZONES-4 (work in progress; TRUSTZONES-5 follows on the same branch)

Built so far:
- `Shared/src/DbDataKit.RunRequests`: the outbox (on the scheduling work queue), the sender, the 10-second wait, the wire contract, `RunnerLink`.
- The Runner's routes `POST/GET /api/v1/run-requests` in the peer area `runs`; queued ahead of scheduled runs under the request id.
- The Gateway composes the outbox from `gateway/link.yaml` and runs the sender.

Not yet: tests, docs (suite-trust.md section), TRUSTZONES-5.

Choices:
- The outbox reuses `ModuleWorkQueueStore` (scheduling module) instead of a new table: no state migration; the Gateway gains the scheduling module.
- The request id is the Runner's run id; a request delivered twice runs once.
