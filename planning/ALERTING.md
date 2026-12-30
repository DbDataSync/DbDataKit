# ALERTING: alerts from the console and from each service

## Goal

A person hears about what went wrong without watching a screen: failed runs of Runner tasks, failed checks, approvals waiting, previews about to expire,
late data, a server that stopped answering, and a service whose console has not checked in for a while. The console checks the whole suite (it is the
least likely to be overloaded and the only place that sees every server); each service can raise its own alerts. Where each alert is raised is a proposed
decision, not settled.

## What exists today

- `docs/alerts.md`: the alert kinds, what the console checks, and what a Runner and a Gateway raise themselves.
- `ConsoleQualityAlerts` (a `BackgroundService`) reads the quality overview through the relay as the signed-in person; a background pass has nobody,
  so it sends nothing (quality alerts are paused, owner, 2026-11-16).
- Each server evaluates its own health rules and keeps its own notifications (`DbDataKit.Monitoring`); the console only shows them.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ALERTING-3 | Resume quality alerts: the Runner raises them, as it raises failed runs (`docs/alerts.md`); the setup checklist's `quality-alerts` step comes back | none | M | a failing check on a joined Runner sends one alert, with the console down; the checklist step is offered again |
| ALERTING-6 | The remaining alert sources: approvals waiting, expiring previews, late datasets | none | M | one test per source with a fake clock: each sends once per cool-down and names the object |

## Proposed decisions

### ALERTING-P1: where a Runner's and a Gateway's alert settings come from

An administrator turns `failed-run` on with the channel `ops-mail`. The console is then stopped and a task of the Runner group `night` fails. For the
Runner to send the message it must already hold the rule, the channel and the connection.

- (a) Built: the console copies the rules that are on, their channels and connections into each server's configuration folder (`alerting/`), as it
  copies the channels list. One place to set up alerts, the Delivery page. Every Runner and Gateway receives the connection's definition (addresses and
  secret references, no values), each must be able to read the referenced secrets, and each needs the address on its outbound list. All server groups
  get the same rules.
- (b) Each server group has its own `alerts.yml` and delivery bindings, edited on a new card of the Runner's and the Gateway's screens. A group can
  alert other people than another, and nothing is copied that the group did not choose. An administrator sets up the same alert once per group, and two
  new editor screens are needed.

Recommendation: (a). Alerts are set once, and nothing is sent or copied until an administrator turns a rule on.

**Answered by the owner (2026-12-29): (a), with the review's fixes, built before this merges.** Alerts are raised as close to their source as
possible. The fixes, from the review of this branch:
- reuse the console's existing connection hand-over (`connection-copies`, `docs/channel-bindings.md`) instead of a second copy, and change
  `docs/channel-bindings.md` (the hand-over is "the only way"; Gateway and console "share no connection") and `DbDataKit/README.md` ("copies no
  connection") to say what is true;
- a channel a server's rule names holds `vault:` references only; a `secret:` or `env:` reference is refused or flagged when copied (a Runner
  resolving `secret:` against its own store could send an unrelated credential);
- copy only the channels each group serves, not every release channel's connection;
- the Alerts tab shows per server whether its copy is usable (a reference that does not resolve, a refused outbound address, an unbound channel)
  and when a server runs on an old copy; a rule whose channel is not bound is not copied;
- `old-backup` defaults to twice the server's `backup_every_hours`; `certificate-expiry` derives from `SuiteRenewBeforeDays`, and says what it
  means for enterprise certificates; the "restart takes less than 2 minutes" claim is softened; a kept alert keeps its severity while its server
  is silent;
- `docs/alerts.md` and the release note: "A channel that a Runner's or a Gateway's alert rule names holds `vault:` references only, in a zone
  those servers can read."; `DbDataKit/README.md` lists `alerting/` in each server's configuration folder; ALERTING-6 reads "The remaining alert
  sources: expiring previews, late datasets".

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
