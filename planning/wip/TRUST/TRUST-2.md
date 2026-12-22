# TRUST-2 (work in progress)

Every call between trusted suite peers on the standard, and the schemes it replaces removed.

## Order (adapter first)

1. Servers' management listeners (Runner, Workspace, Gateway, ODBC proxy) present their suite certificate and take a peer's client
   certificate; the console's token is checked against the console key of the policy, with the server's own certificate's ceiling,
   and only from a connection whose certificate is the console's.
2. The console calls each server over mutual TLS, expecting the server's kind, group and instance; the trust list and its rollover go.
3. The host's calls to the console use its suite certificate on the console's listener for peers; the signed requests go.
4. The Runner's calls to a Gateway (data changes, lineage) use the standard and the policy; the code pairing goes.
5. The ODBC proxy takes only suite certificates and decides each source read by the policy; the grant goes.
6. The command lines that used codes use a person's access token.
7. Pairing codes, announcements, the bundle, the removed commands and screens go; the console's policy screen; the docs.

## Built so far (the branch does not build as a whole yet)

Builds: `Shared/src/DbDataKit.Web`, `DbDataKit.Trust`, `DbDataKit.Serving.Notify`, `DbDataKit.Deploy`, `DbDataKit.Runner.Client`,
`DbDataRunner.Server`, `DbDataWorkspace.Server`. Their tests are not converted yet.

- Library: `SuiteListener` / `UseSuiteHttps` (a server presents its suite certificate, or its own certificate until it joined, and takes a
  peer's certificate when one is sent), `SuiteAccess` (the console's token only from the console's certificate; another peer's call only in an
  area the server names for the path and the policy gives the peer's group, as a role; a 403 names the missing rule), `PolicyConsoles` (the
  console's token key from the policy, the ceiling from the server's own certificate), `SuiteClient` (a peer's client: its certificate, the
  expected kind and group), `SuiteTrustServices.Folder` (a server makes its trust folder before its host is built), `LazySuiteKeys`,
  `LocalSuiteIssuer.AdmitAsync` / `Publish` / `Policy` / `ConsoleKey` / `Rules` (tests admit a server and publish a policy with the console key).
- `instances.yaml` entries carry `peer: dbdatakit:<kind>:<group>:<instance>` in place of the fingerprints and key fingerprint; an entry with no
  `peer` is refused naming the file and the server. `RegisteredInstance(InstanceId, Name, Url, Kind, Group, ApiVersion, JoinedAt, Ceiling, Generation)`.
- The `trust` state module drops `paired_client` and `pairing_code` (migration 4); `scripts/state_tables.txt` lines removed.
- Removed from `DbDataKit.Web`: PairingClient, PairingCodes, PairingCodeIssuer, PairingService, PairingEndpoint, PairingStores, PairingVerbs,
  PairedClientsFile, ConsoleAnnouncer, CertificateStatusEndpoint, OwnCertificate, TrustedCertificates, KeyRotation, ConsoleKeyRotation,
  JoinedConsoles, ManagementCertificateEndpoints (the renewal routes; `UseHttps(ServedCertificate)` and `ManagementCertificateUpkeep` kept in
  `ManagementCertificateUpkeep.cs`). `ServerJoin.RunAsync` takes the trust folder and requires a suite certificate in the answer.
- Runner: suite listener, `SuiteAccess`, `PolicyConsoles`; pairing verbs, announce, key rotation, renewal routes gone; the Gateways it tells
  are `gateways:` in `runner.yaml` (`RunnerGroupConfig.GatewaysKey`, https addresses), called with its certificate (`GatewayCalls.Handler`);
  `gateways.json`, `gateway add|list|remove`, POST/DELETE `/api/v1/gateways` gone (GET stays: links and counters). Recovery kind
  `gateways-list` removed.
- Workspace: as the Runner; `server pair|clients|unpair` gone.
- `RunnerPublishClient` calls only through a link (`ForLink`); `RunnerClientStore`, `PairedRunner`, `PairAsync`, `ForKey`, the `server`/`code`
  arguments and the unused `PromoteToGroupAsync` are gone; `DbDataKit.Deploy` callers updated.
- Gateway (in progress, not built yet): management listener on `SuiteListener`, `SuiteAccess` with `PeerAreas` (`POST /api/v1/cache/changed`
  area `data`, `GET /api/v1/lineage` area `lineage`, both as Publisher; `DbDataKit.Serving.GatewayPeerAreas`), instance id from
  `GroupIdentity`, pairing/announce/key rotation/renewal routes, `GET /api/v1/clients`, `POST` pairing code, `pairedClients` in server.yaml,
  server pair verbs gone; the management certificate's group share gone (`GroupCertificate` keeps only the public listener's certificate).

