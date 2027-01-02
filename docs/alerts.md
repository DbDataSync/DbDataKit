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
| `failed-run` | The last run of a job failed. A run that is under way says nothing; the last one that ended counts. A Runner's task is a job per deployment, so two deployments of one channel are told apart ([Deployments and the channel id](publishing.md#deployments-and-the-channel-id)). | the console (its own jobs), a Runner (its group's tasks) | |
| `late-data` | A job or dataset is overdue or behind its source. | nothing raises it yet | |
| `approvals-waiting` | A step of an agent has waited more than an hour for approval. | the console | |
| `expiring-preview` | A preview is about to expire. | nothing raises it yet | |
| `stale-link` | A link is failing for over an hour or is near its deadline, as Monitoring shows it. | the console, a Runner, a Gateway | |
| `server-down` | A server has not answered the console for two minutes, so that a quick restart is not told. | the console | |
| `unlinked-group` | A Runner or Gateway group has no partner group. | the console | |
| `certificate-expiry` | A certificate of the console or a server ends within the rule's days, or has ended. | the console | 7 |
| `old-backup` | A state backup is older than the rule's days, did not succeed, or none was taken. A service with no backup folder is left out: Monitoring shows it. | the console | twice the backup interval |

`days` is a setting of `certificate-expiry` and `old-backup`; the column shows what is used when the rule gives none.

- A suite certificate lives 30 days and renews itself with 9 left, so the default of 7 days left means renewal has been failing. A certificate from
  your own certificate authority is not renewed by the suite: give the rule as many days as your organisation needs to replace one.
- A server writes a backup every `backup_every_hours` hours (24 unless it says otherwise), so by default a backup is old after two missed ones. A
  number of days in the rule replaces that for every server.

## What the console checks

Each minute the console asks every server it manages how it is, and for the kinds that are on, its certificate, its state backup and its links. A
server that does not answer keeps what was already told of its certificate, backup and links, as severe as it was, after a restart of the console
too: silence is not a recovery. A server that answers in a form the console cannot read gets an alert of its own, of the kind that was asked about:
"Workshop answered about its backup in a form the console cannot read, so it is not checked." The console's log says why, what was told of that
server stays, and the other servers are checked as usual.

A Runner and a Gateway raise their own `policy` and `renewal` links to the console, so the console does not raise those two for them. It raises every
other link of theirs (a vault, a host), and all links of a Workspace, which has no outbox. This holds while a server cannot send its `policy` or
`renewal` rule too: the console raises no alert in its place, and the Alerts tab says why the server cannot send.

## What a Runner and a Gateway keep

An alert is raised as close to its source as possible: a Runner knows that its task failed, and it can say so while the console is down. Rules are
still set in one place, the Delivery page, and every Runner and Gateway gets the same ones. The console gives each what it needs to send:

| What | How it gets there |
| --- | --- |
| The rules that are on and that the server raises: `failed-run` and `stale-link` for a Runner, `stale-link` for a Gateway. | `alerting/alerts.yml` in the server's configuration folder ([the servers' configuration](../DbDataKit/README.md#the-servers-configuration)). |
| The delivery channels those rules name, each with the entry of the release channel the rule is sent in. | `alerting/bindings.yml` in the same folder. |
| The connections of those channels, and the vault connections they read. | The [connection hand-over](channel-bindings.md#the-runner-what-it-keeps-and-how-the-console-hands-it-a-connection), `connection-copies`, which the console runs itself. |

While no rule of a server's kinds is on, it has no folder and sends nothing.

A channel that a Runner's or a Gateway's alert rule names holds `vault:` references only, in a zone those servers can read. A `secret:` or `env:`
reference would read what that server keeps under the same name, which could be an unrelated credential. The server connects to the mail server or
webhook itself, so its own outbound list must allow that address ([`runner.yaml`](../DbDataRunner/README.md#the-groups-settings), the Gateway's
Settings page).

A rule with a channel is left out of a server's copy, and so is not sent by that server, when:

- the channel is not bound in the rule's release channel;
- the server does not serve that release channel (a Runner group serves the channels its `runner.yaml` names, and every channel when it names none);
- the channel's connection holds a reference that is not a `vault:` reference.

The console sends a connection again when its file changes. A copy that a package slot also uses is left as it is, because a running package changes
only when a person sends it: press **Send again** on the Bindings page. A copy stays on a server after its rule is turned off, and no screen removes it.

The tab Alerts shows for each Runner and Gateway whether it can send its alerts, and if not why: a rule left out, a server that does not answer or
holds an older configuration, a connection it lacks or holds an older copy of, a reference it cannot read, or an address its outbound list refuses.

Example: an administrator turns `failed-run` on with the channel `ops-mail` and `ana@example.com`. The console writes `alerting/` into each Runner's
folder and hands each Runner a copy of the mail connection, whose password is `vault:team/mail#password`. A task fails while the console is stopped,
and the Runner's group sends Ana the message.

Each Runner and Gateway instance raises its own links. The group's failed runs are raised by one instance, the running one that started first. The
alert messages go through the group's outbox (the `delivery` module of its state), and the server's sender takes only those.
