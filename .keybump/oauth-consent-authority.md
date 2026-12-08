---
bump: patch
---

## Levee.Http
- **Whether a connection's OAuth token may be sent is one decision, the store's:** every send, wait, 401 retry and refresh's
  end is decided with the grant held, against the consent the call holds and the grant's state, and a send carries only a
  token the store chose. Each attempt is asked again as it's handed to the wire, a retry's included, so a reconnect or a
  disconnect committed before then holds for it on every node. A refresh's end the store never answered sends nothing
  (it sent the former account's token after a reconnect); a disconnect after a call read the grant answers
  `provider.consent_superseded` on every node (it answered `provider.consent_required` on another); a refresh claimed as a
  call runs out is ended on its own, the call answering `provider.unavailable` on time and the next sending what it got.

## Levee.EntityFrameworkCore
- **A grant is its row's:** on a root every subscope of a partition shares, one consent is sent from every subscope and a
  disconnect or replacement in any holds in all (each subscope kept a grant of its own). A grant on a root that isn't
  isolated by scope or by partition, or asked from a scope spelled other than the row's owner, is refused. A row handed
  another row's grant value is removed or regranted only once its own grant is disconnected.
- **The grant store's answers are a closed type:** `levee_oauth_grant_decide`, answering `levee_oauth_verdict`, replaces
  `levee_oauth_grant_read`, `levee_oauth_refresh_begin` and `levee_oauth_refresh_end`, and the consent and disconnect writers
  take the row's table, key and grant; within 0.11.0's own schema, so nothing upgraded from 0.10.0 changes.
