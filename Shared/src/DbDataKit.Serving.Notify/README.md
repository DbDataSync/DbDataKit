# DbDataKit.Serving.Notify

The producer side of the serving group's result cache (plan 24a UC13, QU8). A product server that finished loading, replicating, running or writing a
dataset tells the Gateway groups it is linked with, so they clear the cache entries that read it; the Gateway's side is
`POST /api/v1/cache/changed` (see `docs/serving-layer.md`, "The result cache").

- **`DataChangeNotifier`** (`IDataChangeNotifier.Publish(changes)`): sends `data.changed/1` (`DataChangedMessage`: dataset, product, run, at; never row data)
  to every link with `only_if_served`, so a Gateway whose lineage graph does not know the dataset does nothing (and says `served: false`) instead of
  clearing its whole cache. With no link it sends nothing.
- **Who calls.** A completion has no person, so the server calls as itself: `GatewayCalls.Handler` presents its suite certificate over mutual TLS, takes
  only a Gateway of the link's group, and sends no token. The Gateway lets the call into its `data` area when the trust policy has a rule for the
  server's group, and records it as the server with the Publisher role (`docs/suite-trust.md`).
- **Failure never fails a run.** Delivery is in the background; a call that can pass (Gateway down, timeout, 5xx, 429) is tried once more after
  `RetryAfter` (30 s), a refusal is not retried; either is a log warning and a counter (`Stats`: sent, not served, retried, failed, the last failure).
- **Links.** `GatewayLink` is a Gateway group's address and group name; `GatewayLinkList` reads them from a setting of the server's group (`gateways` in
  the Runner's `runner.yaml`, entries such as `gateway/edge https://gw.example.com:7810`), which the console writes when it links the Runner group with a Gateway group (by default at their first join, or `server link`). `GatewayLinkApi`
  lists them on the management API (`GET /api/v1/gateways`, viewer) with the notifier's counters.
- **Dataset names** are lineage identities (`LineageIdentity.Dataset(...).ToString()`), the names the Gateway's graph holds.

## The lineage client (plan 21 CH06)

`GatewayLineageClient` reads `GET /api/v1/lineage` from every linked Gateway group, as the server itself (the same suite certificate and policy rule as the notifier; the Gateway lets a Publisher read its graph, without the readers' names). The Store's contract step and Build's apply give the graphs to `ContractGuard.Check` (`DbDataKit.Lineage`) before they drop, rename away or retype a column, which refuses naming each published consumer and its channel. A group that does not answer is in `Unreachable`, never skipped, so the step is refused until a person names it; with no pairing the answer is empty.
