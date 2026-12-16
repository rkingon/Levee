---
bump: patch
---

## Upgrading
- **A web scaffolded before 0.17.0 adds `Plain` to its layout before pasting the docs' consent refusal page:**
  `[Parameter] public bool Plain { get; set; }` in `Components/Shell.razor`, a form the layout has rendering only where it's
  false; without it the page builds and every refusal is a 500 ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Webhooks
- **A delivery under `dotnet levee dev` lands in the inbox** (`dotnet levee dev inbox --channel webhook`), to the endpoint's
  origin alone, never sent; each endpoint's its own ([the decision](docs/decisions/a-tenants-webhook-lands-in-the-dev-inbox.md)).
- **An app that takes `IWebhooks` and declares no delivery operation refuses to start,** naming what takes it, instead of
  answering its first subscription a 500 ([the decision](docs/decisions/webhooks-taken-with-no-delivery-refuse-the-start.md)).

## Levee.Http
- **A captured delivery to a tenant's endpoint is one per endpoint:** keyed by the vendor key and the endpoint's row, so two
  endpoints sent one event are two in the inbox.

## Levee
- **A dev trace names the holder a call ran as and a client as a client:** `principal.holder` (the app's key, `agent:42`)
  and `kind` `client` or `delegate` ([the decision](docs/decisions/a-trace-names-the-holder-and-the-callers-kind.md)).

## Levee.Cli
- **`dotnet levee dev trace` and the UI write the caller's holder** (`client agent-1 in acme holding agent:42`).
- **`new --web` and `generate web` write a layout taking `Plain`,** and pass it from the sign-in pages of links alone, as
  the docs' pages do ([the decision](docs/decisions/a-scaffolds-layout-takes-plain.md)).

## Docs
- **[Developing locally](docs/dev.md#trace), [Outbound webhooks](docs/webhooks.md):** the caller's kind and holder in a
  trace; a webhook in the inbox; the start refused without a delivery.
