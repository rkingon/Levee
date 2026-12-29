---
status: held
release: 0.29.0
from: a consumer
---

# A staff connection's own role pinned in an organization

Held: staff hold no membership, so a staff connection has no role of its own in an organization to pin. A platform operation
reads an organization's people and their roles with `IMemberships.ListAsync(parent)`, as staff's own administration does,
and a staff connection is held to the words its staff member selected.

**Why:** staff act across the platform by its grant, never as a member of one tenant; a membership of their own would make
the platform's staff a tenant's member, judged by that tenant's roles, and an organization's owner could then remove or
reshape the platform's access.
