---
bump: minor
---

## Upgrading
- **An MCP client that reads a refused `tools/list` by its JSON-RPC code:** a caller's refusal is now coded as its HTTP
  status (`401` unauthenticated, `403`), no longer `-32603`; a server's failure (`caller.unconfirmed`) stays `-32603`. The
  message is Levee's problem body, as before.

## Levee.Mcp
- **A refused `tools/list` says whose refusal it is:** every refusal answered JSON-RPC `-32603` (internal error), the
  caller's own too. It's coded as its HTTP status where the caller is refused, `-32603` only where the server failed
  ([Clients](docs/clients.md)).

## Docs
- **The authenticator enrollment page leaves its cache headers to antiforgery:** it set `Cache-Control: no-store`, which
  the antiforgery token it hands out overrode with `no-cache, no-store`, logging a warning on every GET.
