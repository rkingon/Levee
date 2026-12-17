---
bump: major
---

## Upgrading
- **Staff are made of a token Levee validated, never of claims:** the generated mapping makes `[SignedIn(Caller.Staff)]`
  and `[SignedIn(Caller.StaffDelegate)]` records only of the credential Levee.Identity's validation (or Development's
  `AddLeveeDevelopment()`) kept with the request, for the result one of Levee's entry points maps (`/ops`, `MapLeveeApi`,
  MCP, `MapLeveeConsent`). A Host whose own authentication scheme names `levee_caller=staff`, or a route of its own calling
  `LeveeSignIn.Principal` outside those entry points, now makes no one, answered 401 naming why. Fix: authenticate staff
  with Levee.Identity's tokens, and map the caller where Levee maps it:
  `app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User))`, a route of the app's own under `MapLeveeApi`.

## Levee
- **Staff and a staff delegate are the credential the request's authentication validated:** the Host's validation keeps,
  with the request and under the scheme that validated it, what it took of a staff token (its subject and sign-in) or a
  staff connection's (its subject, client, words and connection), before any claims transformation of the Host's. Levee's
  entry points run the app's mapping on the result they map, and the generated mapping makes the record of that result's
  credential alone (`LeveeStaffCredential.Validated`, refused by hand by LEVEE020): whatever the transformation made of its
  claims, changed in place, copied, replaced or cloned whole after authentication, a delegate keeps its words and never
  becomes staff. A principal of another scheme mapped on the same request (a consent's session) is its own claims'
  caller; a policy's merge of several schemes' results that succeeded is no one, whatever identities each left; and
  nothing one request validated is read by another, so a principal the Host keeps across requests carries no authority.
- **A stream holds the credential it opened with:** a staff delegate's stream asks its own credential again as it runs,
  and opens only with one; what the request's features say since changes nothing of it.

## Levee.Identity.Host
- **ASP.NET Core's own authentication service again:** the Host's sign-in no longer replaces `IAuthenticationService`, so
  its metrics are back and a Host may run a service of its own; the start check refusing one (`Replaced`) is gone.
- **An MCP tool a staff connection wasn't granted is 403 `insufficient_scope` of the words it was validated with,**
  whatever the Host's transformation added to its claims.
