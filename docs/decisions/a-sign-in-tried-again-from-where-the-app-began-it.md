---
status: built
release: 0.13.0
from: a consumer
---

# A sign-in that didn't finish, tried again from where the app began it

Built: after a sign-in that didn't finish at `/signin-oidc`, **Try again** opens the page the app began it from: the
page a GET asked for a sign-in from, else the page of the web's whose form sent the challenge (its `Referer`, same scheme,
host and port), since only a GET is what a link makes again. Following it runs that page's GET again, so a GET that
consumes something once runs again too. Levee's own `/_levee/sign-in`, a guest's start (from Levee's route or an app's)
and the sign-in a session's end starts are made again as they were, since a session's page would answer the person
signed out; a start that can't be told (no `Referer`, another origin's) is a sign-in to where it was going, as before
([Signing in](../web.md#signing-in)).

**Why:** an app's start carries what it asked on the way (the terms and privacy a person agreed to, a draft to save) in
its challenge, and the page's link started a bare sign-in, so a person refused once and trying again through it signed in
without them. The app's own page asks for them again, whatever the app keeps; Levee doesn't replay a challenge's
properties, which would carry what a person agreed to past a page they no longer saw.
