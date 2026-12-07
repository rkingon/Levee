---
bump: minor
---

## Upgrading
- **Levee's schema of 0.11.0 keeps connections' OAuth grants:** `migrationBuilder.UpgradeLeveeSchema()` as the owner, then
  Levee's grants. Nothing uses them until a provider authenticates by a connection's consent; a Host that has one doesn't
  start before both have run.
- **Levee.EntityFrameworkCore takes `Microsoft.AspNetCore.DataProtection`** (it took its abstractions), so a grant's key ring
  is checked as the Host starts; `Microsoft.Extensions.Hosting.Abstractions` moves to 10.0.15 with it.

## Levee.EntityFrameworkCore
- **Connections' OAuth grants, kept between nodes:** `levee_oauth_grant` and `levee_oauth_code`, which the runtime role
  holds no privilege on, reaching them only through Levee's writers, each held to its transaction's scope and refusing a
  platform's or a parent's. Every token is sealed under the app's Data Protection key ring before the store sees it,
  bound to its database, row, scope, provider, consent and part. A consent's generation only grows; a refresh is claimed
  and committed before anything is exchanged and ended only under its live claim, so a lease that ran out writes nothing
  and its refresh token, which may have reached the vendor, is never handed out again; an authorization code is recorded
  as spent before it's handed over, and its consent's end is fenced by any newer consent or disconnect; a disconnect
  commits or rolls back with its operation's write.
- **A Host keeping grants starts only on what keeps them:** Levee's schema of 0.11.0 and its grants, the runtime role
  reaching neither table nor in a predefined role that reads every table; a key ring that's Data Protection's own and seals
  what it opens; and, outside Development, the ring kept in a repository every node reads, under an application name of
  the app's, not its directory.

## Repository
- **The grant ledgers' conformance kit** (`src/Shared/OAuthGrantLedgers.cs`) checks every ledger Levee ships through what a
  send uses, on two nodes over one store: Postgres's across two hosts as the runtime role, and an in-memory one.
