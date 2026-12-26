# CTRHOST-25: the gateway network on rootful Podman

## Built so far

- The host makes the gateway network's networks on Podman 5 through Podman's own API (libpod): a service's own network and the networks between
  services are internal with no DNS server (so the machine holds no address on them), a service's own network routes 0.0.0.0/0 to its first
  member's address, which the sidecar takes; each container takes a fixed address by its place among the network's members, and the others' names
  go into its /etc/hosts.
- The sidecar's script finds its interfaces by address when the platform did not name them (Podman ignores the endpoint's ifname option), adds
  its default route through the outside network with metric 0, and asks the DNS servers of its own /etc/resolv.conf instead of Docker's 127.0.0.11.
- GatewayNetworkDockerTests passes on Docker 29 and on rootful Podman 5.2 (in a privileged container, locally).

## Not built yet

- The CI job (`podman-gateway` in `_shared.yml`) failed on Podman 5.7: renaming interfaces and deleting routes broke netavark's teardown; the sidecar now finds its interfaces and adds a metric-0 route (passes on 5.6.2 locally).

## Choices

- Podman 5 or later (netavark only). Example: a machine with Podman 4.9 and `network: gateway` gets "the gateway network needs Podman 5 or later".
