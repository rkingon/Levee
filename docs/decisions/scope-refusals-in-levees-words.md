---
status: held
release: 0.12.1
from: a trial
---

# A `scope=` the client wasn't issued, refused in Levee's words

Held: a registered client's token asked for a word it wasn't issued, or one no operation declares, is refused by
OpenIddict's own checks (`invalid_request` ID2051, `invalid_scope` ID2052), naming neither the word nor the client's, its
`error_uri` OpenIddict's page, as [sign-in#registered-clients](../sign-in.md#registered-clients) says.

**Why:** OpenIddict's own refusals keep their pages ([Levee's own refusals](levees-own-token-refusals-carry-no-openiddict-page.md)),
and they refuse exactly what should be refused. Answering these in Levee's words means validating `scope=` before
OpenIddict does, a second check of the same words that could drift from the one that holds.
