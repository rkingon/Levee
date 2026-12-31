---
status: built
release: next
from: the maintainer
---

# One Levee platform calling another: named, given its address, and typed from its catalog

Built: `dotnet levee connect Billing --url https://billing.example.com/ops` asks the platform as the app's OAuth client
there for the operations it was granted (`GET /ops/catalog`, listed as `GET /ops` lists them) and writes a typed provider
client of them into the Adapter project, `[Provider("billing", Platform = true)]`. Run again it says what changed and takes
it; `--check` fails CI on it. A platform on an earlier Levee is connected from its committed `catalog.json`.

**Why:** the catalog already says everything a client needs, and a platform calling another wrote it all again by hand: the
records, the codes, the keys, the token. The call is a vendor's in every other way (it's down, slow, retried, answered
twice), so it's a provider client rather than a transport of its own, and the types stay in the adapter, so one
platform's contract never becomes the other's.

Not taken:
- **gRPC between the two:** a second surface beside `/ops`, with its own schemas, authentication and errors, for calls
  and streams `/ops` already serves over plain HTTP.
- **A shared package of the platform's Contracts:** it ties the two releases together, and puts one platform's types in
  reach of the other's Application.
- **`Levee.Client` in an adapter:** it's how a platform's own clients reach it, built on its Contracts project. A server
  calling another needs what a provider's has: writes held to an External operation, keys that outlive a job's attempts,
  Development that sends nothing.
- **Destructive operations:** a person approves each call of one, and no one is there to.
- **An idempotent write sent with no key:** idempotent says a repeat is harmless, not that it answers the same, so every
  write is keyed.
- **The platform calling back:** its events reach the other as [webhooks](../webhooks.md) do; a stream the caller opens
  covers what's asked for live.
