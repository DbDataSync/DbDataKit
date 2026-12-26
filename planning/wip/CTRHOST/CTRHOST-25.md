# CTRHOST-25: the gateway network on rootful Podman

## Built so far

- The host makes the gateway network's networks on Podman 5 through Podman's own API (libpod): a service's own network and the networks between
  services are internal with no DNS server (so the machine holds no address on them), a service's own network routes 0.0.0.0/0 to its first
  member's address, which the sidecar takes; each container takes a fixed address by its place among the network's members, and the others' names
  go into its /etc/hosts.
- The sidecar's script renames its interfaces when the platform did not (Podman ignores the endpoint's ifname option), drops default routes not
  through the outside network, and asks the DNS servers of its own /etc/resolv.conf instead of Docker's 127.0.0.11.
- GatewayNetworkDockerTests passes on Docker 29 and on rootful Podman 5.2 (in a privileged container, locally).

## Not built yet

- The CI job on the runner's rootful Podman; docs/host-service.md.

## Choices

- Podman 5 or later (netavark only). Example: a machine with Podman 4.9 and `network: gateway` gets "the gateway network needs Podman 5 or later".
