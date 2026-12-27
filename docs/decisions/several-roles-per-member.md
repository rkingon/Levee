---
status: built
release: 0.25.0
from: a consumer
---

# Several roles per member in a place, each role's kind in its type

Built: a member holds a set of roles in a partition, and at a parent's level in the parent, where they held one; what they
may do there is what any of them grants, their parent's set reaching each partition under it beside their own. It's one
shape everywhere, the single-role members gone: `IMemberships.GrantAsync(subject, roles)` (and the platform's
`GrantAsync(parent, subject, roles)`) replaces the member's whole set, duplicates collapsed, an empty set refused (revoking
is how a member holds none); `PartitionMember.Roles`, `Membership.Roles`, `OperationContext.Roles` (the union, in place of
`Role` and `ParentRole`); `IInvitations.InviteAsync(address, roles, expiresAt)`, an `Invitation`'s, a `PendingInvitation`'s
and an `InvitationDelivery`'s `Roles`; `LeveeOwner.GrantMembershipAsync(..., roles)`; Levee's administration's
`MemberListed`, `GrantMember`, `InvitationListed` and `InviteMember`, each a list of `OrganizationRole`s. Accepting no longer
ranks invitations by declared order: every invitation pending to any of the person's verified addresses is accepted
together, claimed once, and they hold the roles those name together; a member already keeps theirs. The top role and its
last holder are held as before, a set without it taking it from no one who's the last.

A role is a `MembershipRole`, and its kind is its type: one `LeveeOptions.Membership` declares is a `DeclaredRole`, by its
name, written as its name where a set is asked for (`GrantAsync(subject, ["owner", "billing"], ct)`). Levee keeps the
declared ones by name in a column of their own (`declared_roles text[]`), each row's set distinct and in one order, and
the wire's `OrganizationRole` is a choice of shapes, `DeclaredOrganizationRole` its declared case.

**Why:** a consumer's tenants define roles of their own (0.25's next step), and a person who both bills and develops in a
project was given a role per combination, or one more powerful than either. Several roles is what every app writes once
its people wear two hats, and one shape for it (the set) leaves no second path to forget: a call that took one role beside
one that takes several would be the one an agent reaches for. A role's kind in its type, and in storage a column per kind,
rather than a reserved spelling inside a name, means no role an app declared before has to be renamed, the top role and a
name spelled like an id included, and a role of another kind (a tenant's, by its id) sits beside them in the same set. A
set kept as one row a member keeps the membership row the one thing a write holds as it's pinned, so a change of any of
the member's roles waits for an in-flight write as a revoke does. Ranking invitations by declared order picked one and
dropped the rest's roles; with sets, the person holds what they were invited to, all of it, and nothing they weren't.

**Not:** a rolling deploy across it. The pin and the lists answer sets, so a 0.24 Host or worker can't run on the upgraded
schema, and a 0.25 Host doesn't start on one the upgrade didn't reach: the upgrade is a deploy of its own, every 0.24
process stopped first ([From 0.24 to 0.25](../deploying.md#from-024-to-025)).
