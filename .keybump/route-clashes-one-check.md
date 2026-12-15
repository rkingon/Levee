---
bump: patch
---

## Upgrading
- **Every route Levee maps is held apart by one check as the Host starts**
  ([decision](docs/decisions/one-check-for-every-route-levee-maps.md)). Newly refused: an app's own endpoint that takes a
  webhook's delivery or ties with it (`POST /hooks/{id}` beside `MapLeveeWebhook<T>("/hooks/{connection}")`; for a source
  the app connects with `o.Connect`, a literal beside it too); two webhooks that tie; two of Levee's routes of any kind
  that tie or where one takes the other's requests (the probes mapped twice, a web's path at a provider's); a webhook a
  request's host, order or a parameter's values route ahead of the operations (`RequireHost` on the webhook alone, an
  order ahead, `{tenant:int}` beside `{tenant:guid}`, which 32 zeroes both take). Each names both moves: the webhook's
  route, or Levee's setting. A Host composing the inbound module now runs these checks itself where no unit of work's
  package does, so an app endpoint at an operation's or a probe's path refuses that Host's start too.
- **Two hosts' ports are compared as numbers** (`:0443` is `:443`), and a request's host is routed to the endpoints its
  most specific host names before order ranks them, as ASP.NET does: an app's endpoint on a named host a probe's wildcard
  covers is refused even ordered behind it.
