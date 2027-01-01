---
status: built
release: 0.34.0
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

A trial in two apps settled the rest. An adapter maps the platform's refusals in one step (`MapRefusals`), since a code
of theirs handed on is one no operation of the app's declares. The platform's own fault or rate limit is the provider's
failure and passes, the same partway through a subscription as on a call, so either is tried again alike. A `Guid` send
id is passed as its text (LEVEE130), so no contract changes to call a platform. The catalog carries `[Secret]` and
`[Personal]`, so the client's types are redacted as the platform's are. A stand-in answers the operations it writes
alone, since an app is granted many more than it runs in Development.

Not taken:
- **Holding a value object's pattern in the client:** the pattern is the platform's to widen, and a client behind it would
  refuse a value, sent or answered, that the platform takes. The platform refuses one that's wrong.
- **Shorter type names** (`InvoicesPaymentsBankTransferRejected`): a name is made of its own type's alone, so what the
  platform adds renames nothing. Shortened where nothing clashes today, it would change the day something does. An
  adapter that wants a shorter one writes a `using` alias.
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
