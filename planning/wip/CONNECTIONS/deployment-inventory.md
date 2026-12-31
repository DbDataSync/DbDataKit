# How connections, bindings and definitions reach a server today

**Working notes, not a design.** Nothing here is ready to build. No task or proposal comes from this file until the owner asks for one.

Sections 1 to 6 were read from the code and docs on `dev` at `25922aa71`; sections 8 to 11 at `9804c109c`. Nothing was run. This is a working note for a discussion, not a plan.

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

Sync's own connection files inside a package, subscriptions' delivery, how an agent's model connection is meant to reach a Runner (AGENTS-6), and whether a Runner refuses a binding to an unknown name.

## 7. What the options will have to settle

1. Is a binding part of a version (rolls forward and back with it), or a property of the channel?
2. What is the unit of a deploy: one definition, or a named set with its bindings and connections?
3. Does a connection change ever take effect without someone choosing to send it?
4. During a cutover, what happens to runs in flight and to work that starts halfway?

## 8. Deploys as they stand

A **deploy** is one build of one Workspace project sent to one server (`ConsoleDeploys`, the `deploys` module).

- **Record.** One row per item of the build: project, workspace, build, target, channel, version, mode, signature, build record, who, when, outcome. Refusals are kept too. There is no column for the bindings it set.
- **Not a unit.** A Build project's refresh package and its operations package are two deploys. If the second is refused, the first stays.
- **Preflight.** Only this path runs it: a package served in production is staged, checked, then activated.
- **Runs hang off deploys.** The Workspace's Runs, Deploy and Provisioning tabs act on the newest deploy of the draft that a Runner took.
- **Only builds.** Something published another way (a screen, a command line, a release) has no deploy record.

## 9. Releases as they stand

A **release** is an ordered list of promotions with one approval (`ConsoleReleases`, `Releases.cs`).

- **An item** is: product, target server, kind, name, version, from channel, to channel, and optionally a source server.
- **States:** draft, approved, running, stopped, succeeded, abandoned. Items run in order and the first failure stops it. **Resume** continues from there.
- **No way back.** Finished items stay done. A release does not record what each channel served before.
- **No bindings or connections.** The promotion it sends has none, so the target must already be bound.
- **No preflight.** Neither the release nor the promotion code runs it, so a package a release serves in production is not checked first.
- **No deploy record.** The Runs tabs don't see a version that a release promoted.
- **Agents.** A version with an evaluation warning fails its item, since a release cannot confirm it.
- **Trusted code.** Approving a release approves each action version. App approvals are not moved.
- **Kinds.** Runner packages, and every Gateway kind except `app-instance` and `app-approval`.

## 10. Apps and app instances

An app has two parts that move differently.

| | App version | App instance |
| --- | --- | --- |
| Holds | code, manifest | name, app, channel, version pin, settings, **data bindings**, preview of |
| Scope | a Gateway group, published per channel | one Gateway group; its name is unique there |
| Binding | declares the Store models it uses | model to **data copy** name (`default` if unset), or a preview binding |
| History | numbered versions | saved as a definition; a save takes effect at once |
| Moved by a release | yes | **no**: its host names and sign-in clients belong to the group |

- **An instance follows its channel unless pinned.** Publishing or promoting an app version moves every unpinned instance of that channel at once.
- **A deploy of an app goes straight to production** (`PUT /api/v1/apps/{name}`), whatever channel the request names. The exception is a preview, which goes to a non-production channel with an instance pinned to it. The app call takes no signature or build record.
- **A trusted app also needs an approval** for its exact bytes, per group. A release does not carry it, so the target group approves separately.
- **Instance bindings are not channel bindings.** They name a copy of data, not a connection, and the channel does not change what they write. An instance in `test` can write production's data, with a warning.
- **Host names** are a separate file of the Gateway's configuration folder (`gateway/host-bindings.yaml`), naming instances.

## 11. What this adds for the design

1. **Three records of "what went where"** that don't know about each other: deploys, releases, and each target's own definition events.
2. **Three meanings of "binding":** a Runner or Gateway slot per channel, a console delivery or model slot per channel, and an instance's model to data copy.
3. **Two meanings of "instance of a thing in a channel":** an app instance is a named object with its own settings; a Runner package has exactly one per channel and group. A deployment design has to say whether packages get named instances too.
4. **Apps are the furthest from the common path:** their own publish route, no staging on deploy, approvals and instances outside releases.
5. **Releases are the closest thing to a deployment** but lack bindings, connections, a switch at one moment, and rollback.

## 12. App instances and model instances

Two different things are called an instance.

| | App instance | Model instance (copy) |
| --- | --- | --- |
| Is | one publication of an app: name, channel, pin, settings, roles, address | one set of a Store model's data |
| Declared by | saving an `app-instance` definition | the model's `storage.instances`: `schema` or `connection` (separate tables), or `column` (shared tables, `_instance` in every key) |
| Link | an app instance binds each model to a copy name (`default` if unset) | |

Built: the model format, the tables of each mode (`ModelStorage`, `ModelWriter`), and copy registration and routes in `DbDataStore.Server`, which only its tests reference.
Not built: a Gateway serves only the `default` copy (`GatewayStoreManagement`), and refuses an app bound to another (`GroupAppData.CopyProblem`). A model with instances cannot be published to a group (`docs/apps.md`). Shared entities in `column` mode, and tokens scoped to one instance, are also open. MASTERDATA-4 covers all of this.

## 13. Corrections from the second search

These replace what the sections above say.

- **Bindings:** migration 8 dropped the `definition_binding` table. Bindings are kept only in `bindings.yaml` files, the server's and the console's copy (sections 1, 3 and 4).
- **Preflight:** moving a channel orphan into production also runs it. Releases still don't (section 8).
- **Releases and agents:** a release cannot hold an agent, so the evaluation warning case cannot happen (section 9).
- **Atomic moves:** `PromoteWithDependencies` and `RollbackWithDependencies` already move several definitions at once within one group and channel (section 4).
- **Keys:** a version is filed by kind, name and number; the channel keys what is served and staged (section 7).
