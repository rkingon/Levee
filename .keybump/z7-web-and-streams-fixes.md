---
bump: patch
---

## Levee.Web
- **A page the platform refuses again right after it reloaded isn't reloaded again:** a fragment refused as no one for a
  signed-in browser reloads the page, so the session's own sign-in can refresh or end it; one refused again within
  seconds of that reload (a platform that trusts another issuer or audience than the web's tokens carry) reloaded without
  end, where it's now shown as any failure and logged once with its `Fix:`.
- **A sign-in leaves no correlation or nonce cookie behind:** a challenge the web answers itself (the sign-in's same-site
  step, the page to try again, a guest given back) kept the pair OpenID Connect's handler had already set for it, one
  pair per sign-in until it expired; it now sets none, and another tab's sign-in still at the provider keeps its own.
- **A live page's stream opening as the web stops is answered `503`** (`operation.cancelled`), where it threw out of the
  endpoint into the server's log.

## Levee.AspNetCore
- **A subscription stream the Host stops as it writes its first event is answered `503`,** as one still opening is, and
  one it stops mid-write ends quietly: the server logged an unhandled `OperationCanceledException` from its writer.

## Levee.EntityFrameworkCore
- **A signal listener whose connection sets `KeepAlive` stops within a second too:** it waited on Npgsql's keepalive-bounded
  wait, so a stop that wait missed held the Host for up to the keepalive interval. It now waits a second at a time like
  any listener and keeps its connection alive itself at the `KeepAlive` interval, still hearing what commits meanwhile.
