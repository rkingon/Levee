---
status: built
release: next
from: a consumer
---

# A client at the parent level: one server credential for an organization, reaching the projects it names

Built: an organization's member registers a client in a write at its level (`Level = ScopeLevel.Parent`) through the same
`IRegisteredClients`, within what their role there grants, and lists, hands over and revokes it there. Its token's caller is
`parent_client`, its organization `levee_parent` (told at introspection too), made the app's `[SignedIn(Caller.ParentClient)]`
record, `(string Subject, string ParentKey, IReadOnlySet<string> Access)`, an `IParentScopedPrincipal` whose `ParentKey`
LEVEE044 holds to the positional parameter. Each call names its project, and the unit of work holds it to one under its
organization, as the existing parent hold does any caller held to a parent (`parent.elsewhere` otherwise); which of a
project's modes it may reach is the app's `IAdmission`'s. `o.SignIn.AdmitsParentClients(...)` asks whether it gets a token,
an internal read at its organization's level sent as a `ParentClientAdmitter`, a caller Levee alone makes, held to that
organization, which the policy grants by type (`Levee.Testing`'s `SignInCallers.ParentClientAdmission` for a test).

**Why:** an organization's server serves every project under it, so registering one client per project made a credential
per project for one server, and one more each time a project was added; the organization's membership and the parent hold
already said which projects are under it, so a credential held to the organization needs nothing the app writes.

Not taken:
- **The projects named on the registration:** a list kept beside the organization's own mapping drifts from it as projects
  are added and moved; the hold reads the mapping as each call opens.
- **The admission sent as the system (`levee.identity`):** that caller isn't held to any parent, so letting it read at one
  would let any system caller read any organization's level.
- **An organization's client in a partition's write, or the Tool's:** the organization's level is where its members' own
  writes are; a Tool's organization client is not yet, until a consumer asks.
