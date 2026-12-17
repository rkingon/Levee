---
bump: patch
---

## Levee.Identity.Host
- **A staff delegate is the token's authentication result's, never the request's:** a route reading a person's session by
  its own scheme (a Host's consent route) on a request that also carries a staff connection's bearer token sends as that
  person, and a principal an authorization policy merges of both is no one; neither is read through a request accessor, so
  a Host registering its own `IHttpContextAccessor` changes nothing of who a token's caller is.
- **A Host taking staff's connections authenticates through its sign-in's own service:** the `IAuthenticationService` it
  registers runs the app's `IClaimsTransformation` as ever and carries what a staff connection's token was validated as to
  what the transformation makes. One of the app's own in its place refuses the start, naming it.
