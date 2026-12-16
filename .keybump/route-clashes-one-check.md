---
bump: patch
---

## Levee.Inbound.Host
- **A webhook's route is left to routing, never compared as the Host starts**
  ([decision](docs/decisions/one-check-for-every-route-levee-maps.md)): it names `{connection}`, so it's never the literal
  path the startup check compares. One mapped where the operations' `POST {name}` takes the same requests
  (`/ops/{connection}` beside the operations at `/ops`) is answered ambiguous at its first delivery: map it apart, as
  `/webhooks/<vendor>/{connection}`.
