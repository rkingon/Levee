---
bump: patch
---

## Levee
- **A staff delegate is made of what its token was validated as, never of claims:** the Host's validation marks the
  token's authentication result with what it took (the connection, the subject, the words), the mark carried to whatever
  the Host's claims transformation makes of it, and the generated mapping makes the app's staff-delegate record of that
  first, bound to that connection. A principal of another scheme on the same request is mapped of its own claims, one
  merging the token's result with another scheme's is no one, and claims naming a staff delegate no validation marked make
  none. The mapping's call is `LeveeDelegation.Validated(user, ...)`, refused by hand by LEVEE020, in place of
  `LeveeDelegation.Bound` and `LeveeDelegation.Caller`.

## Levee.Identity.Host
- **What a token is held to is read once, as it's validated:** a stream's recheck, introspection and a code's or refresh
  token's redemption hold the token to what was read of it then, so a claims transformation changing the request's claims
  in place changes nothing of what an open stream is held to.
