# Running several workers on one machine

Who does what, and how work reaches `dev` and then `main`, is [planning/ROLES.md](../planning/ROLES.md) (the owner; sessions, which plan and start subagents but do no
product code work; workers, one subject each on `backup/<slug>-<n>`; the reviewer, which combines them into `work/batch-<n>` and merges its pull request;
several may be open at once). This page is the machine side of a session with several workers: worktrees, backups, build slots, pacing and the traps already met. The skill `agent-batches` (`.claude/skills/agent-batches/SKILL.md`) is the short checklist.

## Worktrees and branches

- Each worker works in its own git worktree on its task's branch `backup/<slug>-<n>` (`backup/installer-3`); the reviewer on `work/batch-<n>`; a session's
  own planning changes on `planning/<topic>`. A harness that names the branch otherwise is switched to the standard name before the first push. A branch
  starts from the current `dev` and merges `dev` in before its pull request merges, with no new CI run (`dev` always contains `test` and `main`). Nobody rewrites a pushed branch (no amend, squash, rebase or reset of commits
  already pushed).
- Commit messages start with the task id (`INSTALLER-3: ...`). Work-in-progress notes go in `planning/wip/<SLUG>/<SLUG>-<n>.md` on the task's branch
  (`planning/ROLES.md`).
- A finished worktree is removed (`git worktree remove -f -f .claude/worktrees/agent-<id>`); its branch stays until the `work/batch-<n>` pull request that
  carries it merges (`docs/branch-cleanup.md`).
- `python3 -I scripts/plan_status.py <NAME>` prints the plan `planning/plans/<NAME>.md` with the status of each task: merged, in progress, blocked or not
  started. It reads the local refs, so run `git fetch origin` first; with `--remote` it asks `origin` for the `backup/*` branches. A task counts as
  merged when a commit on `main` names it; with `--base dev` a commit on `dev` counts too, as on the status page (`docs/ci-lessons.md`, "The status
  page"), which shows every plan and subject at once.
- A Claude Code hook, `.claude/hooks/bulk-add-size-guard.py`, stops a bulk add from staging a file over 100 KB (102400 bytes) by accident. It
  checks `git add -A`, `git add --all`, `git add -u`, `git add .`, an add of a folder or a glob, and `git commit -a` (also `-am` and `--all`),
  after any `cd` or `git -C` in the same command. When such a command would stage a new or changed file over the limit, the hook refuses it and
  names each file with its size. To commit a large file on purpose, stage it by its path (`git add <path>`); then
  `git add -A` or `git commit -m ...` runs as usual, since the file is already staged. Deletions and files named by their path are never refused.
  When the hook cannot tell what a command would stage (a `cd` to a variable, a folder that does not exist yet, a failing git command), it lets
  the command run.
- The repository checks read the files that `scripts/repo_files.py` lists: git's tracked files and new files not yet added, never ignored ones, and
  never anything under `.claude/worktrees`, `bin`, `obj` or `node_modules`. So `python3 -I scripts/checks.py` run in the main checkout reports only
  that checkout's files, however many agent worktrees it holds. A new check lists files with `repo_files.list_files` (or walks one folder with
  `repo_files.walk`); a check that must read ignored files walks the folder itself and says why in a comment.

## What CI runs for a branch

Code is tested in six tiers. Tiers 1 to 3 run before a pull request merges, on the worker's machine; tiers 4 to 6 run in CI on the code
already in `dev`, `test` and the releases.

