---
bump: patch
---

## Upgrading
- **A caller is made of what Levee's own scheme validated, whatever the Host's pipeline does after it:** `/ops`,
  `MapLeveeApi`, streams, MCP and its resource gate, and a Host's `MapLeveeConsent` hand the app's mapping a view of the
  request whose user is the validated token's (or the consent session's) claims alone, and hold what the mapping makes to
  that credential: its subject, and a key's scope, words and holder, a delegate's client, a parent client's parent.
  Nothing to change for a Host that maps as the scaffold and the docs do. A Host that does any of these sees 401 where
  0.18.0 mapped a caller, each fixed where it's written:
  - an `IClaimsTransformation` that renames or rewrites a Levee token's caller, expecting the mapping to read it: keep the
    transformation for the app's own reads (it still shapes `http.User`); the caller is the token's;
  - middleware that sets `http.User`, or puts a result it copied or built in the request's place, after Levee's scheme
    authenticated: authenticate by a scheme instead, and let the endpoint's policy name it;
  - a policy naming a Levee scheme beside another that also succeeds on the same request: name one scheme where a Levee
    token is meant;
  - a mapping that makes a record wider than its credential (an API key or a delegate mapped to a plain member): make the
    record the credential's kind, its `[SignedIn]` shape;
  - its own `IAuthenticationService` or `IPolicyEvaluator` registered after Levee's: the start now refuses; register it
    above `AddLeveeHost(...)` (and above `AddLeveeDevelopment()` / `AddLeveeApiKeys()`), where Levee wraps it. A policy's
    choice among several schemes is read only from ASP.NET Core's own `PolicyEvaluator`: under an evaluator of the app's
    (a decorator around it included), an endpoint whose policy names a Levee scheme maps no one; leave policy evaluation to
    ASP.NET Core's and put what the decorator did in middleware or a requirement;
  - MCP over the legacy SSE transport, or with `PerSessionExecutionContext`: each call is answered no one; use the
    streamable HTTP transport with its default per-request execution context.
  A refused Levee credential in an endpoint's authentication now refuses the request even where another scheme succeeded.
  Conversely, an endpoint whose policy names only the app's own scheme (an app JWT beside Levee.Identity) maps by that
  scheme even where Levee's default scheme refused the same bearer token, whether or not the app's handler saves it;
  0.18.0 answered that request 401.
  No schema or wire change. While 0.18.0 and 0.18.1 Hosts serve side by side, a provider page (sign-in, consent, account,
  staff pages) rendered by one and posted to the other is refused as an expired form and asks again: 0.18.1 binds those
  forms to the sign-in that rendered them.

## Levee
- **A mapping is held to the credential it maps:** under a token Levee validated, the generated mapping makes no one of a
  user other than the one it was handed, and any mapping's record must be within the credential's kind and limits.

## Levee.AspNetCore
- **An entry point maps the authentication its endpoint actually used:** the default authentication or the endpoint's
  own policy as ASP.NET Core's evaluator ran it, observed as it ran; a result copied, built, renamed or merged with
  another success, or a user set in its place, maps no one, never the claims it carries.
- **A Development token's member fields are its own claims as the form gave them**, whatever a transformation makes of
  them; staff only in 0.17's shape, as before.

## Levee.Identity.Host
- **The provider's pages, a consent's session, an external sign-in's callback and a sign-out read what the browser
  presented**, its cookie's account, properties and freshness taken together before the Host's transformation; Password,
  Passkeys and Logins read their freshness from that same ticket; the external callbacks read the provider's ticket as
  Identity's external cookie answered it; a sign-out reads the `id_token_hint` as the provider accepted it.
- **The provider's forms are bound to the sign-in they were rendered for:** one posted after the browser signed in as
  someone else is refused.
- **A member delegate's stream ends once its consent is revoked**, as a staff connection's does.
- **The resource gate reads what dispatch maps**, and a call buffered before it is still held to its 1 MiB (413).

## Levee.Mcp
- **Each message maps the HTTP request it came on:** a refused or unattributable credential is no one for listing and
  calling alike; one whose request is gone (per-session execution, legacy SSE) is no one, never anonymous.

## Docs
- **What Levee defends against** (security) and the decision
  [Every decision of Levee's reads what its own schemes answered](docs/decisions/levee-reads-what-its-own-schemes-answered.md),
  which supersedes 0.18.0's trusted-pipeline boundary.
