---
status: built
release: 0.0.1-alpha.6.12
from: a consumer
---

# A sealed credential that doesn't open answered as a declared error, never thrown

Built: at a send, a connection's sealed credential that doesn't open under its own row (copied from another, altered, its
key gone from the ring), or opens to what the send can't carry (a member missing, a control character in a header, a
Basic username with a colon, a path segment of dots), answers `provider.credential_unreadable`, `Forbidden`, never
retried; one whose key the ring can't reach now answers `provider.credential_unavailable`, `Unavailable`, retried with the
job's backoff. Nothing is recorded, exchanged or sent, for each form (`Bearer`, `Basic`, `Header`, `Headers`, `Query`,
`Path`, `ClientCredentials`, a sealed credential an exchange hands back). The ring's protector is made inside the judgement,
so a key store that fails as it's read is judged too. What's still thrown is the adapter's bug: a credential sent before
it's saved, from no row, outside the operation that loaded it, in the one that sealed it, off its provider's origin, or
with no key ring.

**Why:** both were thrown, a `RepeatedBugException` and an `InvalidOperationException`, so an app saw `internal` for what
is the tenant's data or the platform's key store, and couldn't tell "reconnect your account" from "try again" from a bug.
Each is a failure the app maps, so each is a code of Levee's own, declared by every operation as the other `provider.*`
codes are. `Forbidden` follows [a refused vendor credential](a-refused-vendor-credential-has-its-own-code.md): the
platform's setup refuses it and an operator, or the tenant, fixes it. No `RetryAfter`: Levee has no wait to give for a key
store that's down, so the job's backoff is the wait.
