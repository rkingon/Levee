---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# A vendor's refusal (a key refused, input it can't serve) answered as `Unavailable`, retried and billed again

Built: LEVEE023 refuses `Error.Unavailable(code, message)`, or `Error.Of(ErrorKind.Unavailable, ...)`, made in an
action's read. What a read is handed came after Levee answered every transient status itself (429, 408, 5xx), so it's
the vendor's answer, the same next time. The closed set already has the kind for each: input the vendor can't serve is
`Validation` (or a case of the result, where it's an outcome), and a credential refused or an answer the platform didn't
expect is `reply.Unexpected(...)`, `provider.unexpected_response`, which is `Conflict` and never retried. A wait the
vendor names stays `Unavailable`, the overload with one. A credential refused has [its own code](a-refused-vendor-credential-has-its-own-code.md) since
0.0.1-alpha.6.2, `reply.CredentialRefused(...)`.

**Why:** `Unavailable` says the same call may succeed later, and every retrier believes it: a client within its budget,
a job with its backoff. A deterministic refusal called transient was sent three times, and a billed action billed for
each. The rule is decidable where the mistake is made: the read can't see anything transient, so nothing it builds is.
