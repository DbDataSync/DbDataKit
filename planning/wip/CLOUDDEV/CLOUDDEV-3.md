# CLOUDDEV-3 work in progress

## Built so far

- `server run --development` on the four services; the folder step refuses it on a listener that is not loopback or under a service manager
  (`DevelopmentFlag`, `StartupStepException.Development`).
- The development administrator (`DevelopmentAdministrator`): one fixed user id and name in every service. The console makes them at its start
  (role admin); the Gateway makes them in its identity home with every role on its server id and writes their personal access token to
  `development-token` in its data folder (0600). The Workspace and the Runner take a management call without a token as that person, every server role.
- Console: `SessionAuthenticationHandler` takes a request without a (valid) session as that person; `/api/auth/status` says `development: true`; the
  shell draws a banner on every page; no first-run invitation.
- Gateway: `StoreCallers.Identify` with no credentials is that person (mcp, store, feeds, views, apps); the management API as the Workspace's; the
  listeners nobody gave an address take 127.0.0.1.
- `dev-instance.sh` passes `--development` and copies the Gateway's token to `.dev/token` (0600).

## Not built yet / to check

- Build and test runs; the check by hand.
