---
status: built
release: 0.12.2
from: a consumer
---

# A provider's error at a web's `/signin-oidc`

Built: a sign-in the provider refuses, or one that comes back without the state it left with, is a page of the web's that
says the sign-in didn't finish, links to start again from where it began (a guest's start started again as one, and until 0.15.0 removed it, a
guest's way back too), and shows the request's trace id, logged at Warning with the failure: 400 for a refusal (the provider's own answer,
a state or correlation that didn't hold), 502 for anything else, the provider out of reach, failing or answering what
can't be read ([Signing in](../web.md#signing-in)). An app that wants its own replaces `OnRemoteFailure` after `AddLeveeSignIn`.

**Why:** the callback's failure was an unhandled exception, a 500 with nothing for a person to do. The page is the web's
own and plain, since its layout is the app's, not Levee's to know; the status keeps a provider's outage among the 5xx an
operator watches.
