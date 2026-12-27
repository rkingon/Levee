---
status: built
release: 0.17.2
from: a consumer
---

# The dev sign-in page's form reaches the web's callback

Partly superseded by [The dev sign-in page's form reaches a native app's redirect](the-dev-sign-in-page-reaches-a-native-apps-redirect.md): a web's callback is still reached as below, and a native app's redirect now too.

Built: the dev provider's page lets its form lead to the Host and, where the sign-in is a web's, to that web's callback on
this machine (`form-action 'self' http://localhost:5001`), the origin taken from the authorize request the challenge
returns to and kept only where its client is a web, the confidential client `WebClientAsync` registers, with that exact
callback. A sign-in that's no web's (a login added to an account, a third party's, whose loopback callback is answered on
any port), a callback that isn't this machine's, and every page that refuses keep `form-action 'self'`; the rest of the
page's policy is as it was ([Dev](../dev.md)).

**Why:** under `dotnet levee dev` the web runs on another port than the Host, and Chromium and WebKit hold every redirect
after a form's post to the page's `form-action`: the page's post went to the Host's callback, on through the authorization,
and the redirect to the web's callback was blocked, the browser left on the page. Firefox followed it, so the sign-in
worked there alone.

Not taken:
- **Any localhost origin** (`http://localhost:*`): the page would let its form lead anywhere on this machine, where the
  registered callback is the one place the sign-in goes.
- **No `form-action`:** the page posts only to itself, and the directive is what keeps a form injected into it from leading
  elsewhere.
