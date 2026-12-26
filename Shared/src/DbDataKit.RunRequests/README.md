# DbDataKit.RunRequests

How a Gateway group asks its linked Runner group to run a task, and waits for the answer (`docs/suite-trust.md`, "A Gateway group asks its Runner
group to run a task").

- **`RunRequestOutbox`**: the Gateway's outbox. `Submit` writes a request to the Gateway's state and returns; `RequestAsync` writes it and waits up to
  `RunRequestProtocol.Wait` (10 seconds) for the run to end, then answers with where it is (`RunRequestStatus`). `RunAsync` is the sender the Gateway
  runs in the background, and `StatusAsync` reads a request again later.
- **Storage.** The outbox is the shared work queue of the `scheduling` module (`ModuleWorkQueueStore` in `DbDataKit.Scheduling`), one owner per
  Gateway group (`run-requests/<group>`), each request an item whose run id is the request's id. The queue already gives what an outbox needs: one
  sender holds an item under a lease, a wait before the next try (`available_at`), and finished items removed by the state's retention. The
  delivery outbox (`DeliveryStore`, `DbDataKit.Delivery`) has the same shape for messages; its rows have a channel, recipients and bodies, so a run
  request is not one of them.
- **Waiting while the Runner group is away.** A request that cannot be delivered stays in the outbox and is sent again after 1, 2, 4 seconds and on,
  up to 30 seconds between tries: the Runner group cannot be reached, the Gateway group is linked with none, the policy refuses the call (an
  administrator adds the rule), or the task is busy and takes one run at a time (sent again after 2 seconds). Any other answer also waits.
  `RunRequestStatus.Waits` says which of these it is (`RunRequestWait`). A refusal of the request itself (no such task, a task that changes table
  structure) ends it, with the Runner's words.
- **Expiry.** A request the Runner group has not taken within `RunRequestProtocol.Expiry` (one hour) expires: it reads as `Expired` at once, the
  sender's next pass takes it out of the outbox without sending it, and the Gateway writes `run-request.expired` to its audit. A click made long ago
  never starts a task when the Runner group comes back.
- **Runs once.** The Runner runs a request under its id. A request delivered twice, or sent again by a caller with the same idempotency key
  (`RunRequestProtocol.IdOf`), is the same run.
- **The call.** `RunnerCalls.Handler` calls the Runner group with the Gateway's suite certificate, takes only a Runner of the linked group, checks
  each connection against the Gateway's outbound list, and goes to an instance of the group that answers (`GroupAddressHandler`). `RunnerLink` is the
  group as `gateway/link.yaml` names it.
- **The wire.** `RunRequestProtocol` has the Runner's routes (`POST /api/v1/run-requests`, `GET /api/v1/run-requests/{id}`, in its area `runs` for
  trusted suite peers), their words and the limits of a request.

Example: a person presses "Re-send invoice" on an app screen while the Runner group is being upgraded. The request waits in the outbox; after 10
seconds the popup says the Runner group cannot be reached and the task runs when it is back, and shows the request's id and **Check again**. The
Runner group comes back within the hour, the sender delivers the request, and the run is queued ahead of the scheduled runs; **Check again** shows
the outcome once the run has ended. Had the Runner group stayed away for more than an hour, **Check again** would say the request expired and the
task was not run.
