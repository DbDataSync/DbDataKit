# APPHOSTING-2: modules under /-/ (work in progress)

Branch `backup/apphosting-2`; APPHOSTING-3 follows on the same branch.

## Built so far

- Every module on the public listener at `/-/<module>`, after `public.basePath`; the per-module `path` settings are gone (an unknown key naming it).
- `/-/health/live` and `/-/health/ready` on the public listener; the root `/health/live` there is gone.
- The identity home's API at `/-/identity/api/v1/...` (`IdentityHome.PathUnderPrefix`); its pages call it there.
- The listener routes a module's prefix before a module that claims whole host names.
- Server settings form: one base path box instead of six module paths.

## Not yet

- Docs, release notes, the port check, the remaining callers.

## Choices

- X-Forwarded-Prefix: no module takes it as its base path. Example: a proxy serves the Gateway at `https://example.com/data/`; the
  administrator sets `public.basePath: /data`, and the issuer is `https://example.com/data/-/identity` from the start, whatever a request says.
- `/-/health/ready` answers `{"ready": true|false}` with 200 or 503 only; which component is unhealthy stays on the management API.
