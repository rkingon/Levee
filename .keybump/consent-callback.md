---
bump: patch
---

## Levee.Web
- **Two consents begun in one browser each come back:** the consent cookie is the attempt's own, named by a digest of
  its `state`, so a second begin (another connection, another tab) no longer replaces the first's and refuses its
  callback; a finish forgets only its own attempt's cookie. A store that didn't answer (`store.unavailable`) keeps the
  cookie for the same link, as a key ring that didn't already did.

## Levee.AspNetCore
- **The same, in a Host with no web.**

## Levee.Http
- **A consent's finish reads its attempt as its caller's:** under the caller's cancellation and its job's deadline,
  rechecked before the code is spent, so a caller that leaves or runs out first spends nothing; a lookup the store didn't
  answer in time is `store.unavailable` with nothing spent, not an exception. Once the code is being spent, the spend and
  the exchange still run whatever the caller does, and a spend the store didn't answer is `provider.unavailable`.
