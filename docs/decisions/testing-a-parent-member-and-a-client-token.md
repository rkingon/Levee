---
status: held
release: 0.12.0
from: a consumer
---

# Levee.Testing helpers for an organization's member and a client's token over HTTP

Held: the scaffold's pipeline fixture grants a tenant's member (`MemberAsync`), and an organization's is written beside it
the same way, as the owner, with `LeveeOwner.GrantParentMembershipAsync(transaction, organization, subject, role, ct)`
([Setup, as the owner](../postgres.md#setup-as-the-owner)). A test that calls over HTTP as a client registers it as the
Tool does and asks the Host's own `connect/token` for its token (client credentials), or sends the dispatcher its
`[SignedIn]` record, as every other caller's test does ([Testing](../testing.md#through-the-dispatcher-as-a-principal)).

**Why:** both are the app's: an organization exists only where the app's table names its projects' parents
(`EnableScopeParents`), which a fresh fixture has none of, and a client's token is the app's own identity provider's,
registered with the app's clients and judged by its admission. A helper of Levee's would stand in for the Host it tests.
