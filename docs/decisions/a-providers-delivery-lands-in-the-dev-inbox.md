---
status: open
release: next
from: the maintainer
---

# A provider's delivery lands in the dev inbox, and a vendor's webhook can be replayed

Open, slotted into [0.16.0](../roadmap.md#0160): a provider action marked `[Delivers(DeliveryChannel.Email)]`, with its capture registered where the provider is (`AddLeveeDelivery<TClient, TBody>(nameof(...), body => new DevDelivery([...]) { ... })`, and the vendor's record it answers where the action reads one), is answered in Development at the transport's edge and never sent, and kept in `dotnet levee dev`'s inbox with the call that made it ([the inbox](../dev.md#inbox)). Nothing is taken for a delivery that isn't declared, and a declared one with no capture, or sent through the vendor's SDK, is refused before anything leaves. A sign-in code or invitation is the app's own operation; a delivery made while it runs is code-bearing, read only by `dotnet levee dev inbox --code --to`. Letting a provider through to its vendor is the provider's dev choice (`DevUses.Real`, or one run's `--real`), not a second setting of the inbox's. `dotnet levee dev inbound <route> --file <payload>` replays a webhook once through the Host's own route, signed there for its connection by the first scheme Levee knows that the source's own verifier accepts, or sent as a fixture the vendor signed ([replayed](../dev.md#a-vendors-webhook-replayed)). One stand-in for what the app doesn't own, [the decision](local-development-stands-in-for-what-the-app-doesnt-own.md). Not over MCP: the inbox is the collector's, the tool's process, never a Host's catalog.

**Why:** in Live mode locally an app wants its vendors' real answers for some lookups and never a real mail or text to a person, and a sign-in needs its code; a declared delivery, captured below the pipeline, keeps every retry, once marker and billed record running as against the vendor while nothing reaches anyone. A webhook's signature is the source's own code, so a replay signs only by what that code accepts, inside the Host where the connection's keys are.
