---
bump: major
---

## Upgrading
- **Run every Host and worker on this release before an organization's first member is granted**, after
  `migrationBuilder.UpgradeLeveeSchema()` and the runtime role's grants (`dotnet levee db grants`), as for any release: an
  earlier one pins a project's own members alone, so it refuses, and a worker cancels, what an organization's role admits.
- **A partition under a parent is taken**: a founding write (`Joins = Join.Found`) of a partition the parent mapping
  already names answers `scope.taken`, where it made its founder the owner of a project the platform had made.
- **An accepting write (`Joins = Join.Invited`) joins and does nothing more**: a grant, a revoke, an invitation or its revoke
  from its handler fails it, so no invitation grants more than it names.
- **LEVEE124 is "A parent's level reads, and writes only its memberships"**, and its message says "runs at a parent's
  level" where it said "at its caller's parent's level".

## Levee
- **Membership on an organization**: `IParentScopedOperation` names the organization an operation runs at
  (`Level = ScopeLevel.Parent`), held by the database to its caller's own membership there; `IMemberships` and
  `IInvitations` at that level read and change the organization's members and invitations, never leaving it without a
  holder of the top role. A role there reaches every project under the organization, added to the project's own
  (`OperationContext.ParentRole`). See [Security](docs/security.md#membership-at-a-parents-level).
- **`IMemberships.FoundParentAsync(parent, subject)`**: an organization's first owner, from the platform's write that makes it.
- **`Membership.Level` and `PendingInvitation.Level`**: `MineAsync` lists organizations beside partitions, told apart.
- **`MembershipRoles.ParentInvitations(...)`**: an organization's invitation email, declared apart from a tenant's
  (`InvitationDelivery.Level`).
- **A write at a parent's level saves, signals, sends, enqueues and starts nothing**: each refused with its fix.

## Levee.EntityFrameworkCore
- **An organization's members and invitations**, Levee's tables beside a partition's, and the audit's `parent` column,
  naming the organization a member's write there changed.

## Levee.Analyzers
- **LEVEE131: An operation that names its parent runs at its level.**
- **LEVEE124** allows a write at a parent's level whose input names the parent, and refuses its `Effects.External`;
  **LEVEE129** allows `Join.Invited` there and refuses `Join.Found`.
