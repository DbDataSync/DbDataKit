# CTRHOST-36 work in progress

Built: package.sh --rid win-x64; DbDataHost/dist.json win-x64 + scoopWith + scoopKeepsService; dist.py manifest with the release beside the program;
service-scripts.ps1 keep_* regions; `service install` takes the release beside the program; suite-release.yml packs and checks the Windows zip;
CI job windows-host-scoop (check-windows-host.ps1 -Scoop); tests (dist, HostProgramTests).

Not built yet: docs (install.md, host-service.md, dist/README.md, releases.md, lab README, release notes), the srv1 check, subject row removal.

Choices to resolve: update path of the Scoop package (service stopped while a version is replaced, started by the new version's post_install).
