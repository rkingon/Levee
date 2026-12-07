---
status: declined
release: 0.10.0
from: a consumer
---

# A member's read across their organizations, run across every scope

Declined: a member never runs an operation across every scope (`scope.member`), whatever the access policy grants. A
member reads an organization's rows at its level, one organization per read, held to their membership there
([membership at a parent's level](membership-at-a-parents-level.md)); `MineAsync` lists the organizations they belong to.

**Why:** an operation across every scope sees every tenant's rows, and only its own filter would hold a member to theirs,
which is the cross-tenant read row-level security exists to stop. One read per organization the member belongs to is held
by the database, and a switcher lists them first.