| Tier | What runs | Where and when | Who acts on a failure |
| --- | --- | --- | --- |
| 1 | the repository checks and their tests: `python3 -I scripts/checks.py --tests`, and `--premerge` before the merge | locally before every push; in CI in every pull request run and every push run on `dev` (the jobs **Repository checks** and **Planning work in progress**) | the worker, before it pushes; on `dev`, the session, through `docs/ci-failures.md` |
| 2 | the build of what the change touches (`dotnet build` of the products, `npm run build` of a web package) | locally, before the pull request | the worker |
| 3 | the suites `python3 -I scripts/affected.py --base origin/dev` names for the branch | locally, before the pull request merges; in the pull request's CI when nothing else waits on it | the worker, on its branch |
| 4 | the suites `scripts/affected.py` names for the pushes to `dev` (merged pull requests) since the last push whose run was not cancelled | CI: the push run of **Pull request** on `dev`; one runs at a time, and while it runs only the newest push waits, so a burst of merges is tested by two runs | the session, through `docs/ci-failures.md` |
| 5 | every suite with every leg, on Linux and Windows | CI: **Tier 3 on test**, twice a day; `main` moves to the tested commit when it is green | the session, through `docs/ci-failures.md` |
| 6 | the real-world checks: the Windows host's upgrade cycle, the install on a VM, the release | for now inside tier 5: the job `console / windows-host-hyperv` installs the host service in the keeper's VM and moves it to a second release and back, `console / windows-host-scoop` installs it with Scoop, and **Distribution files** tries the install scripts; the release workflows at a release | the session, through `docs/ci-failures.md`; the release's own run |

Some names in CI are older than this table. The workflow named `Tier 3 on test` (the promotion run on `test`) is tier 5, and its last check,
**Tier 3 report**, belongs to tier 5 too. The workflow **Pull request** runs tier 1 and the affected suites: tier 3 in a pull request's run,
tier 4 in a push run on `dev`. `docs/ci-lessons.md` uses the numbers of this table.

How a worker merges:

- The worker opens its pull request after tiers 1 to 3 pass locally. If nothing else waits on it, it lets the pull request's CI finish and fixes
  what it finds; otherwise it merges on tiers 1 to 3 and `python3 -I scripts/checks.py --premerge`, and force-cancels the run.
- **After `dev` moved:** the worker merges the newest `dev` into its branch, runs `--premerge`, pushes, merges at once and force-cancels the run its
  push started (`gh api -X POST repos/DbDataSync/DbDataKit/actions/runs/<id>/force-cancel`). Tier 4 then tests the merge on `dev`.
- **A failure on `dev` is more than a day old (a failed run of Pin updates excepted), or `main` has not moved for two days:** workers merge only fixes. The status page shows both
  (`docs/ci-lessons.md`, "The status page"). A pull request that fixes a listed failure merges as usual.

How a failure of tiers 4 to 6 is tracked and fixed:

1. Twice a day the session's scheduled task runs `scripts/ci_failures.py`, which prints each failed job of a push run on `dev`, of a tier 5 run
   on `test`, of a **Pull request** run on a dependency pull request (branches `pins/` and `dependabot/`), or of a run of **Pin updates**, that
   `docs/ci-failures.md` and `docs/ci-flakes.md` do not name.
2. The session reads each job's log. A known flake needs nothing more. Any other failure gets a row in `docs/ci-failures.md`, and the session
   starts a worker on it or sends it to the worker whose branch touches that code.
3. The worker fixes it forward by a pull request into `dev`. When the job is green again on the branch where it failed, the row leaves the list.

`docs/ci-failures.md` has the details: what a row holds, how it relates to the flake list, and the exact command.

Other rules of CI:

- A pushed `backup/*` branch starts no workflow. Its pull request into `dev` starts **Pull request**.
- A failed job is rerun only when its failure matches an entry of `docs/ci-flakes.md`; a flake seen for the first time gets an entry there.
  A fix for a test that fails now and then is confirmed with the workflow **Test loop** on the branch (`gh workflow run test-loop.yml --ref
  <branch> -f project=<test project folder> -f test=<test>`).
- The tier 5 run's summary lists the suites that failed, the tests retried in the last week (each marked whether `docs/ci-flakes.md` names it)
  and the flake list's entries without a merged fix.
