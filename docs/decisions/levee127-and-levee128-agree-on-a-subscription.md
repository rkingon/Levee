---
status: built
release: 0.12.0
from: a trial
---

# LEVEE127 and LEVEE128 disagree on a subscription's test

Built: a subscription's test written as LEVEE127's fix names it, `await dispatcher.SubscribeAsync(...)`, has its refusal
as it opens asserted on what that call answered, inline or from the local it initializes, as a send's is: LEVEE128 traces
`Outcomes.Failed` to `SubscribeAsync` as it does to `SendAsync`. LEVEE128's own fix names the call the asserted result's
type says answered it: `SubscribeAsync` for a stream's, `SendAsync` for any other, and both, with when each applies,
where its type is still a parameter.

**Why:** a trial agent followed LEVEE127's fix and LEVEE128 then refused `Outcomes.Failed` on `SubscribeAsync`'s
result, so it asserted the error by hand: two rules whose fixes contradict leave the build no instructions.
