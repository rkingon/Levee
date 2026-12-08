---
bump: patch
---

## Levee.Web
- **A signed-out visitor's write through a web is no longer refused:** the web's `LeveeClient` sends it with no
  idempotency key, which the platform refuses from an anonymous caller (`idempotency.invalid_key`), and sends it once,
  never retried; a signed-in caller's write still carries its key and is retried under it
  ([decision](docs/decisions/a-signed-out-visitors-write-goes-with-no-key.md)).

