# CTRSANDBOX-2: run isolation on Linux (work in progress)

## Built so far

- nothing yet; started from origin/main f192d3d60.

## Plan

- The host checks a share's archive as the launcher checks a staging folder: only folders and regular files, no link, device or pipe, no name
  outside the share; modes made 0755 (folders, executables) and 0644 (files).
- A Docker test: two runs of the Runner at once, both with a relay socket of the same name; run A looks for run B's file, processes and any
  socket, and its relay reaches its own caller's socket only. A share with a link is refused; the Workspace's run cannot name the Runner's share.
- docs/host-service.md, "Sandboxed runs": the rules restated for the host's volumes.

## Open questions

## Defaults taken
