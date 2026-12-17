---
bump: patch
---

## Levee.Identity.Host
- **What a token is held to is read once, as it's validated:** a stream's recheck, introspection and a code's or refresh
  token's redemption hold the token to what was read of it then, so a claims transformation changing the request's claims
  in place changes nothing of what an open stream is held to.
