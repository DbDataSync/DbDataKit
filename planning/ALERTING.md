# ALERTING: alerts from the console and from each service

## Goal

A person hears about what went wrong without watching a screen: failed runs of Runner tasks, failed checks, approvals waiting, previews about to expire,
late data, a server that stopped answering, and a service whose console has not checked in for a while. The console checks the whole suite (it is the
least likely to be overloaded and the only place that sees every server); each service can raise its own alerts. Each alert is raised as close to its source as possible
(`docs/alerts.md`).

## What exists today

- `docs/alerts.md`: the alert kinds, what the console checks, and what a Runner and a Gateway raise themselves.
- `ConsoleQualityAlerts` (a `BackgroundService`) reads the quality overview through the relay as the signed-in person; a background pass has nobody,
  so it sends nothing (quality alerts are paused, owner, 2026-11-16).
- Each server evaluates its own health rules and keeps its own notifications (`DbDataKit.Monitoring`); the console shows them and raises alerts from their links (`docs/alerts.md`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ALERTING-3 | Resume quality alerts: the Runner raises them, as it raises failed runs (`docs/alerts.md`); the setup checklist's `quality-alerts` step comes back | none | M | a failing check on a joined Runner sends one alert, with the console down; the checklist step is offered again |
| ALERTING-6 | The remaining alert sources: expiring previews, late datasets | none | M | one test per source with a fake clock: each sends once per cool-down and names the object |

## Proposed decisions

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
