---
status: built
release: 0.10.0
from: a consumer
---

# The session id (`sid`) on the person record

Built: a person's, staff's and guest's token carries `sid` (OpenID Connect's), the provider's sign-in it came from: a new
one each time anyone signs in, the same across the session's refreshes, shared by the webs one sign-in reaches; a device's
approval is a session of its own. Their record takes it as a positional `string SessionId` beside the others and is then
made only from a token carrying one; a one-argument record is made as before. A session from before Levee kept it takes its
authorization's id at its first refresh. Signing out at once with an identity token's hint also holds its `sid` to this
browser's sign-in.

**Why:** the provider already told one sign-in from another (each cookie's own id); the token didn't say which, so an
app that kept anything per session (what's open, an audit of a session's work) had nothing to key it on.

A native app's guest grant is a sign-in of its own: a new `sid` for each grant, kept across its refreshes. A delegate's
token carries none, and a `[SignedIn(Caller.Delegate)]` record taking `SessionId` is refused (LEVEE044): its session is
the member's consent, which outlives the browser's sign-in it was given in and ends only when it's revoked.
