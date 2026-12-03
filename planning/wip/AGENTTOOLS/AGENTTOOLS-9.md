# AGENTTOOLS-9 (work in progress)

## Built so far

- nothing yet: the branch starts from origin/next.

## Plan

- The Runner: `RunnerOperations` (`DbDataKit.Runner.Api`): packages (list, show, publish), channels (list), tasks (list, run, pause, resume),
  runs (list, show, cancel); mapped with `MapServerOperations`; the Runner's golden lists them.
- The Gateway: data sources (list, show, write, remove) as operations of its management API, mapped beside its others; the golden lists them.
- A console servers test: through `/mcp` an agent publishes a package to `dev`, runs it, and adds a data source, each waiting in the inbox.

## Open questions

## Defaults taken
