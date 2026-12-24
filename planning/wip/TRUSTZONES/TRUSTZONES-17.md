# TRUSTZONES-17: outbound lists in the console and the Gateway

Split into two pull requests, in order: the first builds items 1 to 3 and 7 (the lists, the gates, the console's managed servers, the host),
the second items 4 to 6 (the Gateway's data sources at four points, `address:` read on every screen, the Runner's secret check at its start).

## Built so far

Nothing yet.

## Choices

- The Gateway's list is `gateway/outbound.yaml` of its configuration folder (format `gateway-outbound/1`, the key `outbound:`), beside
  `gateway/signatures.yaml` and `gateway/host-names.yaml`, so it is part of the Gateway's part in the console's repository. Example: Ana sets
  `https://login.example.com` on the Gateway's Settings page; the file is written, the console takes it into `servers/<id>/gateway/outbound.yaml`.
- The console's list is `outbound.yml` at the root of its configuration repository (format `console-outbound/1`), kept in git like `alerts.yml`.

## Open questions

None yet.
