---
status: built
release: 0.12.0
from: a consumer
---

# A quota counted across an organization, or across the platform

Built: `[Quota("sends", By = QuotaBy.Parent, Limit = 1000, WindowSeconds = 86400)]` counts every call in any partition under
one parent (an organization's projects, in any of their subscopes) and at the parent's own level as one count;
`By = QuotaBy.Platform` counts every call as one, whoever makes it, in any scope or none. A write's call is counted in its
own transaction and a read's apart, as every quota's is. The parent is the one the database pins the call's transaction
to, read by `levee_quota_take_across` in it, or carried to a read's count from the read's own transaction: never one the
caller or the Host names, and never looked up again after a move. A call under no parent is refused `scope.parent`, a read
too whatever its `WhenUncounted` says, and nothing is counted. `By = QuotaBy.Parent` on an operation that runs in no
partition (`Platform`, `Unscoped`) doesn't start. A Host counting across doesn't start on a schema from before 0.12.0.

**Why:** what an organization buys is a limit across its projects (messages a day for the whole account), and a vendor's
limit is often the platform's account's, every tenant's together. Counted by scope, each project had a limit of its own and
the organization's was the sum; counted by subject, a second caller doubled it. An app counting its own in a table of its
own wrote the count then the insert that two calls pass at once, which is what the quota exists to hold.

The cost, recorded: a count shared by several tenants tells each, by its refusal, that the others spent it, and lets one
spend it for all; across the platform that's every tenant, so `QuotaBy.Platform` is for a limit that's the platform's own
(a vendor account it holds), not a tenant's. Across a parent it's the organization's projects, which share its plan. A Host started before its schema named
the partitions' parents (`EnableScopeParents`) pins none until it restarts, as for every parent read, so its count is the
parent as it's taken; restart Hosts once the hierarchy is declared.

Not built: a member's value counted across a parent (sign-ups per address per organization): `QuotaBy.Member` counts in a
scope or across the platform, as it did.
