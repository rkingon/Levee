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
  minted again for the session, paired with the cookie that request read or issued (never a second one), so it no longer
  answers 400 as expired when posted at once.
- **A consent's same-site step replaces no antiforgery cookie, whatever minted one before:** a browser arriving from another
  site without its Strict cookie keeps the one it holds, though the app's middleware minted a token for that request.

## Docs
- **The security guide says what a renaming transformation does** (the caller stays the one Levee validated), the staff
  connector's section that a Host's consent maps its route's named session whatever a policy merges beside it, and the
  anonymous-endpoint, changing-provider limit.
- **Another request's credential is stated exactly:** where the Host's authentication service answers one request with
  another in flight's, the request is never mapped as the other's: no one, or its own credential where its own call
  answered it (the notes said 401 alone).
- **The Tool's refusal of a schema 0.18.0's upgrade didn't reach** reads true from the Tool and the Host alike: the deploy
  stops there, and the Host doesn't start.
