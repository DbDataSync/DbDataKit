# CTRHOST-4: the console asks the host for an upgrade

Built: the host API call `upgrade` (console only), HostUpgrades (fetch + SHA256SUMS check at the request, image check while services run,
the stopping part handed to serve's loop), HostReleaseSource and the `releases` setting, the console's endpoints and the "What the host runs"
section's upgrades. Tests: HostUpgradesTests, HostUpgradeDockerTests (console round), ConsoleHostServicesTests, vitest.

Left: docs (host-service.md section, formats.json notes, ui-editors row, release notes), subject file, proposal on the external state server.
