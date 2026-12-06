---
status: held
release: 0.0.1-alpha.6.2
from: a trial
---

# A keyed write's answer kept in the clear, `[Personal]` values included

Held: `levee_idempotency` keeps the answer each keyed write committed, as it was answered, so a retry with the key gets
the same answer back: a `[Personal]` value in it (a name, a complaint) is there as written, for the key's lifetime
(`LeveeOptions.IdempotencyKeyLifetime`, 24 hours), in its scope, read only by the subject that sent the key, through
Levee's functions, in that scope. An answer carrying a `[Secret]` isn't kept at all: a repeat is 409
`idempotency.replayed`. A key past its lifetime is never answered again, and its row goes when the same key is claimed
afresh or when it's swept: by Levee's jobs every few minutes since 0.8.0
([its decision](expired-keys-swept-by-levees-jobs.md)), or, in an app whose processes work no queue, by the owner's
`LeveeSchema.SweepExpiredKeys()` on a schedule of the app's, which then bounds how long a row stays. The security page's table of where values go lists it.

A write whose answer needn't carry the personal value answers what identifies it instead (its id, its version), and the
caller reads the rest with a read, which keeps nothing; a deployment that holds personal answers for less shortens the
lifetime.

**Why:** a replay must be the answer the first request got, so the table can't redact it, and sealing it would need a key
ring every node shares (Data Protection's, persisted), which a Host isn't required to have. A ring rotated, lost or
not shared would turn a retry into a failure exactly when a client retries after a lost answer, and a key's whole
purpose is that retry. The row is reached by nothing but the scope and subject that wrote it, and the answer it holds
is one the caller was already given.
