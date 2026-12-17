---
bump: major
---

## Upgrading
- **Staff are made of a token Levee validated, never of claims:** the generated mapping makes `[SignedIn(Caller.Staff)]`
  and `[SignedIn(Caller.StaffDelegate)]` records only of the credential Levee.Identity's validation (or Development's
  `AddLeveeDevelopment()`) kept with the request, for the result one of Levee's entry points maps (`/ops`, `MapLeveeApi`,
  MCP, `MapLeveeConsent`). A Host whose own authentication scheme names `levee_caller=staff` now makes no one there,
  answered 401 naming why. A route of the app's own calling `LeveeSignIn.Principal` outside those entry points gets null
  for staff, and the route answers it as it answers no one: Levee answers nothing there. Fix: authenticate staff with
  Levee.Identity's tokens and map the caller where Levee maps it, `app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User))`
  or a route under `MapLeveeApi`; a web whose staff sign in by its cookie sends the access token its sign-in saved with
  each call to the Host (`await http.GetTokenAsync("access_token")` as the `Authorization` bearer, as `docs/sign-in.md`'s
  `ForwardAccessToken` does), never its own claims.
- **A Host that replaces the request's user replaces its caller:** `http.User = ...` after authentication drops what the
  token was validated as, so the user set is its own claims' caller, never staff nor a staff delegate. Fix: to keep the
  token's caller, set the request's result instead (`IAuthenticateResultFeature.AuthenticateResult`, a clone of it
  included), which sets its user with it.
- **A Development token is staff as 0.17 read it:** `levee_caller=staff` and `sub` once each (their claim names in any
  case), and no `levee_scope`, `levee_parent`, `levee_client`, `levee_access` or `levee_holder`; one naming any of those
  is no one, as it was.

## Levee
- **Staff and a staff delegate are the credential the request's authentication validated:** the Host's validation keeps,
  with the request and by the token it validated, what it took of a staff token (its subject and sign-in) or a staff
  connection's (its subject, client, words and connection), before any claims transformation of the Host's. A result
  names its credential by carrying that token (its properties keep it), whatever becomes of its principal: changed in
  place, copied, replaced by the Host's transformation, or the result cloned and set as the request's. Levee's entry points
  run the app's mapping on the result they map, and the generated mapping makes the record of that result's credential
  alone (`LeveeStaffCredential.Validated`, refused by hand by LEVEE020): a delegate keeps its words and never becomes staff.
  A user the Host sets since in the result's place, or a principal of another scheme mapped on the same request (a
  consent's session), is its own claims' caller. A policy's merge of several schemes' results is read of each scheme's
  own answer, never asked again of the authentication service, a scheme that forwards (Levee.Identity's, to OpenIddict's)
  followed: one that succeeded with a credential is that credential, and several that succeeded are no one, whatever
  identities each left. A request's credentials are its own while it runs: set on another request, or kept past it, they
  hold nothing; and work the app's mapping starts maps no one's credential once the mapping returns.
- **A stream holds the credential it opened with:** a staff delegate's stream asks its own credential again as it runs,
  and opens only with one; what the request's features say since changes nothing of it.

## Levee.Identity.Host
- **ASP.NET Core's own authentication service again:** the Host's sign-in no longer replaces `IAuthenticationService`, so
  its metrics are back and a Host may run a service of its own; the start check refusing one (`Replaced`) is gone.
- **An MCP tool a staff connection wasn't granted is 403 `insufficient_scope` of the words it was validated with,**
  whatever the Host's transformation added to its claims; and a call through a connection whose body the Host can't read
  whole for its tool (over 1 MiB, its length stated or found as it's read) is 413, never passed on unread.
