---
status: built
release: 0.29.0
from: a consumer
---

# A call handing out words its connection was consented before

Built: `[property: HandsOutAccess]` on the input that carries the access words an operation hands out (Levee's own
`levee.keys.issue` and `levee.clients.issue` are marked, and so may an app's). A delegate's MCP call, a member's connected
app's or a staff connection's, whose token lacks a word it needs, the tool's own or one the call hands out, is answered
`403 insufficient_scope` with the scope to ask for: those words beside what its consent holds that may still be granted, since
consenting again replaces the connection. Only where consenting again can give it every one (the resource offers it to that
kind of caller, a member's roles grant it, it isn't Levee's own administration's, a member's delegate can run the operation
at all); otherwise the call goes on to its own refusal. The gate reads the tool's arguments as the MCP projection binds them:
never an input the server binds itself, nor one of the wrong shape.

**Why:** an app's own `clients.issue`, called over MCP, answered `access.beyond_issuer` because the connection was consented
before those words existed, and the client had no way to learn what to ask for. MCP's authorization asks a resource to name
the scope a call needs; the dispatcher still decides.
