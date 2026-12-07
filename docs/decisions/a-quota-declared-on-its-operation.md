---
status: built
release: 0.9.0
from: the maintainer
---

# A quota declared on its operation

Built: `[Quota("lookups", By = QuotaBy.Subject, Limit = 100, WindowSeconds = 3600)]` on an operation counts its calls by the
caller's subject or its scope in fixed windows, in `levee_quota`, which the runtime role reaches only through
`levee_quota_take`. A write's call is counted in its own transaction, after its admissions and its idempotency key's
answers, so a repeat isn't counted and a rollback gives the call back; one key's writes queue on its count to the commit. A
read's is counted apart, before its kept answer or its handler, and a count that can't be taken refuses it unless it declares
`WhenUncounted = Uncounted.Allow`. Past the limit the call is `quota.exceeded`, `Unavailable` with the time until the window
ends, which `LeveeClient` waits for only within its retry window and a job snoozes until. Operations sharing a quota declare it
alike, or the Host doesn't start; expired windows go with Levee's periodic sweep.

Not built: a count by an input member (sign-ups per address). An input is the caller's to choose, so a count by it is a count
by what the caller says, and its key would be a person's data kept in the clear; it's the handler's, over a unique row of the
app's (one sign-up per address), or an admission's refusal of what such rows say ([held](a-quota-counted-by-an-input-member.md)).

**Why:** Every app limits something, and what it writes compiles wrong: a count then an insert that two calls pass at once,
or a quota reserved in an admission, which decides and doesn't act (LEVEE117). Counting with the write's own transaction makes
the count and the write one.
