# Interfaces: terminal and console

Both are clients of the same command layer (`--format json` documents). None has logic or a database path of its own, and none can do more than the command line can.

| | Start it with | What it is for |
|---|---|---|
| Terminal | `dbdatabuild ui terminal` | choose, plan and run commands interactively |
| Console | a build project of the Workspace (`dbdatakit-workspace`), opened in a console | a person works in a browser: files, models, graph, check, compile, sample, import, views, deploy plans; runs are the Runner's |

## Console

The Build server (`dbdatabuild server run`) and its screens in the console were deleted (plan 33 SC23). A project is authored in a build project of the Workspace (`dbdatakit-workspace`, which runs this program as a child process, offline, for its checks, compile, sample and import), published from there to a Runner (refresh plans, and the manual tasks `apply_plan`, `ack` and `seed` of the operations package, which run under the person's name) and to a Gateway (the semantic models and data sources). <!-- retired-name-ok -->

## Projects on a git remote, new projects and imports

These were the Build server's (`server project add --git`, the New project, New model and Import controls of its screens, and its state and maintenance mode); they went with it (plan 33 SC23). A Workspace keeps its projects in git (its own credentials, `DbDataWorkspace/README.md`), makes a new build project from Build's `starter` template, and offers New model, New connection and Import from the catalog cache of a draft.
