# SANDBOX-7: HTTP recordings from a trial run

## Built so far

- `HttpRecorder` (DbDataKit.Jobs.Testing) writes `http-recording/1`, above the redirects and sign-in, so no request header or body is kept.
- The Runner: `record_http` on a manual run (API, `task run` operation, `tasks run --record-http`), refused in `prod`; the connector runtime records each HTTP slot; `http_recordings` module; `GET /api/v1/runs/{id}/http-recordings[/{slot}]`.

## Left

- Workspace operation `recording add`, the run page's card, the tests, the docs.

## Choices

- Reading a recording's content needs the Operator role (it holds what the API answered); the list needs Viewer. Example: Ben, a viewer, sees "supplier: 3 requests" and cannot download it.
