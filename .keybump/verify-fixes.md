---
bump: patch
---

## Levee
- **A staff connection's repeat past its deadline is refused:** a call sent again under the same idempotency key through a
  staff connection, whose deadline passed as it waited on the first, is answered `unauthenticated` as any call past it,
  never with the first call's result.

## Levee.AspNetCore
- **A Host consent's form begins for its session whatever the Host minted before it:** a form whose page the Host's
  middleware minted an antiforgery token for earlier in the request (for the user a group's or fallback policy merged) is
  minted again for the session, of the browser's own cookie, so it no longer answers 400 as expired when posted at once.

## Docs
- **The security guide says what a renaming transformation does** (the caller stays the one Levee validated), the staff
  connector's section that a Host's consent maps its route's named session whatever a policy merges beside it, and the
  anonymous-endpoint, changing-provider limit.
