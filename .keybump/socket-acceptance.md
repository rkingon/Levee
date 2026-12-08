---
bump: minor
---

## Levee
- **A delivery from a vendor's socket held open is processed as a poll's is**, with its connection's root and `where`
  but no webhook key.

## Levee.EntityFrameworkCore
- **The inbox keeps a vendor's socket held open by one holder at a time** (what a held connection, Slack's Socket Mode or
  Discord's gateway, is accepted under): `levee_inbound_socket` keeps each connection's claim and the cursor its envelopes
  committed, and `levee_inbound_socket_accept` keeps envelope after envelope under one claim, each with the root held, as
  a webhook's delivery is kept. A successor takes the claim over once the accepts in flight under it commit; from then a
  superseded holder's accept keeps nothing and is answered nothing it could acknowledge, a duplicate included. A
  delivery's `via` admits `socket`, processed with its root and `where` but no webhook key. The next
  `LeveeSchema.Upgrade` and grants install it; a Host with a held socket's source doesn't start until both have run.
