---
bump: minor
---

## Upgrading
- **A founding is held to its caller's words:** `IMemberships.FoundParentAsync` now fails its operation with
  `access.beyond_issuer` where the caller's credential (a back-office client, an API key, a staff person's connection)
  doesn't hold every word the top role grants, or is bound to a scope key, as `GrantAsync(parent, ...)` and an invitation
  already were. A back office that founds organizations is issued the top role's words, or founds as staff signed in.
- **No key or client is issued a `levee.` word** (`access.reserved`), in a scope's own write, by the platform, or adopted by
  the owner (`LeveeOwner.AdoptClientAsync` throws with its Fix): those are Levee's own administration's.
- **Owner steps before 0.18 Hosts:** `LeveeSchema.Upgrade` (the membership directory's functions), then
  `LeveeSchema.Modules(LeveeComposition.Modules)` (Levee.Invitations' schema 3, Levee.ApiAccess' 3: the directory's pending
  invitations, credentials named by the platform and their receipts), then the runtime role's grants. A Host composing a module
  older than its package refuses to start, with that Fix.
- **`IMemberships`, `IApiKeys` and `IRegisteredClients` gained members** (`ParentsAsync`; `IssueAsync`, `RevokeAsync`,
  `ListAsync` naming a `CredentialTarget`), each with a default that throws with its Fix, so an app's own implementation keeps
  compiling; implement them where it's called.

## Levee
- **Staff administer organizations, their members and credentials through Levee's own operations**
  ([admin](docs/admin.md), [decision](docs/decisions/staff-administer-organizations-and-credentials-through-levees-own-operations.md)):
  `levee.orgs.*` and `levee.members.*` (Levee.Organizations), `levee.invitations.*` (Levee.Invitations), `levee.keys.*` and
  `levee.clients.*` (Levee.ApiAccess), the staff's alone, from the Host or an AI's client they connect, a read's word
  (`levee.<set>.read`) apart from a write's; grants and revocations approved call by call.
- **The membership directory:** `IMemberships.ParentsAsync(after, limit)` lists every organization with a member, a project
  under it or a pending invitation, a page at a time by key, from a platform operation.
- **Credentials named by the platform:** `IApiKeys` and `IRegisteredClients` issue, list and revoke at a `CredentialTarget`
  (a scope key whole, a holder in one, an organization for a client) from a platform write, held to the caller's words.

## Levee.ApiAccess
- **A credential asked for through an AI's client is a receipt:** `levee.keys.issue` and `levee.clients.issue` make nothing and
  answer no secret; the staff person who asked takes the credential on the Host's own page within 15 minutes, and only then is
  it made. A repeat of the same request answers the same receipt; reused for anything else, `idempotency.mismatch`.

## Levee.Organizations
- **New package:** the platform's directory, composed by one reference; `IParentFounding` makes the app's own organization row in
  the founding's transaction.

## Levee.Admin.Contracts
- **New package:** the contracts of Levee's own administration, which a client or a web references alone.
