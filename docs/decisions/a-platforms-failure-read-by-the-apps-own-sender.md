---
status: built
release: 0.20.0
from: an audit
---

# A platform's failure read back by a sender of the app's own

Built: `Error.FromResponseAsync(response, ct)` reads a failure the platform answered back into its `Error`, the one way
`Levee.Client` reads it (the reader is now theirs alike): a problem agreeing with its status is the platform's own kind,
code, fields and trace, `internal` included; a 401 or 403 with no body (the Host's authentication refusing a credential
before any operation reads it) is `unauthenticated` or `access.not_granted`; and anything else (a proxy's page, a body
that breaks off, one past 1 MiB, the most taken to parse, a problem that disagrees with its status) is
`platform.unreachable`. Each keeps the response's `Retry-After`. A remote MCP server's
`Send` and `List` hand each failure to it ([Options](../clients.md#options)).

**Why:** a sender of the app's own over its own `HttpClient` had only `Error.Of`, which refuses `internal` (the
dispatcher's alone, for a bug), so a Host's bug reached the agent as some other kind, or as a throw, its trace lost;
Levee's reader was internal. No new error model: the existing reader, made public as one method.
