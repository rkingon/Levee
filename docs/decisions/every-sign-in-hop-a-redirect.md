---
status: built
release: 0.13.0
from: a consumer
---

# Every hop of a web's sign-in a redirect, never the provider's self-posting page

Built: `AddLeveeSignIn` asks for the code flow's own response mode, the query: the provider answers with a redirect back to
`/signin-oidc?code=…&state=…&iss=…`, which the browser follows, never OpenIddict's bare page that posts itself. The code is
single use and bound to the challenge by PKCE. A provider that still posts its answer is read the same, and a sign-in that
doesn't finish is the same failure page. In Development the correlation and nonce cookies are `SameSite=Lax` and secure as
the request is, since a browser keeps no `Secure` cookie from `http://localhost` and the answer is a top-level navigation
between two ports of one host; elsewhere they're ASP.NET's (`SameSite=None; Secure`). Levee's tests sign in through Chromium,
Firefox and WebKit, over http in Development and across two https sites.

**Why:** ASP.NET's default `form_post` showed every visitor an unstyled page of the provider's between two redirects, for
nothing the query doesn't carry.
