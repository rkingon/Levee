---
status: built
release: 0.9.0
from: apps
---

# A paid public read kept for everyone

Built: `[Cached(Seconds = n, Shared = true, AcrossScopes = true)]` on an `Unscoped` read (a market rate, a public search)
keeps one result for every caller in every scope, under no generation, for its seconds alone; LEVEE121 and the catalog
refuse it on any other read. While it fills, a send carrying a tenant's credential (a connection's, its own OAuth
client, an exchange, a tenant's endpoint), however many sends down, is refused before anything is sent, and a kept read
it sends is neither answered from the cache nor kept. Each kept result holds the billed sends its fill made, and a call
it answers is told each as an observed product event, `outcome: saved`, `saved_from` the send's id, under that call:
nothing is written for a hit. Beside it, a billed send's record and outcome no longer count in a read's generation, so a
tenant's kept billed read is answered again and drops no other, and a read of `IBilledSends` keeps nothing.

**Why:** a read every tenant asks alike, billed per send, was persisted by hand in every app, each table its own guess at
when the answer goes stale and none of them holding who paid. A key Levee makes can leave out the scope only where the
read is `Unscoped` and `Shared`; a tenant's credential is the one thing that can make the vendor answer one tenant
differently, so it's refused rather than trusted; and the send a hit saved is told beside the sends that were made, so
the cost it didn't pay shows where the cost does.

**Costs:** what changes at the vendor shows only once the seconds pass, so they're chosen as its answer stays true; a
shared fill that needs a tenant's credential is a bug, thrown, never answered from another tenant's.

Since: a credential sealed on a connection the platform holds, its table `ShareAcrossScopes`, is sent under a fill:
[built](a-platforms-connection-sent-under-a-read-kept-for-everyone.md).
