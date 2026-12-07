---
status: built
release: 0.10.0
from: the maintainer
---

# A quota counted by an input's member (sign-ups per address)

Built: `[Quota("sign_ups", By = QuotaBy.Member, Member = nameof(Address), Limit = 3, WindowSeconds = 86400)]` counts each
value of the input's member, whoever sends it: in the scope the operation runs in, or across the platform for one that runs
in none. The member is a `string`, `Guid`, `int` or `long`, or a value object written as one, never nullable; it's counted as
Levee writes it (a string's text, a Guid lower case, an integer's digits), so wire values that read alike count alike, and
what's one value beyond that (an address's case) is its value object's parse. The Host sends the database the value's
SHA-256; the database counts it under an HMAC by a secret made with Levee's schema, which no role but the owner reads,
keyed with the quota's name, where it's counted and the scope. Operations sharing the quota count a member of one type in
one kind of place, or the Host doesn't start, and a Host counting by a member doesn't start where its role can't count one.
It was [held](a-quota-declared-on-its-operation.md) in 0.9.0.

**Why:** the input is the caller's to choose, so a count by it limits what's asked for, not who asks: one address signed up
over and over from many callers is what a count by subject can't see. Counted by the value itself, the quota's row would
keep a person's data in the clear, so it's kept under a keyed digest. The secret lives in the database, the one place every
Host already shares and the count already depends on: a key ring a replica didn't share would digest one value two ways,
and two Hosts would each admit the last call. Counted per scope, a tenant can't learn from a refusal what another sends.
The cost, recorded: the SHA-256 the Host sends is unkeyed, so a log of bind parameters holds a fingerprint a guessed value
can be checked against, even for a call refused before any statement of the app's runs; and a copy of the database holds
the secret with the rows, until the sweep removes a window long ended. One limit holds across a deploy only while every
replica counts it the same way: a change to what it counts by, its member or its normalization counts apart until the old
replicas drain.
