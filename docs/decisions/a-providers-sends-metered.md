---
status: built
release: 0.9.0
from: apps
---

# A provider's sends, metered

Built: every attempt `Levee.Http` makes of a provider's action, a tenant's endpoint's and a client-credentials token
endpoint's included, is an observed product event as it ends (`provider.attempt`, `ProductEvent.Provider`): the
provider, the action, the connection its credential names, a tenant's endpoint's origin and never its path, the attempt
by number, its outcome (the status's class, or Levee's code for how it failed unanswered), its duration and the call's
id, a billed send's own. It's under the call whose handler sent it, as the dispatcher saw that call come in: its scope,
operation, subject, entry and credential. It goes through the drains as every observed event does, best effort; nothing
is written to the database per send, and where no drain takes observed events nothing is built.

**Why:** every app ends up counting its vendor calls per tenant (a quota, a cost split, a vendor that's slow for one
customer), and each wrapped its typed clients by hand to do it, missing the retries, the token exchanges and the
tenant's endpoints its wrapper didn't see. The attempt is Levee's to see, and the call it's under is the dispatcher's;
a billed send's record stays the complete one, and the event joins it by id.

**Instead of:** a table of sends per tenant written per attempt, which would add a write to every vendor call for what's
analytics; the billed sends' record is kept for what must reconcile against an invoice.
