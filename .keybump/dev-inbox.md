---
bump: minor
---

## Levee.Http
- **`[Delivers(DeliveryChannel.Email)]` on a provider action, and its capture,
  `services.AddLeveeDelivery<TClient, TBody>(nameof(TClient.Action), body => new DevDelivery([...]) { Subject = ..., Text = ... })`**
  (a third argument, the vendor's record, for an action that reads one): in Development each send is answered at the
  transport's edge, never sent, and offered to `dotnet levee dev`'s inbox; its retries, once marker, billed record and logs
  run as against the vendor. A declared delivery with no capture, or one sent through the vendor's SDK, is refused before
  anything leaves ([the inbox](docs/dev.md#inbox)).
- **Each provider call is a step of its call's dev trace:** captured, passed through or refused, with the vendor's status.

## Levee.AspNetCore
- **A webhook's route takes `dotnet levee dev inbound`'s replay** in a Host run under `dotnet levee dev`: signed for its
  connection inside the Host by the first scheme its source's verifier accepts (Standard Webhooks, Stripe, GitHub, Slack,
  Shopify), or a fixture's headers as the vendor signed them; a Host outside dev has nothing that reads it.

## Levee.Identity
- **A sign-in code's delivery captured in Development is code-bearing**, read only by `dotnet levee dev inbox --code --to`;
  an invitation's too.

## Levee.Cli
- **`dotnet levee dev inbox [--to] [--channel] [--last N] [--json]`** lists the captured deliveries, and
  **`--code --to <address>`** the newest code sent to that recipient.
- **`dotnet levee dev inbound <route> --file <payload> [--header "Name: value"]... [--host]`** replays a vendor's webhook
  through the Host's own route ([replayed](docs/dev.md#a-vendors-webhook-replayed)).

## Levee.Analyzers
- **[LEVEE208](docs/rules.md#levee208-a-deliverys-capture-names-a-delivery):** a delivery's capture names an action marked
  `[Delivers]`.
- **[LEVEE209](docs/rules.md#levee209-a-delivery-is-a-provider-action):** `[Delivers]` is on a provider action.

## Docs
- **[Developing locally](docs/dev.md):** the inbox, and a vendor's webhook replayed
  ([the decision](docs/decisions/a-providers-delivery-lands-in-the-dev-inbox.md)).
