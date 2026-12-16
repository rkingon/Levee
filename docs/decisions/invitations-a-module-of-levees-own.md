---
status: built
release: 0.17.0
from: the maintainer
---

# Invitations, a module of Levee's own

Built ([An invitation by address](../security.md#an-invitation-by-address)): invitations are `Levee.Invitations`, composed by
one reference from the Adapter project that declares the app's context and installed by the Tool's
`LeveeSchema.Modules(LeveeComposition.Modules)`. The join stays a kind of Levee's core: an accepting write
(`Joins = Join.Invited`) is decided by the dispatcher and joined as its unit of work opens, and the module accepts the
invitation it's decided against. What moved: the invitation tables and their functions, a partition's and a parent's; the
acceptance's and the sweep's SQL; `IInvitations`' implementation; the delivery's options, now `o.Invitations(i =>
i.Deliver(...).DeliverToParents(...))`; and the delivery's start check, now the module's own. `IInvitations`,
`IVerifiedAddresses` and the types an app's code names stay in `Levee`; founding and a parent's membership stay core's.

- **Standing:** what Levee.Identity's sign-in decision is asked with is read in one statement, memberships and, where the app
  composes invitations, the invitations pending, so an acceptance committing meanwhile is never seen as neither; without them
  it's the memberships alone.
- **SQL states:** a module declares its own (`LV003`, an invitation no one sent), answered as it was, after every class core
  answers; a test holds each `LV0xx` declared by one owner and each a module raises declared.
- **A parent's write enqueuing a platform job:** declared by the module that owns it, the job and the one principal it's sent
  as (`LeveeOptions.ParentWriteJobs`); invitations' parent delivery is the first, and outbound webhooks will declare theirs.
- **Upgrading:** the module's install takes over the tables an earlier release's core made, every row kept; an app that
  upgrades without composing it keeps them, its role granted none of their functions. A module installed and later no longer
  composed keeps its objects and its recorded grants, as any module does (Levee drops nothing of one). No public owner entry point of invitations' existed (their SQL was core's,
  installed by `AddLeveeSchema`/`UpgradeLeveeSchema`, which keep working), so none is kept for old migrations; a migration of
  the app's own that wrote to Levee's invitation table before the module installs isn't one this covers.

Not taken:
- **Accepting as an operation of the module's:** every accepting write an app declares would change, and the join would no
  longer be decided where every other is.
- **The delivery on `MembershipRoles`, as it was:** a module's options are its own extension on `LeveeOptions`, which an app
  not composing it can't call.
- **Invitations left in core's `Upgrade`:** every app would keep getting them, composed or not.
- **The standing read as two statements, one per owner:** an acceptance committing between them would show neither.

**Why:** an app that invites no one carried invitations' tables, functions and services; as a module they come where it's
composed, through the seams every extraction uses.
