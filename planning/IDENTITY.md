# IDENTITY: one directory of people, kept by the Gateway group

## Goal

An install has one directory of people, groups, role assignments, sign-in clients, access tokens and service accounts: the identity home, which is
always the identity module of the install's Gateway group. Every sign-in goes through it: end users at the Gateway, people at the console, apps and
agents. The console keeps no people of its own except a few local break-glass administrators, who sign in when the home cannot be reached. Roles
are one vocabulary of assignments, agents get one kind of token, and Windows and Entra sign-ins arrive at the home only.

## What exists today

- **One directory, with the console's break-glass accounts beside it.** The home keeps people, groups, members, role assignments, group mappings,
  sign-in clients, signing keys, access tokens and service accounts in the Gateway group's state (`Shared/src/DbDataKit.Identity`). The Gateway's
  home is on in every Gateway that serves https, and the console signs people in through the home of the first Gateway that joins it
  (`ConsoleHome`, `FederatedUsers`; `Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"). The console's own accounts are
  break-glass administrators: an account has no role, and the console gives its own accounts `admin` (`ConsolePeople`, an `IHostRoles`).
- **A home on its own still exists.** `dbdatakit-console identity run` (`IdentityHost.cs`) runs a home with its own `dataprotection/` key ring, no
  Entra or Windows sign-in, an audit file and pairing by code only. A console never signs people in through it.
- **One vocabulary of roles.** A person's roles on the console (`app:console`), on a server and in an app are the home's assignments and group
  mappings, named as server roles (`admin`, `viewer`, ...); on a server they are bounded by the ceiling the server gave the console when it joined.
- **One kind of agent token.** An MCP client's token is one of the home's `ddk_` access tokens, which the console asks the home to make for the
  client's owner (a person of the home, or a service account an administrator registered the client for) and checks at the home at each call
  (`HomeAccessTokens`; `docs/agent-tools.md`, "MCP clients"). The Gateway's modules accept the same tokens. The Runner and the Workspace accept
  only the console's tokens: an agent reaches them through the console's `/mcp`.
- **Two Windows sign-ins.** The home's Windows upstream with mapped groups, and the Gateway's Flight sign-in by account name on Windows.
- **Code that converts an old form:** the Gateway's home moves its signing keys from the earlier secret `dbdatakit:gateway:identity:signing-keys`
  (`GatewayIdentityModule.cs`).
- **The docs disagree with the code and with each other:** `docs/architecture.md` says the Gateway hosts the home by default and that the console
  signs people in through it; the Identity README, `DbDataKit/README.md` and `docs/suite-listeners-and-auth.md` describe a standalone home with
  screens and Windows sign-in it does not have, and planned feeds that are built.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| IDENTITY-4 | What leaves: the home on its own (`IdentityHost`, `dbdatakit-console identity run` and its `state-*` verbs, its `dataprotection/` key ring, its audit file, its pairing by code), the conversion of the Gateway home's signing keys from the earlier secret, and every doc passage about them | | M | the suites pass with those types gone; the removed verbs are answered as unknown verbs |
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

## Proposed decisions

### IDENTITY-P1: Which home tokens sign in where (awaiting the owner)

Tess makes a personal access token at the home for Excel, and puts it in Claude Desktop's configuration for the console's `/mcp`. Built: the
console refuses it (401, "A token of one of your MCP clients is needed ..."). Only a token the console issued for a registered MCP client signs in
at `/mcp`, because the client names the external model connection whose agent data rules hold for its calls; a token with no client would leave
the console unable to say which rules hold. The same client token signs Tess in at the Gateway. The Runner and the Workspace do not accept home
tokens: an agent reaches them through the console's `/mcp`, where the console relays as Tess with the rules and approvals of her client.

- Option A (built, recommended): `/mcp` takes home tokens made for a registered client; the Runner and the Workspace keep accepting the console's
  tokens only. One place decides the agent data rules, and no server other than the Gateway calls the home.
- Option B: `/mcp` takes any home token, with the rules of a default external connection for a token with no client. Simpler for a person, but a
  token made for Excel would carry an agent's reach, and an administrator could not tell an agent's calls from a script's.
- Option C: the Runner and the Workspace also accept home tokens directly. Each would call the Gateway to check a token, a new path between
  servers, and an agent's calls there would skip the console's rules and approvals.

### IDENTITY-P2: The console asks the home for tokens as itself (awaiting the owner)

Tess clicks "Issue a token" for her client `claude-desktop`. Built: the console calls the home's admin API as itself, with `admin`, and asks it to
make a token for Tess (`access-token create`); the home has no call that lets a person make a token through the console as herself. At each call
with the token the console asks the home who it signs in as (`tokens/verify`, any role on the Gateway) and keeps the answer for a minute, so a
token revoked at the home works at the console for up to a minute more. An administrator of the console may register a client for a service
account of the home and issue its tokens; an administrator never issues a token for another person's client.

- Option A (built, recommended): the console acts as itself for these calls only, for the signed-in person's own client or for a service account an
  administrator names. The console's own accounts are not people of the home and are issued no token.
- Option B: the home gives each person a call to make their own token through the console's relay, as the person. Narrower trust, but a person
  could then make tokens for any purpose through any console that relays for them, and the console could not record which client a token is for
  before it exists.
- Option C: no cache: ask the home at every call. Revocation is immediate, at the cost of one call to the Gateway per agent call.

## Needs from other subjects

- CONFIG: the open design "How administrators are recognised when the directory changes" is answered by the console's break-glass administrators
  (its own accounts, which hold `admin`; `Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"); what is left there is how a renamed
  console keeps its passkeys.
- INSTALLER-20: the home on its own no longer needs a way to join once code pairing goes; IDENTITY-4 removes it.
