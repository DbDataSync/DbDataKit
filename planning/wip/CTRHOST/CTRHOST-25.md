# CTRHOST-25: the gateway network (work in progress)

## Built so far

- `dist/images/egress/dbdatakit-egress`: the sidecar's script (`serve`, `apply` with the host's settings on standard input). Tried by hand on
  Docker 29.9: two services each reach their allowed name and port, an off-list name is NXDOMAIN, an off-list address is dropped, the other
  service's name does not resolve and its address is dropped, `host.internal` reaches the machine on the allowed port only, a published port
  reaches the service through the sidecar.

## Not built yet

- settings, the host's start and watch, the Docker test, the image's build and release, the docs, the wslc lab checks.

## Choices made

- dnsmasq, not CoreDNS: its `nftset=` adds each address it answers to the service's nftables set before the answer leaves, so a service never
  holds an address the firewall does not know. CoreDNS has no mainline plugin for nftables sets; a controller beside it would race the answers.
- The route out without NET_ADMIN in a service: each service's own egress network is a Docker bridge with
  `com.docker.network.bridge.inhibit_ipv4=true`, so Docker gives every container there a default route to the network's gateway address but
  puts that address on no host interface; the sidecar takes it. The service's other networks are `--internal`.
- The sidecar's outside network uses `gateway_mode_ipv4=nat-unprotected`: the sidecar's own firewall guards it (input dropped but DNS on the
  services' sides, forward only to the sets and the published ports), and Docker's protection would otherwise drop a service's packet to a
  container address on that network as it crosses the service's bridge (seen with br_netfilter on).
