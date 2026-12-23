# ERRORDETAILS-2 to -5 (one branch, backup/errordetails-2)

## Built so far

- nothing yet

## Plan

- One shared operation `failure show` (admin on the server) answers a failure's detail by id; every service (Runner, Gateway, Workspace, console)
  serves it as a route (`GET /api/v1/failures/{id}`, through the pipeline), an MCP tool and an agent tool.
- The Runner keeps a run's failure detail in its state (`runs.run_failure`), with the run; the run's failure carries the id.

## Choices

## Open questions
