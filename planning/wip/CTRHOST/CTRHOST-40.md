# CTRHOST-40: gVisor in the keeper's VM (work in progress)

## Built so far
- gvisor.pin lists each file Docker runs gVisor with (runsc and gvisor-bin/*) with its sha512; runtime_args is the one list of runsc's options.
- install-gvisor.sh --files-to <folder> (the checked files, nothing registered) and --archives <folder> (CI cache of the archive).
- DbDataHost/scripts/package.sh puts gvisor/ (the files and gVisor's licence) in the Linux zip.

## Not yet
- keeper: read gvisor/ from the release zip, check against the embedded pin, put on the seed disk; seed script and boot unit; tests.
- CI cache of the archive; the VM checks assert runsc; docs; proposal; release note.

## Found while working
- runsc alone does not run a container: it needs gvisor-bin/gvisor_sentry beside it (`sidecar "gvisor_sentry" not usable`); the zip carries all of gvisor-bin (about 75 MB compressed).
- SeedDisk.Write writes the trusted-commits entry twice.
