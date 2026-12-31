# Review of the releases and deployments design (CONNECTIONS, commit ca010b20d)

**Working notes, not a design.** The findings of a read-only review of `specification.md`, as the reviewer reported them. Not yet acted on.

I read the code and docs at that commit and ran no tests. **[V]** means I verified the evidence in code or docs. **[I]** means I infer the consequence.

## A. Requirements that break

**1. N1 with C8/D3: a provider's cutover silently leaves its consumers on the old data.**
- **Scenario:** `reference-data-eu` cuts its connection over to a new database. The columns are identical, so P2/P3 pass. `sales-eu` had its physical names and connection filled in at its own deployment, so it keeps reading the old copy. **[I]**
- Build also never joins across connections (`DbDataBuild/DESIGN.md:293`) **[V]**. A provider that moves database can therefore make a consumer impossible to run, not only stale.
- **Fix:** add "a need records the provider's physical location (connection, database, schema, instance). A provider revision that changes it is checked like a removed column, and every consumer gets a new revision in the same switch or the change is refused." P2 must include reachability on the consumer's connection.

**2. D3/D11 and the 2.1 keys: a changed or retired replication source loses changes or fills a disk.**
- **Cutover:** Sync's position key is the project's connection *name*, database and table (`Shared/src/DbDataKit.Sync.Core/Config/WatermarkKey.cs`) **[V]**. Rebinding the slot to another server keeps the key, so the old server's position is applied to the new one **[I]**. Changing the target leaves the Runner's position ahead of an empty target. I4 says only "moves nothing".
- **Two deployments:** the default PostgreSQL replication slot is one per source table (`PgLogicalSlotStatement.DefaultSlotName`). With `advanceSlot` on, one reader discards changes the other has not read (`PgLogicalSlotReader.cs:64-79`) **[V]**. 2.1 does not list slots.
- **Retirement:** an abandoned slot "will fill the source's disk" and nothing drops it (`PostgresProvisioner.cs:215-223`) **[V]**. Triggers and shadow tables also stay.
- **Fix:** add replication slots to 2.1. Add a connection identity to the progress key, so a changed source or target stops the mapping until a person chooses reload or continue. D11 lists source-side objects and offers their removal as approved statements.

**3. N1/N3 against signing and approval: nobody is named to substitute names, or to sign the result.**
- Publisher signatures cover kind, name, manifest and file hashes (`DefinitionSigning.Message`) **[V]**. Build packages carry pre-rendered SQL checked by hash (`ProjectPublish.cs`) **[V]**. `DESIGN.md:547` promises that the committed text is what runs.
- Filling names in at deployment changes the signed files.
- **Fix:** say which service substitutes, that the deployed result is signed and is what D1's approver sees, and that the signature names the deployment and revision. Otherwise a definition signed for `sales-test` verifies in `sales-eu`. Either way the signature leaves out `depends_on`, so R3 should cover the signed message as well as the hash.

**4. D4/D5: the switch has no coordinator that survives a failure.**
- **Continuous replications:** an activation waits for runs in flight, 10 minutes by default, then gives up and releases its holds (`PackageActivator.cs:341-362`). A busy continuous drain ends only on a pause or when idle (`DrainLoop.cs`) **[V]**. One busy replication, or one six-hour load, can block the whole deployment **[I]**.
- **Console failure:** holds have leases. If the control service dies between groups, the holds expire and runs start on a mix, which breaks G2 **[I]**.
- **Going back:** Store writes accepted after the Gateway switched stay in the new database.
- D9 has no state for "going back" or "could not go back".
- **Fix:** specify where switch progress is kept, how it resumes, what an offline group does, how continuous mappings are drained, a time limit, and whether writes are held until every group has switched.

**5. D2 is not true on a Runner.**
- A file in the Runner's own `connections/` overrides the console's copy (`LayeredConnectionCatalog`) **[V]**. Copies are also stored by name only, so two revisions cannot hold different definitions of `sql-prod-eu`.
- **Secrets:** changing the user in the definition and the password at the same vault path changes the old revision's password immediately, and a rollback pairs the old user with the new password **[I]**.
- **Fix:** key copies by deployment and revision, refuse or remove the local override, and require a new vault path when the login changes.

**6. F6 lists an option the architecture forbids.**
- Slot bindings are configuration, kept in the console's configuration repository. "No state table holds configuration" (`docs/architecture.md`, "One source of configuration"; `scripts/check_state_tables.py`) **[V]**.
- **Fix:** drop "the console's state" from F6. Offer a workspace file or the configuration repository, with the revision history kept as history. Phase 5 must then replace `bindings.yaml`, which needs the owner's change to the architecture page and CONFIG. `phases.md` names neither.

**7. The identity keys do not identify.**
- `release: sales@2.3.0` carries no workspace, though 2.1 makes the workspace part of the key. Two workspaces can each hold `sales`.
- A workspace is keyed by its name on one server, but a console manages several.
- "Kind and name" inside a release collides when two included build projects both have `marts.orders`, or two sync projects both have `pos-orders`. Offers already need `project:`.
- **Fix:** add the project to the definition and node keys, and the workspace to release references.
- Deployment names need a rule: `sales-eu` and `sales_eu` both become `sales_eu` in SQL, and PostgreSQL limits names to 63 bytes.

**8. R6/R8/3.1: a cut cannot commit to a workspace that follows a remote.**
- The checkout "is only ever the remote's branch", and changes land by pull request (`DbDataWorkspace/README.md`, "A project that follows a git remote") **[V]**.
- Builds are made from drafts and kept 90 days **[V]**, so R8 also needs a build of merged content.
- **Fix:** put the version and change document on the tag or in the bundle, or make the cut a pull request.

