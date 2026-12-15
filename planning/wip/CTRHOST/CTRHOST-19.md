# CTRHOST-19 work in progress

Built: `dbdatakit state reset <service>` (HostProgram.ResetAsync, ServiceHost.ResetStateLoginAsync, HostStateServer.SetPasswordAsync,
ServiceContainerSpec.Entrypoint, a container with no network gets NetworkMode none); unit tests (ServiceHostTests, HostProgramTests); the install
test runs DbDataHost/tests/check-state-reset.sh; docs/host-service.md and release notes.

Defaults taken:
- The password is stored from a short-lived container of the service's image (`dbdatakit-runner-state-reset`, sleep infinity, no network, the
  service's folder, volume and endpoint), with the service stopped, not by exec in the service's own container: an administrator runs
  `state reset runner` while the Runner restarts every few seconds; an exec into it would fail whenever the Runner happens to be down.
- On an external server `state reset` is refused, naming `state password`: an administrator of an external PostgreSQL runs `state reset runner`
  and is told to set the password on the server and give it with `state password runner`. `state password` itself still needs the service's
  container running, so it has the same race as above.
