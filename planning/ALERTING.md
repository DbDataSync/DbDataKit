# ALERTING: alerts from the console and from each service

## Goal

A person hears about what went wrong without watching a screen: failed runs of Runner tasks, failed checks, approvals waiting, previews about to expire,
late data, a server that stopped answering, and a service whose console has not checked in for a while. The console checks the whole suite (it is the
least likely to be overloaded and the only place that sees every server); each service can raise its own alerts. Where each alert is raised is a proposed
decision, not settled.

## What exists today

- `DbDataKit.Delivery`: the outbox, the senders (email, Teams, Slack, webhook), rules, cool-down and recovered messages (`AlertService`); delivery channels
  are connections bound per release channel.
- The console's sender (`ConsoleDelivery.cs`) runs every minute. Its sources are the console's own run history (`RunHistoryAlertSource` over
  `new RunStore(state, "console")`) and approvals of agents; since the embedded runner went, no Runner task's failure reaches it.
- `ConsoleQualityAlerts` (a `BackgroundService`) reads the quality overview through the relay as the signed-in person; a background pass has nobody,
  so it sends nothing (quality alerts are paused, owner, 2026-11-16).
- The setup checklist still offers the step `quality-alerts` (`SetupItems.cs`).
- Each server evaluates its own health rules and keeps its own notifications (`DbDataKit.Monitoring`); the console only shows them.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ALERTING-1 | Hide the `quality-alerts` setup step while quality alerts are paused (`SetupItems.Known`, the console's checklist); the alerts section of the Quality page says they are paused | none | S | `SetupItemsTests` and vitest of the checklist: no `quality-alerts` step; the Quality page shows the paused sentence |
| ALERTING-2 | Failed-run alerts for Runner tasks, raised by the Runner that ran the task, through its own outbox and the delivery channels bound on it; the Runner and the Gateway each raise TRUST-1's link-health warning through their own outbox when their link to the console goes stale (the Workspace has no outbox and needs none: a stopped Workspace stops no published work, and the console's Monitoring page shows its link); the console raises the suite-wide alerts (a service that stops answering, an unlinked group) and de-duplicates by alert key | none | M | with a fake clock on three engines: a failed Runner task sends one alert, again after the cool-down if still failing, one "recovered" when it passes; a Runner and a Gateway whose console link goes stale each write one notification and one outbox row, and a fresh policy clears it |
| ALERTING-3 | Resume quality alerts: the Runner raises them, through its own outbox and the delivery channels bound on it, as ALERTING-2's failed runs; the setup step comes back | ALERTING-1 | M | a failing check on a joined Runner sends one alert, with the console down; the checklist step is offered again |
| ALERTING-4 | The whole-suite health check on the console: a server that stops answering, a group with no linked partner, a certificate near expiry, a backup older than N days, each an alert with cool-down; a link's deadlines (a certificate's end, the policy's age, a cached secret's limit) come from TRUST-1's link health, which this check raises as alerts | none | M | a test stops a joined Runner: one alert, one "recovered" when it answers again |
| ALERTING-6 | The remaining alert sources: approvals waiting, expiring previews, late datasets | ALERTING-2 | M | one test per source with a fake clock: each sends once per cool-down and names the object |

## Open designs

### Watching the console, and a backup channel

An alert raised close to its source keeps working when another part is down, but two failures still go unheard: the console itself stops, or
the channel an alert goes to fails. To settle:

- **Who watches the console.** A Runner or a Gateway on another machine notices that the console no longer answers, or that the console's own
  alerts are failing, and alerts through its own channels. Which servers watch (one per group, or every one), how long before they alert, and how
  they avoid each sending the same alert.
- **A backup channel.** A rule names a default channel (Teams or Slack) and a backup (email). When a send on the default fails, because the
  service is down or its token expired or was revoked, the alert goes to the backup, and a further alert says the default channel is failing.
  Where the backup is named (on the rule or on the channel), and when the default is tried again.
- **Where each server's settings come from.** The copy the console hands each server (`docs/alerts.md`) carries the backup channel too, so a
  server falls back with the console stopped.

## Needs from other subjects


## Shared areas touched

- `DbDataKit.Delivery`, `DbDataKit.Monitoring`, `DbDataKit.Quality.Runner` (`IQualityAlerts`), the console's `ConsoleDelivery.cs`, `SetupItems.cs`.
- A `delivery` state module in servers that do not have one yet (`scripts/check_state_migrations.py`), `docs/ui-editors.md` (alert rules row).
