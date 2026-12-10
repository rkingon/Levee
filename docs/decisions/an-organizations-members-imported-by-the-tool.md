---
status: built
release: 0.12.0
from: a consumer
---

# An organization's members imported by the Tool, for an app adopting Levee from an existing installation

Built: `LeveeOwner.GrantParentMembershipAsync(transaction, parent, subject, role, ct)`, in the owner's own transaction, as
`GrantMembershipAsync` is a partition's: after the organization's turn, under the key its column spells (`'07'` and `7` are one
integer organization), a membership there already kept as it is, so a rerun never demotes anyone, and the generation every
kept read holds moved as it commits, since a role at an organization reaches every project under it. It answers whether it
made the membership.

The Tool knows no roles, so nothing checks the top role: the memberships it leaves at commit include a holder of it, the
organization's owner imported with the rest. A subject already a member keeps their role, so an owner in the input alone isn't
enough where that subject was imported before with another; the platform grants one (`IMemberships.GrantAsync(parent,
subject, "owner")`) where none is left.

**Why:** an app moving from its own organizations table to Levee's had no way to bring their members with it but a platform
operation per member, each a write audited as the platform's, where the partition's members were the Tool's to bootstrap
already ([membership at a parent's level](membership-at-a-parents-level.md) left it "not yet, until a consumer moves existing
members in").
