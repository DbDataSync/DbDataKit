# CI-9 and CI-45, work in progress

Branch `backup/ci-9`, one pull request for both tasks.

## CI-9: `workspace-publish.spec.ts:130`, 401 where 403 was expected

Built: the cause is in `JwksTokenVerifier.PrepareAsync`. It asked the home for its keys with the cancellation token of the request that brought the
first token. Example: the story opens `/apps/sales/`, the frame's first data call brings a token, the host starts asking the home for its keys, and
the story moves to `/apps/sales~preview/`; the browser aborts the frame's call, the ask is cancelled, the host holds no keys and records the ask, so
for 30 seconds every token is refused with 401, the preview's write among them. The ask now runs to its end (the client's 10 s timeout bounds it), a
failed ask is logged by the Gateway with its error, the 401 says which check refused the token, and the story checks `_token`'s answer first.

Not yet: the story run locally; 20 runs.

## CI-45

Not started.
