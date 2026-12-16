---
bump: patch
---

## Levee.Cli
- **A web's generated tests start it with its identity provider's settings:** `generate form`, `generate action`,
  `generate live` and `generate web` give every web test factory `Identity:Authority`, `ClientId` and `ClientSecret`,
  which a web that signs in through the Host (Levee.Identity) reads as it starts, one moved to it after its tests were
  written included; their tests answered 500 without them.
- **`--operation` takes the operation as the catalog spells it,** `notes.create`, or its type, `CreateNote`; one that
  isn't declared is told the `generate operation` that writes it, with the name where it goes. An operation whose
  `[Operation]` names it by a constant is refused, writing nothing, rather than its test stubbed under another name.
- **The generated `StubPlatform` reads the operation off the path's end,** so it serves a web whose platform moved
  `o.Paths.Operations` (and its client's `Prefix`). One written before keeps reading `/ops/`: replace its
  `Replace("/ops/", ...)` line with the one `generate web` writes now.
- **A job's attempt that failed as a bug names the type its operation threw,** as the attempt's own trace in the
  collector records it, never read from the attempt's error text; `dotnet levee dev trace` shows it (`threw`).
- **A provider whose every action delivers is `captured` in development,** not `standin`, in `diagram`, the dev page's
  catalog and `diagram diff`; a saved model with it is read only by this CLI or later.

## Levee.Analyzers
- **Generated code is stamped with the release that generated it,** `GeneratedCode("Levee", "<version>")`, not `0.0.1`.
- **LEVEE127 says how a test sends a webhook's operation:** as the connection the delivery came for,
  `InboundCallers.InScope(...)` (or `UnderParent`); a test posting the delivery to its route still credits none
  ([why](docs/decisions/a-route-test-credits-a-hooks-operations.md)), and [Testing it](docs/inbound.md#testing-it)
  shows both.

## Levee.Http
- **A delivery's capture says its shape whole:** `AddLeveeDelivery<TClient, TBody, TAnswer>` for an action that reads the
  vendor's answer, every type argument written, and no member for a delivery on the provider's stand-in.
