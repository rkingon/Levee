---
bump: patch
---

## Levee
- **A staff delegate is made of what its request's token was validated as, never of the request's claims:** the Host's
  validation sets what it took (the connection, the subject, the words) on the request, and the generated mapping makes the
  app's staff-delegate record of that first, whatever a claims transformation changed or replaced of the claims since,
  bound to that connection; a request whose token wasn't a staff delegate's makes none, whatever its claims name. The
  mapping's call is `LeveeDelegation.Validated`, refused by hand by LEVEE020, in place of `LeveeDelegation.Bound` and
  `LeveeDelegation.Caller`.

## Levee.Identity.Host
- **What a token is held to is read once, as it's validated:** a stream's recheck, introspection and a code's or refresh
  token's redemption hold the token to what was read of it then, so a claims transformation changing the request's claims
  in place changes nothing of what an open stream is held to.
