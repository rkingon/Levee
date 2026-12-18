---
bump: patch
---

## Upgrading
- **Only the endpoint's own authentication is its caller:** on an endpoint authenticating by the default scheme, a result
  of another of Levee's schemes the Host authenticates and puts in the request's place (as its `IAuthenticateResultFeature`
  or as `http.User`) maps no one, answered 401. Fix: name the scheme in the endpoint's policy
  (`RequireAuthorization(new AuthorizationPolicyBuilder(scheme).RequireAuthenticatedUser().Build())`), or make it the default.

## Levee.AspNetCore
- **A request's credential is its own:** each call through the authentication service, and each answer of Levee's
  schemes, belongs to the request it authenticated; an authentication service of the Host's that answers one request with
  another in flight's (asking it within this request's call, or handing over what it answered, renamed) maps no one.
- **An endpoint maps only what its authentication evaluated:** the default authentication's answer, or the endpoint's
  policy's; another scheme's answer of Levee's, or a user one of Levee's schemes answered, put in its place maps no one.

## Levee.Identity.Host
- **The provider's pages read the cookie the browser presented whatever the Host's validation event does:** its ticket is
  copied as the cookie's handler reads it (from its data format, or its session store), before any validation event runs,
  so a Host that replaces the cookie's `OnValidatePrincipal`, Levee's with it, changes no account Connected apps, consent,
  device approval, account changes or the staff pages act for; the same holds for the external callback's ticket. A Host
  that replaces it still takes over what Levee's refused (an ended sign-in, a moved guest, a stale security stamp).

## Docs
- **The trusted-pipeline decision states what 0.18.1 defends and what it assumes**
  ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)): Levee.Web's session evidence is a
  stated boundary, and the passkey ceremony's state a stated assumption.