## Left (in this order)

1. Gateway: `AppsRemote` (apps `--to --code`), then build; `GroupCertificateTests` for the public share only.
2. Desk command lines on a person's access token (Store `StorePublishing`/`StoreProxies`, Gateway `AppsRemote`, the console's `group-key take`
   in `ConsoleGroupKeys`): the Gateway takes a person's personal access token (`Authorization: Bearer ddk_...`, `HomeCallers`/`StoreCallers`) on
   its management API from a caller with no certificate, roles from the home's `server:<id>` roles; the command checks the Gateway's
   certificate against `--suite-root sha256:<hex>`. Proposal TRUST-P4 (below).
3. ODBC proxy: `ProxyServer`/`ProxyCli` pairing and `OdbcProxyListener`: suite listener, `SuiteAccess`, every source read decided by
   `MayReadSource` (refusal names the source and the caller's group); remove `OdbcProxyGrant*`, `x-odbc-proxy-grant`; the Gateway's/Runner's
   proxy client (`Shared/src/DbDataKit.OdbcProxy`) presents the caller's suite certificate; the lab's `odbc-proxy-read/Program.cs.txt`.
4. Console: relay over `SuiteClient` with `instance.Expect` (`ConsoleRelay.ClientFor`, WebSocket), `ConsoleInstances` (pair, probe),
   `ConsoleCertificateRenewal` and `ServerAreaOperations` certificate screen and link (`PairingCodeIssuer`), `ConsoleGroupKeys` code pairing,
   `ConsoleCli` (`server pair|pending-list|confirm|reject|link`, `instance add`, code input of `server join`), `ConsoleHost` wiring,
   `ConsoleSigningKey`/`ControlRunApproval` key in the policy (`PublishedPolicy.ConsoleKey` is already published), the Link: writes the
   Gateway's address to the Runner's `gateways` and a `call` rule (`areas: [data, lineage]`) into `trust-policy.yaml`; the policy screen
   (GET/PUT the text of `trust-policy.yaml`, checked by `TrustPolicy.Read`).
5. Host: `ServiceJoins` signed requests to the console → its suite certificate on 7802. Windows front passes peers' calls through.
6. Web: `PendingServers`, `linkServers.ts`, `InstancesPage` link card without codes, the policy screen; Playwright config joins by token.
7. Tests: `PairableServer` and every suite that pairs (Server.Tests 34 files, Gateway Config 28, Servers.Tests 21, Runner 8, Web 7,
   Workspace 5, Serving.Notify, Build conformance, Sync CLI) admit through `LocalSuiteIssuer.AdmitAsync` and call with the console's
   certificate and a token signed with the key the policy carries.
8. Docs and planning listed in the TRUST-2 row; TRUSTZONES-7 row; `docs/ui-editors.md` rows; release notes; formats.json notes
   (`runner-group` gains `gateways`; `instances.yaml` if registered).

## Choices made

- A peer other than the console calls a server without a token: the server names the areas of its paths peers may call and the role such a
  call has; the policy's `call` rule with `areas` decides. Example: a Runner of group `eu` tells the Gateways of group `main` of a changed
  table when `trust-policy.yaml` has `- caller: runner/eu / call: gateway/main / areas: [data, lineage]`; without it the Gateway answers 403
  "the policy does not let runner group eu call the area data of gateway group main", which the Runner's counters show.
- The Gateways a Runner tells are a setting of its group (`gateways:` in `runner.yaml`), not a file of the instance, so every instance of the
  group tells the same Gateways and the console's configuration holds it.
- A server's upgrade no longer checks the console's compatibility generation from the pairing record (there is none); the console checks a
  server's generation when it calls.
- A data source's `adopt` names a server client; with pairing gone there are none, so it answers that there is no such client. To be removed
  or redesigned with publishing through the console (report as outside the task).

## Proposals to write

- TRUST-P4: desk command lines (apps `--to`, the Store's `gateway`, `group-key take`) call the Gateway or the console with a person's access
  token over TLS checked against the suite's root, not a pairing. Options: (A, recommended) the person's personal access token on the
  management API of the Gateway, which is the identity home and checks it itself; (B) every such call goes through the console's relay with the
  token.
- TRUST-P5: the Gateway keeps one shared self-signed certificate for its public and Flight SQL listeners (`GroupCertificate`), against the
  task row's "GroupCertificate goes": browsers and Flight clients reach any instance behind the group's name. Only the management share goes.

## Open questions
