---
status: held
release: 0.12.0
from: a consumer
---

# A `--joins` flag on `generate operation`

Held: a write that makes its caller a member (founding a tenant, accepting an invitation) is generated as any write is,
and `Joins = Join.Found` or `Joins = Join.Invited` is added to its `[Operation]` by hand
([Security](../security.md#a-tenant-founded-by-a-person)). A `--result` naming a type Levee has (`SignInAs`) is Levee's,
never declared beside it as the app's.

**Why:** what a joining write declares is held by the build where it's written (LEVEE129), so a flag would save one named
argument and add a second way to the same declaration. The rest of its shape (whose membership it makes, that it does
nothing beside joining) is its handler's, which no flag can write.
