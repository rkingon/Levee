---
bump: minor
---

## Upgrading
- **Run `UpgradeLeveeSchema` and the grants:** a member's operation is refused until the installation keeps memberships.
  An `IJobPrincipals` restores a member's job as the member (`job.Member`), or it's cancelled.

## Levee
- **A subject in many scopes:** `LeveeOptions.Membership(m => m.Role(...))` declares the roles and the access words each
  grants, the first the top one; an `IMemberPrincipal` runs a partition's operation only as a member there whose role grants
  it (`scope.member`, `scope.role`), with no admission of the app's and never across every scope; `context.Role` is its
  role ([Security](docs/security.md#a-subject-in-many-scopes)).
- **`IMemberships`:** `GrantAsync`, `RevokeAsync`, `ListAsync` in the partition's own write, so a membership commits with
  it, and no change leaves a partition without its top role (`scope.last_owner`); `MineAsync` lists the caller's own
  partitions from an unscoped read, never cached.
- **`JobPrincipal.Member`:** a member's job or process is restored as the member and pinned again as it runs.

## Levee.EntityFrameworkCore
- **`levee_membership`, read by row-level security too:** a member's transaction is pinned to its membership as it opens;
  one the dispatcher didn't pin reads no partition's rows. Reached through Levee's functions alone; changes take the
  partition's turn. `LeveeOwner.GrantMembershipAsync` seeds a partition's first owner from a Tool, keeping one already there.

## Levee.Analyzers
- **LEVEE113** credits a grant to an `IMemberPrincipal` by its kind, as it does a caller held to a parent; **LEVEE041** reads
  `context.Role` as reading the caller; **LEVEE004** refuses the app's SQL setting `levee.member` or calling Levee's membership
  functions.

## Docs
- **[A subject in many scopes](docs/security.md#a-subject-in-many-scopes)**
  ([built](docs/decisions/a-subject-in-many-scopes.md)); [writes at a parent's level](docs/decisions/a-scope-at-the-parent-level.md)
  settled by membership.