- Every workflow, with when it starts: `docs/ci-lessons.md`, "The workflows".

## Text that names what changed

When a change renames or removes a class, a setting, a file or a command, the docs, plans and comments that name it go out of date.
`scripts/stale_text.py` lists those lines for a range of commits, so they are fixed when the change lands. It never fails: a mention is not always
wrong (a "renamed from" sentence is right), so an agent reads each line and fixes the ones that are out of date. CI does not run it, because
deciding which lines are stale takes an agent.

What it reads:

- **What the range removed**: each name on a removed line of a code or configuration file (an identifier with an inner capital or an underscore,
  a dotted namespace, a flag such as `--state-engine`, a kebab name of three or more parts, an `/api/` route) that no code line of the working tree
  holds any more, and each file or folder the range deleted or renamed that no longer exists.
- **Where it looks**: every Markdown file (the docs, the READMEs, the planning subjects, the agent and skill files) and the comments of code files.
  It skips the release notes, `docs/ci-failures.md`, `docs/ci-flakes.md` and `planning/wip/`, which name old things on purpose.

It prints each line once, with the names it holds and the commit that removed each one:

```
$ python3 -I scripts/stale_text.py
docs/orders.md:3: OrderSyncRunner (1a2b3c4), state_engine (1a2b3c4): The `OrderSyncRunner` reads `state_engine` from the settings.
src/Orders/Caller.cs:3: OrderSyncRunner (1a2b3c4): // hands the work to OrderSyncRunner once the batch is ready
stale_text: 2 lines name something gone in origin/dev..HEAD (removed by 1 commit); read each line and fix the text that is out of date
```

Who runs it:

- **A worker, before its pull request**: `python3 -I scripts/stale_text.py` reads the branch's own commits (`origin/dev..HEAD`). The worker fixes
  each line its change made wrong, on the same branch, and names in its report a line it left because the text is right.
- **The session, twice a day**: its scheduled check runs `python3 -I scripts/stale_text.py --since-checked` on `dev`. It reads the merges since
  the commit in `scripts/stale-text-checked.txt`. The session starts one `plan-reviewer` on the lines it prints, fixes the planning and docs
  itself, brings lines of files only the owner changes to the owner, and gives the code comments to a worker. Then it runs the same command with `--record`, which writes the newest commit it read into
  the file, and commits the file to `dev`.

The script takes about 15 seconds on the whole repository. It finds only names and paths: a changed default or a changed behaviour that keeps its
name is not listed.

## Backups

The machine is temporary: work that exists only in a local branch is lost with it. A worker's task branch is itself a backup branch (`backup/<slug>-<n>`),
pushed at every stopping point; with its wip file it is the handover when a session or machine goes away. Other local work not yet on a pushed branch
is pushed to **backup branches** too:

- `python3 scripts/backup_branches.py push` pushes local `dev` to `backup/dev` and every local `work/*` branch that `origin/dev` does not contain yet to `backup/<branch>`
  (for example `backup/work/delivery2`). Plain pushes, never forced: the branches only grow, so each push is a fast-forward. Run it before a long build, before a pause and at the end of a session. Pushes to `backup/*` start no CI run (workflows run on pushes to `dev` only).
- **Agents never rewrite their branch** (no amend, squash, rebase or reset of commits already made): the backups are plain pushes. If a branch is rewritten anyway, the next push goes to
  `backup/<branch>-2` (then `-3`...) and the cleanup removes the old name once `dev` has the same files (it compares content, not only history, so a squash or rebase is covered).
