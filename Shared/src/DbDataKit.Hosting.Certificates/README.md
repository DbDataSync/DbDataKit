# DbDataKit.Hosting.Certificates

`CertificateProvider.LoadAsync(CertificateOptions)` by mode:
- `File`: PFX (password via `ICertificateSecretSource`) or PEM + key.
- `Store`: thumbprint or subject in LocalMachine\My (default); requires a private key and valid dates.
- `Enroll`: `ICertificateEnroller` interface only; the product supplies the ADCS implementation (Sync has one).
- `SelfSigned`: managed PFX, RSA 2048 / SHA-256, SANs = machine name, FQDN, localhost, 127.0.0.1, ::1 plus extras. Reused until inside `RenewBeforeDays` or until the required names change, then regenerated. A separate public `.cer` is written for client trust.

Decisions
- The PFX password is random (256-bit) and comes from the injected `ICertificateSecretSource.GetOrCreatePassword`; null/empty is rejected, so there is no empty-password PFX.
- A server keeps the password of its own self-signed PFX in its secret store: `StoredPfxPassword` is the source, under `dbdatakit:server:tls:pfx-password` (`StoredPfxPassword.ServerCertificate`). `DirectoryCertificate` is the certificate of the console, the Workspace and the Runner (`tls.pfx` in the volume) on that source.
- The PFX is written to a temp file, passed to the `restrictFileAccess` callback (products plug in their ACL helper), then moved into place.
- `CertificateExpiry`/`CertificateReadinessProbe` report the rotation state on `/health`.
- `ManagementCertificate` is the certificate every service serves on its management listener, the Gateway's included: it holds the certificate in use (`ServedCertificate`, read by Kestrel's certificate selector, so a renewal needs no restart). `Upkeep(renewItself)` renews a self-signed certificate that is due and takes a certificate another instance of the group renewed; every service renews its own. `ManagementCertificateUpkeep` runs `Upkeep` every 5 minutes. Every self-signed certificate lasts `CertificateOptions.DefaultValidityDays` (365) and is renewed inside `DefaultRenewBeforeDays` (30). Design: [docs/install.md](../../../docs/install.md#renewing-the-services-certificates).
- `ICertificateShare` is the option for a group of instances that serve one certificate: the share keeps it, the first instance to renew it puts its renewal there, and every other instance takes that one at its next check. The Gateway's `GroupCertificate` is one, which keeps the certificate of the Gateway's host-name list in the group's state.
- `PlainHttpGuard.Enforce(urls, allowOverride)` refuses `http://` on any non-loopback bind (wildcards included).