**9. G4/P3 can block a rollback during an incident.**
- `reference-data` 2.3 adds a column, `sales` starts reading it, then 2.3 proves faulty. Its rollback removes the column and is refused.
- `docs/architecture.md`, "Risky actions", refuses only what cannot work.
- **Question for the owner:** may an administrator confirm past a broken dependant?

## B. Phase order

1. **Phase 7 needs phase 6, not only 5.** Its exit test uses `needs: portal` and a shared `team-tasks` instance, both from phase 6.
2. **Phase 5 alone breaks links between projects.**
   - Models become keyed by deployment, while apps stay keyed by channel until phase 7 and needs arrive in phase 6. `depends_on` resolves within one channel (`DefinitionPublisher.CheckCanBeActive`) **[V]**.
   - Two deployments on one database also write the same `marts.orders` until N1 arrives in phase 6.
   - **Fix:** move N1 and basic needs into phase 5, or limit phase 5 to self-contained releases on separate databases and say so.
3. **Phase 3 needs more than phase 2.** Build and Sync projects still deploy as separate packages until phase 5, so "run this mapping" needs a temporary cross-package lookup that phase 5 replaces. Move the B1 reference after phase 5, or have phase 3 build both projects into one package.
4. **O2's node description** is "designed first" but sits in phase 8. Phase 3 already needs it, so put it in phase 1.
5. **Phase 5 is too large for one plan.** It covers keys in every Gateway and Runner table, the switch, approvals and moving the bindings. Split it into keys and namespace, then deploy and approve, then the coordinated switch.
6. **Phase 4 creates two meanings of "release"** until phase 5 replaces today's Releases screen. Name the task that removes it.

**Permissions:** phase 5 needs one answer earlier than planned: who may approve a deployment spanning groups. Today's rule, administrator on every target, would do.

## C. Gaps an implementer would have to invent

- **Per-target values.** One `warehouse` value serves a DMZ Gateway and an internal Runner, but each zone has its own vault, and the read and write logins differ.
- **Calls between groups.** A Gateway group has exactly one linked Runner group (`docs/suite-trust.md:646`), and groups in different zones are not linked by default **[V]**. The `gateway-dmz` with `runners-internal` example therefore needs a check. P5's writes to a provider on another Gateway group need a call the architecture does not have.
- **Channel rules with no new home:**
  - `reads_from`;
  - the production-connection confirmation;
  - `run_without_sandbox`, kept per version in a binding;
  - `require_trial_run`;
  - evaluation minimums.

  D12 lists none of these.
- **Things filed by channel or package:** knowledge items and vectors, conversations and evaluations, alert release channels, task pauses, after-run triggers, and Gateway run requests. Section 13 covers only some.
- **Parameters** have no schedule, task inputs or outbound hosts. Two deployments of one release would run on the same schedule.
- **B2** does not say what happens when a mapping also has its own schedule.
- **Build's lock** is per tracking schema (`ApplyEngine.cs:108`) **[V]**. Adding the deployment name removes protection where two deployments touch the same table.
- **App addresses.** Previews stay at `/-/apps/<instance>/`, so preview `team-a` with path `tasks/` collides with deployment `team-a`, app `tasks`.
- **Bundle retention and backup** are not described.

## D. The two faults

**Preflight: confirmed, and wider than stated [V].**
- The release sends no mode, so a Runner package is *staged with no hold* and activates itself (`ConsoleReleases.ItemRunner`; `RunnerPackages.cs:22`; `StagingFollower.cs:233`).
- `POST /api/promotions` uses the same path.
- That path also skips `require_trial_run`, which is checked only in `RunnerPublishing.ActivateAsync` and `SwitchAsync`.
- The item is marked succeeded before activation, so a release can report success while nothing new serves.
- **Fix:** put the check in the shared promotion path.

**App channel: confirmed, and not limited to apps [V].**
- `AppDeploy.SendAsync` never receives the channel.
- `GatewayDefinitionsPublish` hard-codes production (line 31). A Store or Build deploy to a Gateway with `"channel": "test"` also goes to production. Actions are staged there.
- **Fix:** refuse a non-production channel for every Gateway deploy that is not a preview.

## E. Formats

- **F4 contradicts the fields table:** `gateway`, `runner`, `connection` and `table` are in neither `kind:` list.
- **F2 is broken by the examples:** `includes` is a list in a release and a mapping in a deployment, `settings: {theme: blue}` has free keys, and plain lists of names are not covered.
- **F1:** the `kind: sync-mapping` build file has no `schema:`.
- **Versioning:** no new format says how it is versioned or what stays stable, which `CLAUDE.md` requires.
- **R10:** installed hosts accept only `release-images/3` exactly (`HostInstall.cs:54`) **[V]**. Renaming it stops them reading the next release, so phase 1's exit test fails from an existing install. Section 13 drops this question, which `overall-design.md` 3.6 leaves open.

## F. Smaller corrections

- **C6** is marked agreed, but `design-discussion.md` records the owner's possible exception: sync or integration jobs with different parameters.
- **`phases.md` section 3** omits CONFIG, and APPHOSTING's host bindings, which name app instances. BACKUPRESTORE is listed as unaffected, but bundles and deployments need backing up.

## Not checked

- Anything by running it, including both faults.
- Most screens, subscription delivery, agent and report-catalog internals.
- Whether Sync detects a changed server by some means other than its key.
- Column-mode storage code. I read only its docs.
- The full text of every subject in `phases.md`; for most I read only the task rows.

Applied to `specification.md` after the owner's answers: dependents follow the owning deployment; an administrator may override the dependency check; deployments live in the configuration repository; a local Runner file cannot override; a changed server asks continue or reload. The other findings were applied as N requirements or open questions.