- Only **committed** work is covered: one commit per slice is why the rule exists. An agent's uncommitted files are not backed up; ask a long-running agent to commit work in progress to its branch.
- The workflow **Backup branch cleanup** (`.github/workflows/backup-branch-cleanup.yml`) runs `python3 scripts/backup_branches.py clean --apply` on every push to `dev` (and hourly as a net): a `backup/*` branch is deleted
  **as soon as** its tip is contained in `origin/dev`. Merging a branch with `git merge` (not a squash or cherry-pick) is what keeps its tip contained, so a merged task branch goes with the next push to dev. When a `work/batch-<n>` pull request merges, the workflow **Delete merged branch** also deletes the `backup/<slug>-<n>` branches of the task ids its commits start with, when the pull request carried their tip (so a squash merge is covered too; `docs/branch-cleanup.md`).
  A backup dev has not caught up with is never deleted. `--hours N` keeps a young backup as a margin if ever wanted. By hand: Actions tab, "Run workflow"
  (a dry run unless `apply` is true).
- To recover after a lost machine: `git fetch origin 'refs/heads/backup/*:refs/remotes/origin/backup/*'`, then merge or check out the backup branches (`backup/dev` first).

## Resources (a 4-core machine with a small disk)

- **Builds go through build slots:** `scripts/build-slot.sh <command>` runs the command in one of two pools of slots: **dotnet** (`DBDATAKIT_BUILD_SLOTS`, default 2: dotnet, msbuild, built test executables and anything else) and **node** (`DBDATAKIT_NODE_SLOTS`, default 2: npm, npx, node, tsc, vitest, playwright, oxlint), chosen by the command (`DBDATAKIT_BUILD_POOL` overrides). Slot 1 of the dotnet pool is `/tmp/build.lock`, so `flock -o /tmp/build.lock <command>` still works and counts against it. A build is refused (exit 75) when `/` has less than `DBDATAKIT_BUILD_MIN_FREE_GB` (3) free. The cores, not the slots, are the limit on this 4-core machine: a load average far above 4 means more slots only slow every build. Raise the slots only with disk and cores to spare: each build leaves gigabytes of `bin`, `obj` and `node_modules` until it is cleaned. The rest of this item explains the `-o`:
  descriptor and holds the lock for about ten minutes after the build, and the queue starves. Also `dotnet build -p:UseSharedCompilation=false` and `MSBUILDDISABLENODEREUSE=1`.
