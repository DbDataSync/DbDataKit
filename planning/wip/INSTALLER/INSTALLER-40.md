# INSTALLER-40

Built: `server run --repo <folder>` (and `--repo=<folder>`) of the Gateway names its data folder; the host reads it as `Gateway:DataDirectory`, and
`--repo` wins when both are given. `scripts/dev-instance.sh` starts the Gateway with `--repo` like the other three.
Not yet: tests run.
