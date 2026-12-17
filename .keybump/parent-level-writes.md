---
bump: major
---

## Upgrading
- **An organization's members write its own rows at its level.** A
  member's rename of their organization, or of one of its projects, was a write in no scope handing a platform write to the
  system as them (an `IPlatformRenames`-style port, `SystemPrincipal(member)`, the role read under a lock of the app's own).
  Replace it with a write at the organization's level: `[Operation("organizations.rename", "<your-access>", Level =
  ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]` on an `IParentScopedOperation` input
  naming the organization, whose handler loads and changes the row itself; the role the member holds there grants the
  access, and the database holds the membership to commit, so drop the app's own lock and role read. Open each table it
  writes with `migrationBuilder.EnableScopeParentWrites("<table>", "OrganizationId")` in place of
  `EnableScopeParentIsolation` (on the projects' table naming each project's organization, its parent column: a member
  renames a project there and never makes, moves or removes one). Delete the platform twins (`*_for_member`) and the port.
- **Order:** run this release's `UpgradeLeveeSchema()` first, and every Host, worker and image the app could roll back to on
  0.18.0, before the migration that opens a table: an earlier Host's write at an organization's level writes none of its
  rows, and an earlier Host proving that table (an inbound connection, a sealed row) refuses it. Tables left under
  `EnableScopeParentIsolation` keep their policies, and an earlier Host proves them as before.
- **An app's own policy** that admits a transaction by `levee_parent()` now admits a member's tracked save at an
  organization's level, which Levee refused before it reached the database: check what it admits.
- **The audit at an organization's level:** once `UpgradeLeveeSchema()` runs, an organization's members read, at its level,
  the audit records of writes made there, those from before the upgrade included (its membership and invitation changes,
  their inputs redacted as kept), as a partition's members read its own; no project and no caller held to the
  organization by its credentials reads them.
- **LEVEE124**'s title and anchor are now "A parent's level reads, or writes the parent its input names": update a link to
  `#levee124-a-parents-level-reads-and-writes-only-its-memberships`.

## Levee
- **A member writes their organization's own rows at its level**, held to their role there: an operation at
  `Level = ScopeLevel.Parent` naming the organization saves, flushes and writes by SQL to its tables opened with
  `EnableScopeParentWrites`, only the rows of the organization their membership pins. LEVEE124 still refuses a write whose
  input names no parent (a caller held to the organization by its credentials reads there), a vendor's action, a stream and
  `[Cached]`; signals, sends, jobs and processes stay refused at that level, and an invitee's acceptance joins and saves
  nothing.
- **`ProductEvent.Parent`**: the organization a member's write at its level committed under, as the database pinned it;
  null on every other event, an observed one's included.

## Levee.EntityFrameworkCore
- **`EnableScopeParentWrites(table, column)` / `LeveeSchema.ParentWrites`**: a parent's table its members write at its
  level, and the platform; `dotnet levee db isolate <table> <column> --parent --members-write` prints it. The audit's
  aggregates and parts keep the organization a write at its level changed, from the pin, and its members read its history
  there (`IAggregateHistory`); no project and no caller held to it by credentials does.
- **A project's write that hands a rename of its own project's row to the platform commits:** the parent mapping is
  taken only where a statement changes a project's key or organization, so a rename no longer waits 5 s on the project's
  own write and fails as `contention`. Making, moving or removing a project is refused to anything but the platform's write
  (`scope.violation`, with the fix), a cascade from a member's write included.

## Docs
- Security's "An organization's own rows"; the decision "An operation held to a parent" built; LEVEE124 rewritten.
