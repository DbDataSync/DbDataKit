# CERTIFICATES: enterprise certificates on user-facing endpoints, and self-renewing management certificates

## Goal

The console and the Gateway's user-facing endpoints can serve a certificate from the company's Active Directory Certificate Services, checked before it is
served, with the previous one kept, renewed during the day about a week before it expires while an administrator is notified and can verify the result.
The management ports keep their self-signed certificates; each server renews its own automatically, and the console and the server trust both the old
and the new certificate until the old one expires or an administrator removes it, so a renewal never breaks a link. A certificate that will not load
never turns a server into plain HTTP.

## What exists today

- Every service, the Gateway included, makes, keeps and serves its self-signed management certificate with `DbDataKit.Hosting.Certificates`
  (`ManagementCertificate`, `DirectoryCertificate`, with the PFX's password in the service's own secret store, `StoredPfxPassword`); the Gateway's
  group shares one certificate through `ICertificateShare`. The console renews the certificate of every server that joined it, and its own, over
  the link the old certificate secures, and each side keeps a trust list of the other's certificates, so a renewal keeps every link
  (`docs/install.md`, "Renewing the management certificates"). The shared `cert` command has `status` and `renew`
  (`Shared/src/DbDataKit.Hosting.Cli/CertCommand.cs`).
- An AD CS enroller exists as a library and nothing exposes it: `DbDataKit.Hosting.Certificates.Windows` has CA discovery (`CaDiscovery`), the template
  catalogue, the request (`CertificateBuilder`, `AdcsEnrollment`, `AdcsCertificateEnroller`), pending requests (`PendingEnrollmentStore`,
  `EnrollmentCompletion`) and the store. Its commands lived in the deleted Sync server; its messages still name `dbdatasync config cert retrieve`, which no
  longer exists. It has not run against a real CA since it moved into the shared package.
