---
status: built
release: 0.26.0
from: a consumer
supersedes: the-dev-sign-in-page-reaches-the-webs-callback
---

# The dev sign-in page's form reaches a native app's redirect

Built: the dev provider's page lets its form lead, beside the Host, to where the authorize request it returns to sends the
browser, where that request's client registered its redirect exactly as written: a web's callback on this machine
(`WebClientAsync`'s confidential client, as before), or a native app's own address (`NativeClientAsync`'s public client):
its private-use scheme (`form-action 'self' com.example.app:`) or its claimed https link's origin. A third party's client,
whatever its redirect, and every page that refuses keep `form-action 'self'` ([Dev](../dev.md#sign-in)).

**Why:** a native app's sign-in under `dotnet levee dev` ended on the page: the page's post went to the Host's callback,
on through the authorization, and Chromium and WebKit held the last redirect, to the app's scheme, to the page's
`form-action`, so the system browser never handed the code back. A first-time developer met a dead end with no
explanation; arming the sign-in (`dotnet levee dev signin --client`) skipped the page and was the only way through.

Checked here: the policy each kind of client is given, the chain a returning person's sign-in follows to the app's redirect,
hop by hop, and desktop Chrome on the same chain: without the scheme its last hop is aborted, with it Chrome goes on to
launch the app's scheme. Not checked here: the handoff in `ASWebAuthenticationSession` and in a Custom Tab, which only a
device or a simulator shows; the consumer that asked is the trial.

Not taken:
- **A same-origin hop after the post** (a page that sends the browser on, so no form is in the chain): it would end the
  tap a phone's browser asks of a redirect to an app, and a Custom Tab may then not hand the code back.
- **A third party's redirect:** its client is its own to register, so its address is no destination the Tool chose.
