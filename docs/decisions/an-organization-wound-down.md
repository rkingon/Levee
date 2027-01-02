---
status: built
release: 0.20.0
from: a trial
---

# An organization wound down, its last member removed

Partly superseded by [A partition ended, its last owner included, so a person can close their own account](a-partition-ended.md): the organization's ending still holds; a partition is now ended by its own write.

Built: `IMemberships.EndParentAsync(organization)`, from the platform's write naming it, ends Levee's rows of the
organization at once: every member, the last owner included, every client registered at it and every pending invitation
to it. The app retires its own rows of it in the same handler, so both commit or neither does, with no callback of
Levee's; the write's audit is the record. It's refused, changing nothing (`scope.parent_held`), while a project under it
would be left with no owner, or a credential receipt for a client at it is open, which only the staff who asked may
cancel. It ends what's there once: a later founding, owner's grant, invitation or client makes the organization again,
which is the app's to allow ([An organization ended](../security.md#an-organization-ended)).

**Why:** every SaaS ends accounts, and `scope.last_owner` left only raw SQL as the owner, which skips the audit and can
leave a parent's client or a redeemable invitation live. The ending is Levee's because the rows are; what an organization
is to the app stays the app's. No partition twin: none was asked for, and a project's memberships outlive its row, as
they do today.
