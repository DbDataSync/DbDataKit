# ERRORDETAILS-14: work in progress (ERRORDETAILS-P1 = B)

Built so far: P2 answered (A) and written into docs/error-handling.md.

Building: the `logs:` section in each server's configuration folder in the console's repository, read again when a copy arrives, set on the
Logs page.

Not built yet: everything of P1 below.

Choices:
- The lasting level is set through a console route for a console administrator (`PUT /api/logs/<service>/settings`), not a new operation, so
  no agent tool is added. Example: Omar, an administrator of the console, picks `runner-eu` on the Logs page, chooses `warning` under
  "Keep", and presses Save; the console commits `servers/<id>/runner.yaml` in his name and sends it.
