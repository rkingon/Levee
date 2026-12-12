---
status: built
release: 0.13.1
from: a trial
---

# The scaffold's MCP server running every call as anonymous

Built: the scaffold's MCP takes its caller from the request's user through the same function `/ops` does
(`Authentication.Principal(request.User)`), so a Host that signs people in is signed in on both, and switching to
Levee.Identity is `LeveeSignIn.Principal` in that one place, guarded as the request's user may be null
(`request.User is { } user ? LeveeSignIn.Principal(user) : null`, [Third-party clients](../sign-in.md#third-party-clients)).

**Why:** a server over HTTP has a request user for every call, and an anonymous MCP beside a signed-in `/ops` was the
wrong starting point for an app that adds sign-in or third-party clients.
