---
status: built
release: 0.11.0
from: app-a
supersedes: a-vendors-held-connection
---

# A vendor's connection held open, by one node at a time

Built: a socket a vendor pushes over (Slack's Socket Mode, Discord's gateway) is held by a job per connection for a bounded
term, `o.HeldBy<TPort>(term, queue)`, its port the app's own over `IInboundSocket`, marked to run long, so its adapter runs
as a long step, outside any transaction, its credential handed to it through `ICredentialHandover`. A supervisor starts a
holder for each connection with none, replaces one whose claim lapsed, starts a successor as a term nears its end, and sweeps
claims no root names. Each envelope is kept in the inbox under the holder's claim before the adapter acknowledges it; a
superseded holder's keeps nothing and is never acknowledged, and its credential's read is fenced by the claim. Postgres
holds the term: no lease is live past it. What a holder didn't acknowledge comes again only as the vendor sends it again or
resumes from the cursor Levee kept; no seamless handover is promised. A root isolated under a parent isn't held.

**Why:** app-a's listeners need it, and three 0.11.0 pieces make it hold: the inbox's fenced claim, a step that runs for
minutes, and a credential handed to what isn't HTTP. The vendors still differ in what a handover can promise, so Levee
promises one claim authorized to accept at a time, and leaves redelivery to the vendor.
