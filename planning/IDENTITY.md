# IDENTITY: the directory of people, kept by each Gateway group

## Goal

Each Gateway group has one directory of people, groups, role assignments, sign-in clients, access tokens and service accounts:
its identity home, the group's identity module. Every sign-in goes through a home: end users, apps and the Gateway's agents at the home of their
Gateway group, and people at the console at the home of the Gateway group `identity.home` names. The console keeps no people of its own except a few
local break-glass administrators, who sign in when the home cannot be reached. Roles are one vocabulary of assignments, agents get one kind of token, and Windows and Entra sign-ins arrive at the home only.

## What exists today

- **A directory per Gateway group, with the console's break-glass accounts beside the one it signs in through.** The home keeps people, groups, members, role assignments, group mappings,
  sign-in clients, signing keys, access tokens and service accounts in the Gateway group's state (`Shared/src/DbDataKit.Identity`). The Gateway's
  home is on in every Gateway that serves https, and the console signs people in through the home of the Gateway group its `identity.home` names
  (`ConsoleHome`, `FederatedUsers`; `Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"). The console's own accounts are
  break-glass administrators: an account has no role, and the console gives its own accounts `admin` (`ConsolePeople`, an `IHostRoles`).
- **One vocabulary of roles.** A person's roles on the console (`app:console`), on a server and in an app are the home's assignments and group
  mappings, named as server roles (`admin`, `viewer`, ...); on a server they are bounded by the ceiling the server gave the console when it joined.
- **One kind of agent token.** An MCP client's token is one of the home's `ddk_` access tokens, which the console asks the home to make for the
  client's owner (a person of the home, or a service account an administrator registered the client for) and checks at the home at each call
  (`HomeAccessTokens`; `docs/agent-tools.md`, "MCP clients"). The Gateway's modules accept the same tokens. The Runner and the Workspace accept
  only the console's tokens: an agent reaches them through the console's `/mcp`.
- **The home's sign-ins from outside have a screen.** The Gateway's **Identity home** page sets Windows and Entra ID in the group's `server.yaml`;
  the Entra app's secret is a `vault:` reference (`DbDataGateway/README.md`, "Signing in through Entra ID").
- **Two Windows sign-ins.** The home's Windows upstream with mapped groups, and the Gateway's Flight sign-in by account name on Windows.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Proposed decisions

### IDENTITY-P3: The console sends vault connections to Gateways (awaiting the owner)

Tess sets up Entra ID sign-in on the **Identity home** page of the Gateway group `edge`, which has two instances. The Entra app's secret is
`vault:corp/identity/entra#client-secret`. The console keeps the vault connection `corp` on its Connections page, and sends vault connections to a
Runner before a connection that reads from them, but never to a Gateway. A Gateway reads vault connections only from the files in the `vaults/`
folder of its data directory (`docs/vaults.md`, "Where a service finds its vault connections"). So Tess has to write `vaults/corp.yaml` by hand on
both instances before anyone can sign in through Entra ID, and the page cannot do it for her.

- Option A (recommended): the console sends vault connections to Gateways as it does to Runners, so Entra ID sign-in is set up from screens alone,
  and a new instance of the group gets the file without anyone writing it.
- Option B: the files stay written by hand. The **Identity home** page and `DbDataGateway/README.md` say which file to write on each instance.

## Open designs

### The console's ceiling and the home's assignments

A person's roles on a server are bounded twice today: by the home's assignment on that server and by the ceiling the server gave the console when it
joined. To settle: whether the ceiling stays as the server's own limit on what any console may ask for (a server's protection against a console
that is taken over) or the home's assignments alone decide. Under TRUST the ceiling is set at the join and carried in the trusted suite peer's suite certificate, which the
signer issues from the join (`planning/TRUST.md`, "A trusted suite peer's certificate").

### Groups and roles on the Gateway

The Gateway's data sources and row and column rules match the home's groups, while its management, store and MCP modules match roles, and group
mappings feed both roles and attributes. To settle: whether data access keeps matching groups or moves to roles, and what an administrator sees
when they ask what a person may read.

### Where user-defined roles and action principals live

Roles an administrator defines (AGENTTOOLS, the open design on a permissions model) and the principal an action runs as in each channel (ACTIONS-3)
both need a home. With a directory per group, which home holds them is part of this design (see "Several identity homes in one install"); to settle with those subjects: the shape of a user-defined role, and where the
approval records of an action's grants are kept.

### Identity groups

Today a home is the identity module's records in one Gateway group's state database: every instance of that group serves it, its signing keys
are protected with the group's key, and its issuer is the group's sign-in host. The identity tables carry no group, so two Gateway groups on one
database would share one set of records. The direction: an **identity group** is a home of its own, and a Gateway group serves one.

- **Served by one or more Gateway groups.** A DMZ Gateway group serves sign-in for the internal identity group where outside browsers reach it,
  so a person stays one identity and an app gets its tokens from its own Gateway group. Each serving group has its own issuer and signing key,
  which the identity group publishes, so one serving group's key is revoked alone.
- **Keyed by identity group.** The identity tables carry the identity group, so several identity groups share one state database and keep their
  own people.
- **Trust zones.** A Gateway group that serves an identity group holds signing keys for its people and writes to their records, so a taken-over
  serving group could sign tokens for them. A serving group outside the identity group's trust zone is an administrator's explicit choice, and
  the console says what it allows when it is made.
- **Administrators.** Administrators are people of an identity group like any other, and use the servers it serves. What separation of
  administrative work needs, if anything beyond composition: an identity group for the console and its own Gateway and Runner, and separate
  identity groups for the Gateway and Runner groups that serve users, may be enough, with the console guiding a person to that shape. Other
  options to weigh: administrative work only through the console's identity group, or the console's own records kept apart from a group's.
- **Separate identity groups stay separate.** One person in two identity groups is two identities. Linking them (an upstream provider both
  trust, such as Entra's object id, a link an administrator records, or people copied) is settled only if a case needs it, with which names the
  Gateway's row rules and the audit match.
- **The console's identity group** is the one `identity.home` in its `settings.yaml` names.
- **Who may be in an identity group.** Today any Windows or Entra sign-in that succeeds makes a person in the home, with no roles unless a
  group mapping gives them some; Entra's tenant can limit it on its side ("assignment required" on the app registration), Windows has nothing.
  An admission rule per identity group lists the upstream groups whose members may have an identity there (`corp\dbdatakit-admins` and
  `corp\developers` for the console's, `corp\employees` for the one that serves users). A sign-in from anyone outside them is refused before a
  person is made, and audited; a person whose groups no longer match is disabled at their next sign-in, not deleted. To settle: whether
  invited people are held to it too, and how the rule is shown where groups are mapped to roles.

## Needs from other subjects

- CONFIG: the open design "How administrators are recognised when the directory changes" is answered by the console's break-glass administrators
  (its own accounts, which hold `admin`; `Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"); what is left there is how a renamed
  console keeps its passkeys.
