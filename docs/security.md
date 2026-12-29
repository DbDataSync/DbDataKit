# Security
<!-- reviewed: 2026-11-20 -->

How the suite's design answers its main risks.

| Risk | What the suite does |
| --- | --- |
| The secrets key is lost (a disk fails, a machine is rebuilt) | Back the key up apart from the secret store. Without the key the store cannot be read. `secret export` writes every secret to a file under a passphrase, to move them to another machine. |
| Another account on the machine can read the secrets key | A service refuses to read a key file or folder that other accounts can reach; the message names the path and the command that fixes it. On Windows the key is also protected by DPAPI and an access list. In a container the key comes from the platform's secret mechanism (`secrets.keyFile` or `DBDATAKIT_SECRETS_KEY_FILE`). |
| The control service's signing key is stolen | It would act on every service that joined that control service. The key stays in the control service's protected store, the ceiling each service joined with limits what it can do, and a new key published in the trust policy cuts the old one off on every service at its next policy fetch. |
| A person writes files in the Workspace that later run | Each draft is one person's git worktree. What runs is a published version of a package, and publishing needs the publisher's role. |
| The control service holds what it needs to manage every service | The console calls each service with its suite certificate and short-lived tokens for that one service, under the role ceiling the service's join token gave. The control service does not hold a login to an external system: each service resolves its own secret references. |
| The management API weakens the Gateway | It is on a separate listener, over HTTPS with a pinned certificate. Every call carries a signed token that the Gateway checks, and the Gateway enforces the roles itself. The management code is not on the query path. |
| Two people change the same thing through two control services | Every write is checked against the version it was based on, and refused when that version changed. |
| Monitoring stops when the control service is down | Each service evaluates its own health rules and keeps its own notifications. The console only shows them. |
| The console's issuing key or policy key is stolen | Make new ones from the suite's root, which is kept sealed off the console's machine (`dbdatakit signer export-root`, then `dbdatakit signer replace-keys` with the sealed file, on that machine). The root signs a key list that names only the new keys, and the console publishes it at once. Each peer that holds the new list refuses a policy, a management key, a version and a certificate made with the old keys, the console's included, and renews its own certificate at its next check; a peer the console does not reach still takes the old keys until it learns of the list ([suite-trust.md](suite-trust.md#the-key-list)). Each OpenBao cluster's roles take only the listed issuing key after its reconciler's next pass ([vaults.md](vaults.md#when-the-suites-keys-are-replaced)). Every peer also refuses a certificate missing from the console's published list of issued certificates ([suite-trust.md](suite-trust.md#revocation)). |
| A trusted suite peer is cut off from the console and keeps rules that were removed | A peer whose copy of the policy is older than `stale_days` (7 days by default, at most 30) refuses secret reads, source reads and calls from peers until it has a newer one. Monitoring warns when a peer's link to the console has failed for an hour, and raises an error a day before that deadline. |
| A console restored from a backup admits again what was forgotten since | The console finds it was restored when a trusted suite peer proves, signed with its own certificate's key, that it holds a newer policy number than its own (a number the console passes on without that proof is not taken), and renews no certificate until a person runs `dbdatakit signer confirm-restore` on the console's machine. |
| A scheduled task runs twice | A Runner group's work queue gives one instance the lease of a due run and holds a run lock. A Build refresh started while another is running follows its `on_busy` setting. |

## When a safety rule is worth adding

A rule that refuses, warns or asks for a confirmation is added only when it stops a mistake that can actually happen, or protects something a person
does not already control. Before adding one, answer three questions:

1. **What does it stop?** Name the mistake and who makes it. "Ana runs a test against production because the channel picker chose it" names a
   mistake. "Production should be protected" does not.
2. **Does the person already have the access?** If they hold the login, the role or the file, the rule cannot keep them out. It only changes which way
   they take.
3. **What do they do when it refuses?** If the quickest way around the rule is worse than what the rule refused, do not add it.

Rules the suite keeps:

- A non-production channel never inherits production's connection for a write slot; a read slot uses production's binding unless the channel
  overrides it. A test run cannot write to production because a binding was missing.
- A read in a production channel is warned about before it starts.
- An error found by a preflight check needs a confirmation before the version is activated, and the confirmation is recorded with the person's name.
- A recording of a run's HTTP answers reaches a project only after the person who adds it has read each request and answer on the review
  screen, or in the approval of an agent's add. It is written into their draft and is not committed until they commit it. A recorded run in
  `prod` is warned about before it starts, and its review warns again
  ([Recordings of a run](integrations.md#recordings-of-a-run)).

Rules the suite does not add:

- Refusing to store a login for a production channel from the Workspace screens. A person who has production's password can store it under a
  development channel instead. The refusal changes where the login is recorded, not who can use it.
- Asking for a role on the Workspace before the console deploys a build, when the person may already publish on the Runner. A publisher who is
  refused can still upload the package's folder on the Runner's Packages screen, which skips the build record, the console's signature and the
  preflight check. The rule would push them onto the way the suite can trace least.
- The suite does not refuse or hide a feature in `prod`. Every feature of the Workspace screens works in `prod` as in any other channel. The screen
  warns before a read or a write touches production, and the target's roles decide who may. A person refused in `prod` would use the Runner's own
  screens or the database's tools instead, where the suite records less.
- Hiding a failure's full message from an administrator. They are the person who has to fix it, and without the message they guess.

Who may do what is set by the roles of each service. The roles are deliberately broad for now, and a rule does not narrow them on its own.
