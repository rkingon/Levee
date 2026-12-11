---
status: built
release: next
from: a consumer
---

# A sign-in that didn't finish, tried again from where the app began it

Built: the page a sign-in that didn't finish at `/signin-oidc` shows links back to the page the app began it from, where
the app began it itself: the page that asked for a sign-in, or the page of the web's whose form posted the challenge (its
`Referer`, same scheme and host, since a post isn't replayed by a link). Levee's own `/_levee/sign-in` and a guest's start
are made again as they were, and a start that can't be told (no `Referer`, another site's) is a sign-in to where it was
going, as before ([Signing in](../web.md#signing-in)).

**Why:** an app's start carries what it asked on the way (the terms and privacy a person agreed to, a draft to save) in
its challenge, and the page's link started a bare sign-in, so a person refused once and trying again through it signed in
without them. The app's own page asks for them again, whatever the app keeps; Levee doesn't replay a challenge's
properties, which would carry what a person agreed to past a page they no longer saw.
