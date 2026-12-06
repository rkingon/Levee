---
status: built
release: 0.8.0
from: a trial
---

# A web rendering a guest's page differently from a person's

Built: a person's and a guest's identity token carries `levee_caller`, so the web's cookie does, and
`User.LeveeCaller()` answers `Caller.Person`, `Caller.Guest` or null for no one. A page renders a guest's view from it
with no call to the platform; what the caller may do is still the platform's, from the access token.

**Why:** the web's cookie carried only `sub`, so a web wrote an operation answering "am I a guest?" and called it on every
page. Which kind of caller signed in is the provider's to say, and it already said it in the access token; the identity
token is the web's copy of who signed in.
