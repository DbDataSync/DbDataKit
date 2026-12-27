# CHANNELS-9 (fixes of CHANNELS-7 and CHANNELS-8)

Built so far:
- A: an inherited read slot gets its read login only (environment, protocol, hosted open); the task panel and the run answers warn.
- B: versions (apps included) move by promotion with their signature; a staged one moves too; an unsigned app the Gateway refuses is reported, with the advice to deploy it again.
- C: a move into production warns; a Runner package that declares the preflight is staged held, checked and activated (confirm_preflight).
- D: a Runner whose runner.yaml names a stray channel starts, serves the rest, logs and lists the stray name.
- E: channel-orphan move and remove are target data writes.
- Docs and release notes written.

Left: run the suites, the checks, merge dev, open the pull request.
