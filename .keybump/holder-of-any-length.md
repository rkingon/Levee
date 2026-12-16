---
bump: patch
---

## Upgrading
- **A new migration of the app's runs `migrationBuilder.UpgradeLeveeSchema()`:** it keys the idempotency keys and once
  markers by a holder's key, holding both tables until it commits: a call reaching either waits for it. 0.17.0 Hosts
  keep working after it, but for a key at Postgres's index limit whose long holder compressed small, which it refuses
  ([From 0.17.0 to 0.17.1](docs/deploying.md#from-0170-to-0171)).

## Levee.EntityFrameworkCore
- **A holder of any length claims an idempotency key and a once marker:** each ledger keys the holder by `holder_key`, its
  bytes under 32 of them and its SHA-256 from 32 on, kept by a trigger, where 0.17.0 kept it whole and a long one
  failed the claim past Postgres's 2,704-byte index entry. Every writer still compares the holder whole, and refuses a row
  of another holder under the same key rather than reading it. The writers' signatures and answers are 0.17.0's. See
  [the decision](docs/decisions/a-holder-of-any-length-in-the-ledgers.md).

## Docs
- **[Operations' known limits](docs/operations.md#known-limits):** a holder's length is no longer one.
