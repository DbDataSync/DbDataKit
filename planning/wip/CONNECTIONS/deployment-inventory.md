# How connections, bindings and definitions reach a server today

Read from the code and docs on `dev` at `25922aa71`. Nothing was run. This is a working note for a discussion, not a plan.

## 1. What has to arrive

| Thing | Kept in | Versioned with the definition? |
| --- | --- | --- |
| Definition version (package, data source, semantic model, entity model, app, agent, action) | the target group's `definition_*` tables | it is the version |
| Binding: slot to a name, per channel, kind and definition | `definition_binding` on the target; a Runner or Gateway also has `bindings.yaml` in its configuration folder; delivery and console model slots are in the console's `bindings.yml` | **No.** One set per channel, used by whichever version runs |
| Connection for a Runner slot | a copy on the Runner (`connection_copy`, by name), or the Runner's own `connections/<name>.yaml`, which wins | **No** |
| Connection for a Gateway data source | the address is inside the `data-source` version; its secrets are slots | **Yes**, the address; no, the secrets |
| Connection for console delivery and console agents | the console's `connections/` | not deployed |
| Secret value | the target's secret store or the zone's vault | **No** |

## 2. The ways a thing gets there

| # | Path | Moves | Who starts it | Scope of one action |
| --- | --- | --- | --- | --- |
| 1 | Bindings page, a Runner slot (`ConsoleRunnerBindings`) | vault connections, then the connection copy, then the binding | administrator | one slot, several channels; production channels first |
| 2 | **Send again** (`POST api/bindings/runner/{server}/connections/{name}/send`) | one connection copy and its vault connections | administrator | one connection, one server |
| 3 | Alert copies (`ConsoleServerAlerts`) | copies, to Runners and Gateways | the console, by itself | every connection the alert rules name |
| 4 | **Configure connection / Set up for development** (`ConsoleDevelopmentLogins`, `RunnerChannelConnections`) | a login, a copy made from the draft's project file, a binding | a person in the Workspace | one slot, one channel; three calls, no rollback |
| 5 | Compare panel, **Publish** (`ConsoleBindingCompare`) | one binding, or one connection | administrator | one item |
| 6 | Deploy with `bind` (`ArtifactDeploy.PublishPackageAsync`) | bindings, then the version | whoever deploys | one definition, one channel |
| 7 | Promotion with bindings (`DefinitionPromoter`) | bindings, then the version | whoever promotes | one definition, one channel |
| 8 | Release (`ConsoleReleases`) | versions only | approver, then starter | an ordered list; stops at the first failure |
| 9 | Gateway publish (`GatewayDefinitionsPublish`) | the data source document; binds secret slots itself when allowed, after a refusal | whoever publishes | one definition |
| 10 | Gateway per-kind routes and screens (`PUT /api/v1/data-sources/{name}` and others) | a data source or model directly | administrator | one. PUBLISHING-2 removes these |
| 11 | Configuration folder send (`ConsoleConfigDistribution`) | a server's whole folder, `bindings.yaml` included | the console's pass, or a person | one server group, all files at once |
| 12 | The Runner's own screen and command line (`runner package bind`, `runner secret set`) | bindings, secrets | someone on the Runner | one server |

## 3. Where they diverge

1. **A binding changes before the version it was meant for.** Paths 6 and 7 bind first, then stage or serve. Bindings are not versioned, so the version now serving uses the new connections at its next run. A staged version, or a publish that then fails, leaves the new bindings in place.
2. **Deploy and promotion don't send connections.** `ConsoleDeploys` sends no copy. A `bind` to a console connection the Runner lacks is a binding to nothing, and the run fails.
3. **A connection copy is shared by name.** Replacing it changes every slot on that Runner group bound to that name, in every channel, at once. **Send again** does not list this as a set you choose.
4. **The same hand-over has three rules for replacing a copy:** by hand (1, 2), automatic unless a package slot uses it (3), and overwrite during set-up (4).
5. **Runner and Gateway treat a connection differently.** A Gateway's address is part of the version, so it cuts over and rolls back with it. A Runner's is outside the version, so it does neither.
6. **Three places hold a server's bindings:** the state table, the folder's `bindings.yaml`, and the console's copy of that folder. Path 11 reconciles the last two and reports conflicts.
7. **Rollback** returns the previous version, not the previous bindings or copies.

## 4. Against a cutover

The case: move a group of connections and bindings, across several definitions, at one moment.

- **No operation does it.** The widest atomic change found is several slots of one definition in one channel (`BindSlots`).
- **A release is close but not it.** It is a sequence, not a transaction, and carries no bindings or connections.
- **Path 11 can replace one server group's `bindings.yaml` whole.** It carries no copies, and there is no screen for editing that file as a set. I did not check how the state table follows such an edit.
- **Nothing holds work while you switch.** Pausing is per task; a run resolves its slots when it starts.

Your assumption that bindings deploy with their definition holds only for a Gateway data source's address. Paths 6 and 7 send them in the same request, but not as one unit.

## 5. Planning that already touches this

- `planning/CONNECTIONS.md`, "Direction": a connection can be picked or changed on whatever screen fits, and no one screen owns it. It has no task and says nothing about when a change takes effect.
- `planning/CHANNELS.md`: promotion, releases and bindings per channel.
- `planning/PUBLISHING.md`: PUBLISHING-2 removes path 10; "An approval chain across groups" is about releases.
- `docs/publishing.md`, "How channels are used": a release is deliberately not a transaction. Deploying a set as one unit would change that.

No subject I read covers deploying several definitions and their bindings as one set.

## 6. Not checked

Sync's own connection files inside a package, app instance data bindings, subscriptions' delivery, how an agent's model connection is meant to reach a Runner (AGENTS-6), and whether a Runner refuses a binding to an unknown name.

## 7. What the options will have to settle

1. Is a binding part of a version (rolls forward and back with it), or a property of the channel?
2. What is the unit of a deploy: one definition, or a named set with its bindings and connections?
3. Does a connection change ever take effect without someone choosing to send it?
4. During a cutover, what happens to runs in flight and to work that starts halfway?
