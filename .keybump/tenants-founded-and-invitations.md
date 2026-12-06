---
bump: minor
---

## Upgrading
- **Run `UpgradeLeveeSchema` and the grants:** founding and invitations are refused until the installation keeps them.

## Levee
- **A person founds a tenant:** `[Operation(..., Effects = Effects.Write, Joins = Join.Found)]` on the app's founding write,
  an `IScopedOperation` keyed by the new partition: its caller becomes the top role as the unit of work opens, in the same
  transaction as the write, and a partition with a member or an audited write is `scope.taken`
  ([Security](docs/security.md#a-tenant-founded-by-a-person)).
- **Invitations by address:** `IInvitations` (`InviteAsync`, `RevokeAsync`, `ListAsync` in the tenant; `MineAsync`,
  `DeclineAsync` the invitee's own), never granting more than the inviter holds (`access.beyond_issuer`); accepted by the
  invitee's write, `Joins = Join.Invited`, matched against their verified addresses (`IVerifiedAddresses`), else
  `scope.uninvited`. `MembershipRoles.Invitations(...)` names the app's operation that emails one, enqueued as a job with
  it ([Security](docs/security.md#an-invitation-by-address)).

## Levee.EntityFrameworkCore
- **`levee_invitation`, and joining under the partition's turn:** founding and accepting run as the unit of work opens,
  pinned before anything reads; reached through Levee's functions alone. An invitation ended or expired 30 days is swept in
  batches.

## Levee.Identity
- **`IVerifiedAddresses`:** a person's confirmed email and phone number, never one given and not proved
  ([Sign-in](docs/sign-in.md#an-invitations-first-sign-in)).

## Levee.Cli
- **`dotnet levee diff`** reports a change of an operation's `Joins` as breaking.

## Levee.Analyzers
- **LEVEE129:** a partition is joined in its own write, an `IScopedOperation` with `Effects.Write`; **LEVEE004** refuses the
  app's SQL setting `levee.joining` or calling Levee's invitation functions.

## Docs
- **[A tenant founded by a person](docs/security.md#a-tenant-founded-by-a-person)**
  ([built](docs/decisions/a-person-founds-a-tenant.md)), **[an invitation by address](docs/security.md#an-invitation-by-address)**
  ([built](docs/decisions/an-invitation-by-address.md)); [who the caller is](docs/security.md#who-the-caller-is)
  ([held](docs/decisions/who-the-caller-is.md)).
- **The docs' mail names its recipient:** a sign-in code's and an invitation's email are sent to the address they carry
  ([Sign-in](docs/sign-in.md#you-write)).
