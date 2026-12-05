# APPHOSTING-1 (work in progress)

## Built so far

- `HostNameList` and `GatewayHostNames` (`DbDataGateway.Server/Tls/HostNames.cs`): the list in the group's state (group setting `host-names`), wildcard entries, a certificate per name as a secret reference, the sign-in host and default app host marks.
- `PublicCertificates`: the certificate per name for the public listener, Flight SQL and modules with a listener of their own; a public self-signed certificate covering the list, kept apart from the Gateway's own (group setting `public-tls-certificate`); the management listener keeps the Gateway's own.
- `tls.hostnames`, `apps.domain`, `identity.publicUrl`, `apps.publicUrl` removed and refused at start naming the list (`GatewayRetiredHostSettings`).
- Identity issuer and apps address from the marks; the subdomain check of app addresses reads the list's wildcards.

## Not built yet

- Management API `GET`/`PUT /api/v1/host-names` with warnings; console card; tests; docs.

## Defaults taken

- D1: The issuer's port is the listener's port. Example: the sign-in host is `data.example.com`, the public listener listens on 7820 behind a balancer on 443: the issuer is `https://data.example.com:7820/identity`, not `https://data.example.com/identity`.
- D2: No sign-in host marked: the issuer is `https://localhost:<port>`. The first name of the list is never used on its own, so reordering the list never moves the issuer.
- D3: A change of a mark takes effect for the identity issuer and the apps host's client when the Gateway starts again.
- D4: Entries are DNS names and wildcards; an IP address is refused.
