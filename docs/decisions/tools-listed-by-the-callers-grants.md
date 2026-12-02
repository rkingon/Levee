---
status: built
release: 0.0.1-alpha.6.2
from: a consumer
---

# MCP's tools/list shows every operation, whatever the caller's grants

A listing shows each caller what the app's policy lists to them: `IAccessPolicy.ListsAsync(principal, operation)`, a
default member answering true, so a policy that doesn't answer it lists as before. `Levee.Mcp`'s `tools/list` and
`GET /ops` leave out what it doesn't list. It only hides: every call is still `AuthorizeAsync`'s, and a hidden tool called
anyway is refused exactly as it would be listed, never answered as unknown. `tools/list` asks the `Principal` delegate on
each request and answers `cacheScope: private`; `GET /ops` answers `Cache-Control: private`; the server's tool collection
is never changed per caller, so no session's listing notifies another.

**Why:** an agent holding one narrow grant was handed every tool it could never call, spending its tool budget and context
on them. `AuthorizeAsync` decides on the call's input and resolved scope, which a listing doesn't have, and asking it with
an input or a scope made up for the question would judge something no caller sent: a policy reading the input's tenant
judges an invented one. Which access words a principal is ever granted is the question a listing can ask, and the policy
already knows it, so it's a member of the same interface, beside the grants it must agree with, rather than a second hook
registered apart that drifts from them. A hidden tool answered as unknown would make the listing a second policy to keep
in step, and would hide nothing: the catalog is published and tool names follow a fixed rule. `GET /ops` follows it
too, since it's the same internal surface for the platform's own clients; the catalog a developer reads whole is
`catalog.json`. No rule holds `ListsAsync` to `AuthorizeAsync`, which no analyzer can compare; the policy's tests do.
