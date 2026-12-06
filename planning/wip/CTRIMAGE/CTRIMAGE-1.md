# CTRIMAGE-1: the proving spike (work in progress)

## Built so far

- `Shared/tests/DbDataKit.Containers.Spike` (`dbdatakit-spike.exe`, Windows): the spike's service (wslc session, network, a VHD volume per service
  owned by its user, a shared volume, two service containers, the watchdog that brings the session back), the front on HTTP.sys (Negotiate and NTLM,
  YARP to the first container with the signed header, HTTP/2 on the TLS port), the loopback control endpoint, a listener on the host's 127.0.0.1
  (host loopback, ODBC for SSAS), the soak, and the client for S15 to S18 and S21. Package scripts in `package/`: `spike.ps1` (check, install, run,
  after-reboot, soak, collect, remove), `spike.settings.psd1`, `remote-check.ps1`, `linux-check.sh`, `make-package.ps1`, `README.md` (the owner's
  steps), and `images/` (Dockerfiles, `build-images.sh`).
- `Shared/tests/DbDataKit.Containers.Spike.Probe` (`spike-probe`, Linux, inside the images): inspect, serve, call, tcp, dns (with SRV), files,
  marker, hog, kerberos (check, sql, pg, http, ldap, negotiate-serve), with the AES string-to-key and keytab writer.
- `Shared/tests/DbDataKit.Containers.Spike.Tests`: 34 tests (n-fold and AES keys against RFC 3961 and 3962, MIT ktutil and klist against the keytab,
  the signed header, SRV parsing, SIDs).
- CI: jobs `spike-images` (ubuntu, Docker) and `spike` (windows-2025) in `sandbox-wslc.yml`; the spike's paths select the Sandbox wslc check
  (`scripts/affected.py`). The task branch is in the workflow's push branches while the spike is tried; it leaves them in the commit that makes the
  branch ready.
- Run here (Linux): the probe as a process and in a Docker container as an unprivileged user (inspect, serve, the socket between two users of one
  group, files, markers); the Kerberos path against a local MIT KDC (kinit with the password, the keytab from this code, kinit -k giving an
  AES-256 ticket, HTTP Negotiate with that ticket to the Negotiate endpoint from KRB5_KTNAME).

## Not built yet, or not run

- The CI run of the `spike` job on windows-2025 (the first run of the wslc parts).
- The domain checks (S16, S19 to S23) are built but only run against a local MIT KDC, not Active Directory: LDAP (tokenGroups, the Negotiate
  handler's LDAP groups), SQL Server and PostgreSQL with the ticket, and NTLM are untested until the owner's run.
- The PowerShell scripts were not parsed here: this session has no pwsh. CI is their first parse.

## Open questions

## Defaults taken

- The spike's checks run inside the service, asked by `spike.ps1` on a loopback control port with a token file; a password the check needs goes in
  the call's body. Example: `spike.ps1 run` asks for the service account's password once, and passes it to the service, which passes it to the
  container's probe on standard input.
- The control port and the front share one HTTP.sys host in the spike's service, told apart by port.
- S15's "a request to the container's loopback port" is a request to the port wslc publishes for the container on the host.
- The gRPC check uses gRPC's framing over HTTP/2 with `grpc-status` trailers, with no generated code, not a real Flight SQL call.
- Images are built with Docker on Linux and loaded into the wslc session from one saved file (`spike-images.tar`), since the Windows runner has no
  Docker.
