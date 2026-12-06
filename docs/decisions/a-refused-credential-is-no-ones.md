---
status: built
release: next
from: an audit
---

# A key or a token that doesn't verify, answered as an anonymous caller

Built: a credential the Host's default scheme refuses (a key unknown, revoked or expired, a token that doesn't verify) is
401 on every route, `/ops`, the public API and MCP, before the app's delegate makes a principal; a request with no
credential is still the anonymous caller.

**Why:** a failed authentication leaves the request's user anonymous, so the generated mapping made an `AnonymousPrincipal`
of it: an operation anyone may call answered 200 to a revoked key, and one that needs a caller 403 rather than 401, so a
client couldn't tell a credential to renew from a permission it lacks.
