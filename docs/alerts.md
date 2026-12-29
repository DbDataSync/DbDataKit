# Alerts

The suite tells people about what went wrong: a failed run, a server that stopped answering, a certificate about to end. The console checks the whole
suite. A Runner and a Gateway also raise their own alerts, so a failed task or a lost console reaches a person while the console is down.

## The rules

Each kind of alert is off until an administrator turns it on, on the console's Delivery page, tab Alerts. A rule names a delivery channel (or none, and
the alert is shown in the notification feed), the recipients, a cool-down and a release channel. The rules are `alerts.yml`
([the delivery library](../Shared/src/DbDataKit.Delivery/README.md#alerts) has its format).

A source that starts failing is told once. While it keeps failing it is told again each time the cool-down has passed, and it is told once more when it
recovers.

| Kind | What it tells | Raised by | Days |
| --- | --- | --- | --- |
| `failed-run` | The last run of a job failed. A run that is under way says nothing; the last one that ended counts. | the console (its own jobs), a Runner (its group's tasks) | |
| `late-data` | A job or dataset is overdue or behind its source. | nothing raises it yet | |
| `approvals-waiting` | A step of an agent has waited more than an hour for approval. | the console | |
| `expiring-preview` | A preview is about to expire. | nothing raises it yet | |
| `stale-link` | A link is failing for over an hour or is near its deadline, as Monitoring shows it. | the console, a Runner, a Gateway | |
| `server-down` | A server has not answered the console for two minutes. A restart or an upgrade takes less. | the console | |
| `unlinked-group` | A Runner or Gateway group has no partner group. | the console | |
| `certificate-expiry` | A certificate of the console or a server ends within the rule's days, or has ended. | the console | 7 |
| `old-backup` | A state backup is older than the rule's days, did not succeed, or none was taken. A service with no backup folder is left out: Monitoring shows it. | the console | 2 |

`days` is a setting of `certificate-expiry` and `old-backup`; the column shows what is used when the rule gives none. A suite certificate lives 30 days
and renews itself with 9 left, so 7 days left means renewal has been failing.

## What the console checks

Each minute the console asks every server it manages how it is, and for the kinds that are on, its certificate, its state backup and its links. A
server that does not answer keeps what was already told of its certificate, backup and links: silence is not a recovery.

A Runner and a Gateway raise their own `policy` and `renewal` links to the console, so the console does not raise those two for them. It raises every
other link of theirs (a vault, a host), and all links of a Workspace, which has no outbox.

## What a Runner and a Gateway keep

The console writes a folder `alerting/` into the configuration folder of each Runner and Gateway
([the servers' configuration](../DbDataKit/README.md#the-servers-configuration)):

| File | What it holds |
| --- | --- |
| `alerting/alerts.yml` | The rules that are on and that the server raises: `failed-run` and `stale-link` for a Runner, `stale-link` for a Gateway. |
| `alerting/bindings.yml` | The delivery channels those rules name. |
| `alerting/connections/<name>.yml` | The connections of those channels. |

While no rule of a server's kinds is on, it has no folder and sends nothing. A connection's file holds secret references and never a value, and the
server resolves them:

- A `vault:` or `env:` reference works when the server can read it.
- A `secret:` reference to the console's own store does not resolve on a server. Put the secret in a vault, or set a secret of that name on the server.

The server connects to the mail server or webhook itself, so its own outbound list must allow that address
([`runner.yaml`](../DbDataRunner/README.md), the Gateway's Settings page).

Example: an administrator turns `failed-run` on with the channel `ops-mail` and `ana@example.com`. The console writes `alerting/` into each Runner's
folder. A task fails while the console is stopped, and the Runner's group sends Ana the message.

Each Runner and Gateway instance raises its own links. The group's failed runs are raised by one instance, the running one that started first. The
alert messages go through the group's outbox (the `delivery` module of its state), and the server's sender takes only those.
