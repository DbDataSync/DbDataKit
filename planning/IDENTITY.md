# IDENTITY: one directory of people, kept by the Gateway group

## Goal

An install has one directory of people, groups, role assignments, sign-in clients, access tokens and service accounts: the identity home, which is
always the identity module of the install's Gateway group. Every sign-in goes through it: end users at the Gateway, people at the console, apps and
agents. The console keeps no people of its own except a few local break-glass administrators, who sign in when the home cannot be reached. Roles
are one vocabulary of assignments, agents get one kind of token, and Windows and Entra sign-ins arrive at the home only.

## What exists today

- **Two tables of people.** The console keeps its own accounts (passkeys, invitations, the roles Viewer and Admin; `Shared/src/DbDataKit.State/Identity/IdentityModule.cs`,
  and still the older `UserStore`, `SessionStore` and `InviteStore`, chosen in `SessionAuthRegistration.cs` when no layout is set). The home keeps
  the same tables in its own server's state, with groups, members, role assignments, group mappings, sign-in clients, signing keys, access tokens and
  service accounts (`Shared/src/DbDataKit.Identity`). A console that signs people in through a home copies each of them into its own table
  (`FederatedUsers`).
- **Three places the home can be.** The Gateway's `identity` module, off unless its `server.yaml` turns it on (`GatewayModules.cs`); a home on its
  own, `dbdatakit-console identity run` (`IdentityHost.cs`), with its own `dataprotection/` key ring, no Entra or Windows sign-in, an audit file and
  pairing by code only; or no home, where the console is its own. The container host runs only the console, Gateway, Runner and Workspace images,
  and the console image never passes `--identity-home`, so a container install can use only a Gateway home, and its console cannot use any.
- **Four kinds of role.** The console's Viewer and Admin (also a column on the home's accounts); the five server roles, bounded by the ceiling a server
  gave the console when it joined; the home's assignments and group mappings; and the Windows groups `AdminGroup` and `ViewerGroup` of the
  console's settings.
- **Two kinds of agent token.** The console's `ddka_` tokens for MCP clients (`AgentStore`), and the home's `ddk_` personal access tokens and
  service accounts, which the Gateway's modules accept.
- **Three Windows sign-ins.** The console's Negotiate with configured groups (`WindowsSignIn`), the home's Windows upstream with mapped groups,
  and the Gateway's Flight sign-in by account name on Windows.
- **Code that converts an old form:** the Gateway's home moves its signing keys from the earlier secret `dbdatakit:gateway:identity:signing-keys`
  (`GatewayIdentityModule.cs`).
- **The docs disagree with the code and with each other:** `docs/architecture.md` says the Gateway hosts the home by default and that the console
  signs people in through it; the Identity README, `DbDataKit/README.md` and `docs/suite-listeners-and-auth.md` describe a standalone home with
  screens and Windows sign-in it does not have, and planned feeds that are built.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| IDENTITY-1 | The Gateway group's identity module is the home of every install: always on in a Gateway; the console signs people in through the home of the Gateway group it joined, set up by the join (the console registers itself as the home's sign-in client and keeps the client secret in its own secret store), with no `--identity-home` flags; the console's Users and Invite screens edit the home's people; the console keeps only its local break-glass administrators (invited with `dbdatakit-console user invite --role admin` on its machine), who sign in when the home cannot be reached, and its own account table holds nothing else; a container install signs people in at the console through the home with no manual step | | L | an end-to-end test on the host's containers: the console and a Gateway joined by invite, a person invited at the console signs in to the console and to a Gateway app through the home; with the Gateway stopped a break-glass administrator signs in to the console and anyone else is refused |
| IDENTITY-2 | One vocabulary of roles: the console's Viewer and Admin become assignments on the console in the home; the `role` column of an account goes; Windows and Entra groups map to roles only through the home's group mappings (the console's `AdminGroup` and `ViewerGroup` settings go); app roles and server roles are the same assignments | IDENTITY-1 | M | tests: a person's roles on the console, a Runner and an app come from the home's assignments and group mappings alone; no code reads `UserRole` |
| IDENTITY-3 | One kind of token for agents and service accounts: the home's `ddk_` personal access tokens and service accounts are accepted by the console's `/mcp` and every server; the console's `ddka_` tokens and their store go | IDENTITY-1 | M | tests: an MCP client signs in to the console and to a Gateway with the same kind of token; no code makes a `ddka_` token |
| IDENTITY-4 | What leaves: the home on its own (`IdentityHost`, `dbdatakit-console identity run` and its `state-*` verbs, its `dataprotection/` key ring, its audit file, its pairing by code), the console's older `UserStore`, `SessionStore` and `InviteStore`, the console's own Windows sign-in (`WindowsSignIn`; Windows sign-in arrives at the home), the conversion of the Gateway home's signing keys from the earlier secret, and every doc passage about them | IDENTITY-1, IDENTITY-2, IDENTITY-3 | M | the suites pass with those types gone; the removed verbs are answered as unknown verbs |
| IDENTITY-5 | One description of identity: `Shared/src/DbDataKit.Identity/README.md` describes the home as it is, and `docs/suite-listeners-and-auth.md`, `DbDataKit/README.md`, the Gateway README, `docs/install.md` and `docs/configuration.md` agree with it and the code (how the home is turned on in a container install, who signs in where, what happens when the home is down) | IDENTITY-4 | S | the docs check passes; the disagreements listed under "What exists today" are gone (checked by hand: doc pages) |

## Open designs

### The console's ceiling and the home's assignments

A person's roles on a server are bounded twice today: by the home's assignment on that server and by the ceiling the server gave the console when it
joined. To settle: whether the ceiling stays as the server's own limit on what any console may ask for (a server's protection against a console
that is taken over) or the home's assignments alone decide.

### Groups and roles on the Gateway

The Gateway's data sources and row and column rules match the home's groups, while its management, store and MCP modules match roles, and group
mappings feed both roles and attributes. To settle: whether data access keeps matching groups or moves to roles, and what an administrator sees
when they ask what a person may read.

### Where user-defined roles and action principals live

Roles an administrator defines (AGENTTOOLS, the open design on a permissions model) and the principal an action runs as in each channel (ACTIONS-3)
both need a home. With one directory the home is the natural place; to settle with those subjects: the shape of a user-defined role, and where the
approval records of an action's grants are kept.

### An identity for the console itself

The console has no identity of its own toward a server: it calls as the person it relays for, or as itself at a fixed level. Unattended work (the
renewal of certificates, scheduled agents, knowledge runs) needs one. To settle: whether the console gets a service account in the home, and what it
may do.

## Needs from other subjects

- CONFIG: the open design "How administrators are recognised when the directory changes" is answered by IDENTITY-1's break-glass administrators;
  what is left there is how a renamed console keeps its passkeys.
- INSTALLER-20: the home on its own no longer needs a way to join once code pairing goes; IDENTITY-4 removes it.
