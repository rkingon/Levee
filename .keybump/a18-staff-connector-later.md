---
bump: major
---

## Upgrading
- **Staff through any MCP client arrives in 0.18.1:** a Host composing `o.ThirdPartyClients(t => t.Staff())`, or
  `.LeveeStaffAccess(...)` on a resource, doesn't start, its message saying so and the fix: take it out, and keep staff on
  their own sign-in at the Host, where Levee's administration, the Approvals page and the Credentials page are theirs.
  A member's third-party clients are unchanged ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).

## Levee.Identity.Host
- **`t.Staff()` and `.LeveeStaffAccess(...)` refuse the Host's start** until staff connections through third-party
  clients arrive, in 0.18.1; nothing in 0.18.0 issues a staff delegate's token.

## Docs
- **What Levee defends against** ([security](docs/security.md#what-levee-defends-against)): the Host's own authentication
  pipeline (its claims transformations, an authentication service it decorates or replaces, results it copies or
  replaces) is trusted; what Levee holds whatever it does, and the four paths 0.18.1 reads past it
  ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)).
- **The roadmap's 0.18.1:** staff through any MCP client, and those four paths
  ([the decision](docs/decisions/staff-through-any-mcp-client.md), open).
