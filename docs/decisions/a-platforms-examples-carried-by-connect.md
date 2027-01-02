---
status: open
release: 0.36.0
from: a consumer
---

# A platform's examples, carried by `connect` for its consumers' stand-ins

Open: an app that calls another Levee platform stands it in for Development and its tests, offline, answering each
operation it calls by hand. Several apps calling the same platform each write the same answers again, and where the
platform's data is linked across operations (a person's phone, address and debts agreeing in every answer) each copy drifts
from the platform and from the others. Asked for: the platform publishing named examples per operation in its catalog,
held to the operation's types by its own tests, and `connect` writing them into a committed file beside the client, which
a stand-in answers from, so no app reaches the platform to run.

**Why:** not yet. The data is the platform's and the mechanism would be Levee's, a new part of the catalog and of
`connect`, for one consumer today, whose calls are a flow (a code sent, then checked, then expired) that fixed examples
don't express and a few lines of stand-in do. A typed stand-in ([Another Levee
platform](../providers.md#another-levee-platform)) already fails the build when the platform's contract moves. Decided
once a second app stands in the same platform, or one platform's linked lookups (a consumer and their debts) are stood in.
