---
bump: patch
---

## Upgrading
- **A new migration of the app's runs `migrationBuilder.UpgradeLeveeSchema()`:** it keys the idempotency keys and once
  markers by their whole key's SHA-256, holding both tables, reads too, until it commits: a call reaching either waits
  for it. 0.17.0 and 0.17.1 Hosts keep working after it. From 0.17.0, upgrade straight to 0.17.2 by it: it keeps the key
  at Postgres's index limit that 0.17.1's upgrade refuses ([From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172)).

## Levee.EntityFrameworkCore
- **A key of any length claims an idempotency key and a once marker:** each ledger is keyed by `ledger_key` alone, the
  SHA-256 of its five parts' own SHA-256s in turn (a null scope apart from any text), kept by a trigger, where 0.17.1
  kept each part whole but the holder and a long one failed the claim past Postgres's 2,704-byte index entry (`54000`),
  a long subject or holder among them; the `Idempotency-Key` a caller sends is still 1 to 255 characters. Every writer
  still compares the key whole, and refuses a row of another key under the same `ledger_key`, another scope's included,
  rather than reading, removing or taking it. The writers' signatures and answers are 0.17.0's, whatever the session's
  `standard_conforming_strings`. See [the decision](docs/decisions/a-ledger-key-of-any-length.md).

## Docs
- **[From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172):** the release's migration, and the straight upgrade from
  0.17.0.
