---
bump: major
---

## Upgrading
- **Invitations are a module of Levee's own, `Levee.Invitations`:** an app using `IInvitations` or an accepting write
  (`Joins = Join.Invited`) references the package from the Adapter project that declares its context
  (`<PackageReference Include="Levee.Invitations" />`), and its Tool installs it with `LeveeSchema.Modules(LeveeComposition.Modules)`
  before the grants, as `dotnet levee new`'s already does ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). A composition root with an accepting write and without the module
  fails the build (LEVEE235). An installation's invitations, pending, accepted, declined and revoked, a partition's and a
  parent's, are kept: the module's install takes over its tables as they are.
- **An invitation's delivery is configured on the module's options:** `o.Membership(m => m....Invitations(send))` is
  `o.Invitations(i => i.Deliver(send))`, and `ParentInvitations(send)` is `i.DeliverToParents(send)` ([deploying](docs/deploying.md#from-016-to-017)).
- **An app that upgrades without composing invitations keeps an earlier release's invitation tables and functions** (Levee
  drops nothing), and its runtime role is granted none of their functions ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Invitations
- **The package:** `IInvitations` on its tables, an invitation's acceptance by the invitee's joining write, what's pending to
  a person read in the statement that reads their memberships, and each invitation's delivery through the app's operation,
  `o.Invitations(i => i.Deliver(...).DeliverToParents(...))`
  ([invitations, a module of Levee's own](docs/decisions/invitations-a-module-of-levees-own.md)).

## Levee
- **`MembershipRoles.Invitations` and `MembershipRoles.ParentInvitations` are removed**, moved to `InvitationOptions`.
- **A write at a parent's level enqueues a module's declared platform job alone, as its declared sender:** invitations' parent
  delivery is the first; any other job from there is refused as before.

## Levee.EntityFrameworkCore
- **`LeveeSchema.Create` and `Upgrade` no longer install invitations:** founding and a parent's membership stay core's;
  `LeveeSchema.Grants` grants a composed module's invitation functions from its install's record.

## Levee.Analyzers
- **LEVEE235:** an accepting write (`Joins = Join.Invited`) composed without Levee.Invitations.
