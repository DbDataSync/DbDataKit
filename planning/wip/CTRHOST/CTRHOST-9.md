# CTRHOST-9: the host joins the services it starts (work in progress)

## Built so far

- `ServiceJoins` (Shared/src/DbDataKit.Host): before the host starts a service other than the console, it asks the console in its container
  (`instance list --offline --format json`), and when the console does not list the service, runs `setup invite <service> --url https://console:7800
  --minutes 15 --format json` there and writes the `request` text it answers with into the service's host folder as `join-request.yaml`, owned by
  the image's account, mode 0600 (create-new, fchown on the open file, rename).
- `setup invite --format json` gives `request`: the join request's text (`JoinRequestFile.Text()`).
- The host waits up to 180 s at its start for the console's health check; a service started before the console is ready is joined by the watch
  and started again.
- The Gateway's container gets one fixed variable from the host: its management API on the container's addresses.

## Not built yet

- The test with the real images (console and Runner) in the images job.
- docs/host-service.md, docs/install.md.

## Questions and defaults

(to be written as proposals)
