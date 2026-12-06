---
status: built
release: 0.8.0
from: an audit
---

# A key or a token that doesn't verify, answered as an anonymous caller

Built: a credential the Host's default scheme refuses (a key unknown, revoked or expired, a token that doesn't verify) is
401 on `/ops` and the public API (and MCP, where the Host takes keys), before the app's delegate makes a principal; a request with no
credential is still the anonymous caller.

**Why:** a failed authentication leaves the request's user anonymous, so the generated mapping made an `AnonymousPrincipal`
of it: an operation anyone may call answered 200 to a revoked key, and one that needs a caller 403 rather than 401, so a
client couldn't tell a credential to renew from a permission it lacks.
