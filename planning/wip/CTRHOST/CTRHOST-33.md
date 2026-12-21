# CTRHOST-33 work in progress

Built:
- The cause, proved by two tests that fail on dev before the fix (`HostStateRotationTests`): `dbdatakit key rotate` (and the `state` commands)
  run in a process of their own, stop a service and start it again, while the host service's watch, in its own process, starts the stopped service
  and gives its login a new password. The watch's two writes (the login on the state database, then the store in the container) were cut short by
  the rotation stopping the container between them, and the check at the next look (`HasLoginAsync`) only asked whether the store had *a*
  password, so it never noticed.
- `ServiceLock` (`<folders>/<service>.lock`): held by the rotation and the state commands while they work on a service, and by the watch while it
  looks at one; the watch leaves a held service alone.
- The mark `dbdatakit:server:state:host-changing`: written before the login changes, deleted once both hold the new password; while it is there
  the host makes the change again.

Not done yet: docs/host-service.md, release note, subject row removal.

Choices:
- Both fixes, not only the lock: the lock stops the race between processes; the mark heals any other cut (the host service stopped between the
  writes). Example: `systemctl stop dbdatakit` lands after the login took its password; at the next start the host sees the mark and gives the
  login a password again, and the Runner opens its state with no `state reset`.