- The design here comes from a 2026-11-02 proposal on an old branch (in git under the old plans folder's `needs-review/`). The owner dropped its rename of
  the console to "DbDataKit Studio" (2026-11-17); its command line is the open design below, where its diagnostic command is named `check`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Needs from other subjects

- ALERTING-4: a notification when a management certificate is inside its renewal window and not renewed; the console's Servers page shows the
  warning meanwhile.

## Proposed decisions

### CERTIFICATES-P1: one 365-day lifetime for every management certificate, and the Gateway loses its own renew call and button

Awaiting the owner. The Gateway made its self-signed certificate for 825 days (`tls.selfSignedValidityDays`) and had `POST
/api/v1/certificate/renew` and a Renew button on its TLS page. On the shared library it lasts 365 days like the others, the setting is gone, and the
call and the button are gone. Example: an administrator who wants a Gateway's new certificate now opens the console's Servers page and waits for the
console's next pass inside the window, or, on a Gateway that has not joined a console, runs `dbdatakit-gateway cert renew`. A `server.yaml` that still
sets `tls.selfSignedValidityDays` stops the Gateway at start with its unknown-key error (DBP-104) naming the key; the administrator removes the line.

- One lifetime and no renew call on any server (recommended, built): a renewal is always the console's four steps, so no call can break a link,
  and every service behaves the same.
- Keep a renew call that renews through the console (a button on the Servers page that runs the console's renewal of that server at once). Not
  built; it adds a screen and an audit verb.

### CERTIFICATES-P2: the console renews on weekdays from 09:00 to 16:00 of its own clock, and at any hour inside the last 7 days

Awaiting the owner. The row says "in daytime hours". Built: Monday to Friday, 09:00 to 16:00 in the console machine's local time zone; with fewer than
7 days left, or when the certificate no longer covers the machine's names, at any hour. Example: a Runner's certificate enters its 30-day window on
a Saturday; the console renews it on Monday at its first hourly pass after 09:00. A console in UTC managing servers in another time zone renews by
its own clock.

- Weekdays, 09:00 to 16:00 of the console's clock, urgent below 7 days (recommended, built).
- Hours set in `settings.yaml` (more to learn and test, no one has asked for it).

### CERTIFICATES-P3: the console switches its own certificate only once every server lists it, until 7 days are left

Awaiting the owner. The console adds its next certificate to each server's list, then serves it. When a server is unreachable, the console waits;
with fewer than 7 days left it switches anyway, and the server it could not reach must join again. Example: a Gateway is off for the whole window
except the last week; the console switches on the 24th day, and that Gateway's calls to the console fail until it is joined again from the Add a
server screen.

- Wait for every server, then switch when urgent (recommended, built): one unreachable server never lets the console's certificate expire.
- Never switch while a server is missing: the console's certificate can expire and every link breaks.

### CERTIFICATES-P4: the last certificate on a trust list stays after it ends

Awaiting the owner. An entry is removed once its certificate has ended, except the last one of a list, so the console can still reach a server that
was off until after its certificate ended and renew it over the old link. Example: a Runner powered off for 13 months comes back with its old
certificate; the console still accepts it, renews it at once (urgent) and the link stays without a new join. The cost is that an ended certificate
stays trusted for that one server until the renewal.

- Keep the last entry (recommended, built).
- Remove every ended entry: the server must join again.

## Open designs

Not scheduled. Each becomes tasks only when the owner schedules it. The subject's earlier tasks became the first design below when the plan CONTAINERS moved
the console and the Gateway into Linux containers, where the AD CS enroller (which needs a domain-joined Windows host) cannot run (owner, 2026-12-06:
low priority, an open design with its concepts and no tasks).

### Certificates under the host service

**What.** Where certificates live once the services run in containers under the host service (`planning/plans/CONTAINERS/DIRECTION.md`):

- **On Windows, user-facing certificates are the front's.** The host service's Windows front (CTRHOST-8) serves each address's certificate from the
  machine's certificate store through HTTP.sys. A machine enrolled with AD CS autoenrollment gets and renews its certificate with no code of the
  suite's; the front only names the certificate (by template or subject) and picks up the renewed one. The enroller below then serves the cases
  autoenrollment does not: a template that needs a request, a name the machine's own account cannot request.
- **The enroller runs in the host service**, which is on a domain-joined Windows host with the machine's identity and can make the DCOM calls, not in
  the console's or the Gateway's container.
- **On Linux**, a user-facing certificate is imported (part 3 and 4 below) or enrolled by the Linux enroller (below).
- **Management certificates** between the console and the services stay self-signed, with trust lists and renewal (`docs/install.md`, "Renewing the management certificates"), whether the
  services share a machine or not.

**Why.** The enterprise CAs accept requests only over RPC/DCOM from Windows, and the services that need a certificate now run in Linux containers.

**The work as it was planned.** The parts below were this subject's tasks. Their numbers are kept so the parts can refer to each other; they are
not task ids.

1. The AD CS enroller behind the shared `cert` command of the console and the Gateway, run on a domain-joined Windows host for its own user-facing endpoint: `cert discover`, `cert templates`, `cert enroll --template <name> [--name <dns name> ...]`, `cert retrieve` (a pending request); an issued certificate goes through part 3 and part 4. The enroller's messages name these commands. An `ICaSubmitter` seam so the logic is tested without a CA. *Its test would be:* tests with a fake CA on Linux CI: issued, pending then retrieved, denied, failed; nothing is left behind after each outcome; a unit test reads the message of a pending request and finds a command that exists; the Windows job covers the DPAPI-protected pending key.
2. A check against both real enterprise CAs, from a Windows host with an administrator's own account: discover, templates, enroll and retrieve for a test name; the template settings that work (serverAuth, "supply in the request" for subject and names, Enroll permission, manager approval or not) are written down. It would build on: part 1. *Its test would be:* by hand, because no CA is in CI: the checklist and its result are in `Shared/src/DbDataKit.Hosting.Certificates.Windows/README.md`; anything the move broke is fixed with a unit test.
3. `CertificateImporter` in `DbDataKit.Hosting.Certificates`: validate a PFX before anything is written (the key matches, valid now, serverAuth, its names cover the host names it is given for: one name, a wildcard, or every name on the Gateway's host-name list for the default certificate; a chain that does not build is a warning), replace atomically keeping the previous one, re-protect with a fresh random password; at start, a current certificate that will not load falls back to the previous one with a loud log line and a degraded status, never plain HTTP. *Its test would be:* tests on Linux and Windows: valid, expired, wrong key, wrong names, wrong EKU, corrupt PFX, wrong passphrase; a failed import leaves the served certificate; no key or password in plain text on disk; the fallback at start is logged and reported.
4. Replacing a user-facing certificate: stage (stored, not served), activate (swapped in process where the listener allows, else at the next restart, which is reported), check what is served, keep the previous one; on the console and the Gateway, from `cert` and from the console's server screen through the relay (administrator only); a staged certificate can be discarded (`DELETE /api/v1/certificate/stage`). It would build on: part 3. *Its test would be:* tests on the console and the Gateway: staging changes nothing served; discarding a staged certificate removes it and changes nothing served; activating swaps and reports the fingerprint; a bad PFX leaves the served certificate; a sentinel test finds no key or passphrase in any response, log line or audit entry.
7. Renewal of an enterprise certificate on a user-facing endpoint: during the day, about a week before expiry, a host that can enroll itself (part 1) requests the new certificate and replaces it (part 4), and notifies the administrator to verify it; a host that cannot enroll notifies the administrator well before expiry instead; days left show in `cert status`, `service check` and the console. It would build on: part 1, part 4, ALERTING-4. *Its test would be:* a fake clock inside the window renews once and only in daytime hours (a second run does nothing); outside it nothing happens; the notification is raised in both cases.
8. Renewal of the certificate of a name on the Gateway's host-name list (`docs/serving-layer.md`, "Host names"), each name or wildcard on its own: the same window, daytime hours and notifications as part 7, through part 3's importer, served without a restart. It would build on: part 3, part 7. *Its test would be:* a fake clock inside one name's window renews that name only, and the public and Flight SQL listeners serve the new certificate without a restart.

**Needs.** ALERTING-4: the notifications of a renewal and of a certificate near expiry.


### A command line that runs no server, for certificates

**What.** A person on a domain-joined Windows workstation acts as coordinator and certificate publisher for a service on Linux, which cannot reach the
enterprise CA. The command line signs in to the console as that person, makes the key in memory, requests the certificate from the CA, and sends the PFX
to the service through the console (part 4's replacement), so no private key is copied by hand. It holds no credential of its own for a server and
needs to reach only the console and, for issuing, the CA and a domain controller; servers are reached through the console's relay.

**Why.** The CAs (below) accept requests only over RPC/DCOM from Windows, while the services that need a certificate may run on Linux.

**The CAs, as found on 2026-11-02.** Both enterprise CAs accept RPC/DCOM enrollment. The new CA publishes nothing else (no CES, HTTPS not listening). The
legacy CA publishes CES and `/certsrv`, but its CES answers 503 and the server may be retired, so a client for it is not worth building. The only path that
works today is RPC/DCOM from a domain-joined Windows host. The template must have the serverAuth EKU, "Supply in the request" for the subject and subject
alternative names (a template that builds the name from AD would name the workstation), Enroll permission for the administrators' group, and no manager
approval unless the pending flow is accepted (part 2 records the real settings).

**The starting point: what the 2026-11-02 proposal had decided.** It was written for a console renamed "Studio" and a tool named `dbdatakit`; the owner
dropped the rename, and the rest is the starting point until the owner settles this design.

- *Packaging.* One build for Windows and Linux on the shared command framework (`DbDataKit.Cli`: nouns, verbs, `--format json`, a schema per verb), read
  by the docs checker. Exit codes: 0 success, 1 failure, 2 usage, **3 not signed in**. Windows-only verbs (issue, discover, templates) check the
  operating system and say plainly what to run where.
- *Finding the console and the server.* A file `dbdatakit.yml`, found by walking up from the current directory (the git and `global.json`
  convention) or named by `--config`; a user-level file (`%APPDATA%\DbDataKit\dbdatakit.yml`, `~/.config/dbdatakit/dbdatakit.yml`) is merged
  underneath, the nearer file winning per key. It holds no secrets, so it can be committed: the consoles by name with their address and the
  fingerprints accepted for the console's own certificate, and per server the DNS names, CA and template its certificate is requested with. The console
  is chosen by `--console <name-or-url>`, then the variable servers already use to say where the console is, then `default:` in the file, then the only
  entry; otherwise an error lists the names. A server is named by `--server`, a name the console lists; a command that needs one and gets none lists
  the choices.
- *Trust on first use for the console's certificate.* When the system does not trust it, the command shows its subject, issuer, dates and fingerprint
  and asks, like an SSH host key; a script passes `--trust <fingerprint>`. It is saved in the user-level file only when the person says so. There is no
  "skip verification" flag.
- *Sign-in by device code*, in the shared sign-in controllers so any host that has them offers it. `POST /api/auth/cli/start` (anonymous, rate limited)
  returns a 256-bit device code, an 8-character user code, the approval link, an expiry of **10 minutes** and a polling interval, and records the
  caller's address and a label such as `dbdatakit on WS-ADMIN01`. The approval page needs a signed-in person and shows the code, the label, the
  requesting address and the console's own certificate fingerprint (to compare with the one the command prints), with Approve and Deny; wrong codes are
  rate limited and say nothing about other codes. `POST /api/auth/cli/poll` (anonymous, rate limited) answers pending, denied, expired, or approved
  with a session, once. The session is an ordinary session of the **approving person**, with their roles, labelled `cli` in the audit, for the shared
  lifetime (12 hours, not sliding), sent as the session cookie so every existing policy applies. Methods: `browser` (the default: a link and a code,
  the browser opened when it can), `code` (never opens a browser; chosen over ssh or without a display), `local` (terminal only: someone on the
  console's host approves the code with a console command that writes to the state database the way `user invite` does; in the first version) and
  `windows` (negotiates with the workstation's signed-in identity against the existing Windows sign-in). The session is cached per console,
  protected (DPAPI for the current user on Windows, a 0600 file elsewhere). A `401` becomes "not signed in to <console>; run login" with exit code 3;
  nothing signs in again silently.
- *The flow.* Sign in; discover the CA and template (LDAP with Kerberos); an ephemeral RSA key (3072 bits unless the template asks for more) and a CSR;
  submit over RPC/DCOM; on *issued*, a PKCS#12 in memory with the leaf, the chain the CA returned and the key, encrypted with a one-time passphrase;
  stage it on the endpoint through the relay, activate it, check what is served (part 4), delete the key and the pending record. A request
  that needs manager approval is *pending*: its key is kept on the workstation, protected with DPAPI for the current user, until it is retrieved,
  denied or swept after **14 days**. An `ICaSubmitter` seam keeps the logic testable on Linux CI.
- *Commands of a first version.* `login`, `logout`, `whoami`; `show` (what the configuration resolved to, from which files); `server list`,
  `server status`; `cert status` (served certificate, days left, a staged one waiting), `cert discover`, `cert templates`, `cert issue`,
  `cert push --pfx` (the same from a PFX already in hand), `cert retrieve --request-id`, `cert sync` (every endpoint in the file inside its renewal
  window); and `check`.
- *`check`, the diagnostic ladder.* It walks a ladder and stops at the first failure with its cause and, when only the host can repair it, the exact
  command to run on that host: (1) configuration: which file, which console, which server; (2) reaching the console: DNS, TCP, then its TLS state
  (trusted, untrusted with its fingerprint, expired, wrong name, plain HTTP on a TLS port); (3) sign-in: which methods the console offers, whether a
  session is cached and valid, which roles; (4) each server: reachable through the relay, its trust entry matches what it presents (if not, "its
  certificate is not on the trust list; pair again or add the new fingerprint"), health, days left, a staged certificate waiting. It cannot repair a
  server that does not answer; it prints the host's command instead. The verb is `check`, as for services (`service check`).
- *An expired console certificate.* The command shows the fingerprint and asks, or takes `--trust <fingerprint>`; the approval page in a browser shows
  a certificate warning the person clicks through after comparing fingerprints, or the `local` method avoids the browser. The console's own certificate
  is renewed on the console's host.

**Open questions.**

- Its name: `dbdatakit` is the console's own command line (`docs/architecture.md`), so this is either a mode of `dbdatakit` or a separate tool with
  another name.
- Sign-in: the device-code approval above, or a personal access token.
- The key passes through the console in memory on its way to the service. The console is already trusted with every relayed call and nothing logs
  bodies, but it is new exposure; a direct path from the command line to the service would avoid it, at the cost of a second credential model.
- Device-code consent phishing: someone could get a person to approve a code. The page shows the label and the requesting address, codes last 10
  minutes, and the session has only the approver's own roles.
- Unattended renewal: a scheduled `cert sync` cannot approve a sign-in, and sessions last 12 hours, so a person runs it; a service identity for it is
  a later design.
- A pending request keeps an encrypted key on the workstation for up to 14 days.
- Real CA behaviour is unproven since the enroller moved into the shared package (part 2), and a wrong template is silent at the CA (the
  importer's name check catches it).

### A Linux enroller

A Linux host enrolls and renews its own certificate, through CES (certificate enrollment web services) or a `certmonger` wrapper, behind the same enroller
interface as part 1, with CA and template discovery over LDAP with Kerberos. It waits for the CA team to publish Kerberos-authenticated CES on the
new CA (it publishes none today, and the legacy CA's CES answers 503) and to grant the Linux machines' computer accounts Enroll on the template.

### Trusting a company CA as a kind of trust-list entry

**What.** Besides fingerprints, a trust list could hold an entry "any certificate the company CA issues for this name", the way the console's `HomeTrust`
already trusts the identity home. **Why.** A certificate the CA renews every year would need no rollover: when AD CS renews a Gateway's certificate, a CA
entry means the console never notices, while with fingerprints it must learn each new one. **Open questions:** where it applies, since management
certificates stay self-signed (the command line's trust of the console, a link to a user-facing endpoint); how the name and the chain are verified when the
enterprise root may not be in the server's store; whether a CA entry and fingerprint entries sit in one list.

## Shared areas touched

- `DbDataKit.Hosting.Certificates`, `DbDataKit.Hosting.Certificates.Windows`, `DbDataKit.Hosting.Cli` (`CertCommand`), the console's relay and server
  screens, the pairing records of `DbDataKit.Web` (shared with the join), the console's and the Gateway's management APIs.
