---
status: built
release: 0.11.0
from: a consumer
---

# A web's signed-out visitor's write sent with no idempotency key

Built: a web (Levee.Web) tells its `LeveeClient` whether the request's visitor signed in, asked as each call is sent, so
a signed-out visitor's write goes with no `Idempotency-Key` and is sent once, never retried; a signed-in one's carries
its key and is retried under it. A write a request left running past its end goes as its forwarding handler then sends
it, as no one. A web whose visitors may sign in leaves `IdempotencyKeys` on; a public web, which never forwards a
credential, keeps it off, as does any other client that sends as no one.

**Why:** a web serves both kinds of visitor through one client, and with keys on (the default) every write carried one.
The platform refuses an anonymous caller's key (`idempotency.invalid_key`), since every anonymous caller is one subject
and one's key would answer another's request, so a signed-out visitor's write through such a web was refused. Turning
keys off for the whole web took them from its signed-in callers too. A retry of an anonymous write has nothing to be
keyed to, so it isn't sent again: the visitor's next submit is a new write. A web whose signed-out calls go as
something other than no one (its own service account) loses retries for them, not the write.