- **Each build gets its share of the cores:** `scripts/build-slot.sh` adds `-m:<cores / slots>` (2 on this machine) to `dotnet build|test|publish|restore|pack` unless the caller gave `-m`, and sets `VITEST_MAX_WORKERS` for node commands; `DBDATAKIT_BUILD_CPUS` overrides it. Without the cap every `dotnet build` starts one MSBuild node per core and two builds at once oversubscribe the machine (load average 10 to 16 on 4 cores). Tune by the load average of `uptime`, not by the slot count.
- **Hard links keep a worktree small:** `scripts/build-slot.sh` makes MSBuild hard-link NuGet assemblies and copied content into `bin` (`DBDATAKIT_HARDLINKS=false` turns it off; a small test project had 72 of 76 files linked), and `scripts/web-install.sh` installs `Shared/web` with bun, which hard-links every file into its global cache (a worktree's `node_modules` then costs almost nothing instead of about 325 MB; the console build and its 270 vitest tests ran on it). CI keeps `npm ci`. Both need the repository and the caches on one volume.
- **Delete `bin`, `obj`, `node_modules`, `.duckdb` and `.polyglot` right after each step** (`find <dir> -type d \( -name bin -o -name obj -o -name node_modules \) -prune -exec rm -rf {} +`).
  Several products built at once filled the disk twice. Stop building when `df -h /` shows under 3 GB free.
- **`scripts/build-slot.sh` sets `DBDATAKIT_TEST_SKIP_JDBC=true` unless it is already set** (set it to `false` to build the JDBC projects). **Sync builds only with `DBDATAKIT_TEST_SKIP_JDBC=true`** (`docs/testing-environment.md`, "Building without JDBC"): the IKVM packages are about 4 GB. IKVM packages found in the machine's NuGet cache (`~/.nuget/packages/ikvm*`) are deleted without asking: nothing built here needs them, and a JDBC build downloads them again. The session start of a cloud session does it (`scripts/session-start.sh`), unless `DBDATAKIT_KEEP_IKVM=true`.
- **Docker images** for the test engines are about 3 GB; prune them when no container runs (`docker image prune -a -f`), pull them again through the mirror when needed (`CLAUDE.md`).
- **Remove finished worktrees** and leave no untracked build output in them.
- The test host of an xunit v3 project may not start (`MSB1001`, handshake failures): run the built test executable (`-class`, `-method`).
- Playwright for the console only needs the console server: the recipe is the `docs/ci-lessons.md` row "run a console-only spec locally".

- **How many agents build at once.** A session by default uses two workers at most to build or run tests at the same time on one machine; the
  owner may ask for more. If a session needs more work done in parallel, it is recommended to start a new session on another machine rather than
  more workers here. A test that fails while the machine is loaded (`uptime` above the number of cores) counts only after it fails again when run
  alone; the report says which tests were rerun that way.
- **Model and reasoning for diagnosis.** A task that finds the cause of a failure seen only in CI logs, a Windows-only failure, or a pattern sweep
  across suites runs with high reasoning effort. A cause that cannot be confirmed, by reproducing it here or in the workflow **Test loop** (`docs/ci-lessons.md`, "A test run many times"), is
  reported as "cause not confirmed", and its flake entry stays open rather than saying "fix merged".

## Pacing against a usage limit (2026-11-15)

When the owner's plan has a usage window (for example a 5-hour limit), the session paces its workers against it:

- Run agents in the background and ask the owner for the usage reading now and then; measure the rate (a fresh agent used about 0.8% of a 5-hour window a minute; an agent with a very large context about twice that).
- Prefer a **fresh agent** with a complete brief over resuming one whose context is huge: it is cheaper per step. The brief carries everything (the rules, the decisions, the order of work, the push rule) because the agent starts cold.
- Schedule a **wind-down** message before the limit (leave about 10% for the wind-down and the report): the agent stops at a clean point, commits what passes, backs up the rest (`scripts/backup_branches.py push`), deletes its build output and reports. Schedule the **resume** just after the window resets.
- After each report: check CI, remove the worker's worktree, and take the worker's defaults and open questions to the owner (they reach the subject file as proposed decisions when the worker resolves its wip file; `planning/ROLES.md`).

## What went wrong, and the fix

| Trap | Fix |
| --- | --- |
| A worktree starts from an older commit than `dev` | `git merge origin/dev` before starting; report the base commit |
| Two agents rewrite the same rows | A worker edits only its own subject file; two tasks that change the same code go to one worker or one after the other (`planning/ROLES.md`) |
| A verifier was started on an old branch and its all-clear covered an old tree | Start it from the current `dev`; check `git log` of its branch against `dev` before trusting the report |
| Specs written without a browser | Run them in CI before the pull request merges; every spec that signs in a new administrator sorts after `first-run` and `identity-home` |
| Reserved words (`exit`, `identity`) as column names | Only the engine legs find them; run the SQL Server and PostgreSQL legs of a new module before the first push when disk allows |
| A stop hook nags to push while CI runs | Answer with the run state; push when idle |
| Disk full | Prune docker images, remove finished worktrees, one build at a time |
| An agent stops testenv (`testenv/testenv.sh down`) while another agent's engine tests run; those tests then skip silently | A worker or reviewer never stops testenv: it starts it if needed and leaves it up. The session stops it when no agent is left using it |
| A `git worktree add` fails (a stale local branch of that name) and the next command runs in the shared checkout, merging or committing there | Chain the steps so a failure stops them: `git worktree add -B <branch> <dir> origin/dev && cd <dir> && git merge ...`; `-B` reuses a stale local branch. If it happens, `git merge --abort` or `git reset --keep` the shared checkout back to where it was, and say so in the report |
