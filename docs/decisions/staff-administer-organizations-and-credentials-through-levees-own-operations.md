---
status: built
release: 0.18.0
from: the maintainer
---

# Staff administer organizations, their members and credentials through Levee's own operations, from any client they connect

Built: Levee ships the core of a platform's administration as operations of its own, the staff's alone, each composed by the
module that holds what it reaches, so an AI's MCP client a staff person connects runs the admin as a person at the Host does:

- **The directory** (`Levee.Organizations`, composed by its one reference): `levee.orgs.list` lists every organization Levee holds
  a member, a project or a pending invitation for, a page at a time by key (`IMemberships.ParentsAsync`); `levee.orgs.found`
  founds one with its first owner, the app's own row made in the same transaction by its `IParentFounding` where it keeps one;
  `levee.members.list`, `.grant`, `.revoke`.
- **Invitations** (`Levee.Invitations`): `levee.invitations.list`, `.invite`, `.revoke`.
- **Credentials** (`Levee.ApiAccess`): `levee.keys.*` and `levee.clients.*` list, ask for and revoke a key or a client at the
  scope key, holder or organization the call names (`CredentialTarget`). Asking answers a receipt, never a secret: the staff
  person who asked takes the credential on the Host's own page, signed in, within 15 minutes, and only then is it made.

Their words are `levee.directory.read|write` and `levee.credentials.read|write`, a read never sharing a write's, so a person
consents to a client reading without letting it change anything. A grant, a revocation and an invitation's revocation are
destructive: each call runs only once a person approves that very call. Founding, granting and inviting are held to the
caller's words as a grant always was: a connection consented `levee.directory.write` alone founds no organization whose owner
role grants a word it wasn't also consented (`access.beyond_issuer`), now `FoundParentAsync` included. No key or client is
ever issued a `levee.` word (`access.reserved`), in a scope's write, by the platform, or adopted by the owner.

**Why:** an AI working the admin for staff needs the same few acts every app's back office writes, and an app writing them
itself, each with its own guards, is the shape this repository exists to hold once. A credential's secret is the one thing a
model must never hold, so the model's call asks and the person takes.

Not taken:
- **Directory operations from core.** A module's operations come only from a package no other Levee package references, so a
  transitive reference never brings an admin tool; core's memberships are every module's dependency.
- **A secret answered to the asking call, or kept until it's taken.** Nothing secret exists before the person redeems the
  receipt, so no table holds one a Host of an earlier release could hand out, and a lost receipt is a credential never made.
- **The app's organization row made by Levee.** It's the app's model (its name, its plan); the founding hook makes it.
