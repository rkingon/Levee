---
status: built
release: 0.12.1
from: a trial
---

# Levee's own refusals at the token and authorization endpoints, without OpenIddict's `error_uri`

Built: a refusal Levee.Identity makes (a client asking for an access word it wasn't registered for that OpenIddict's own
checks let through, `openid` say, a refresh after its sign-in ended, an account the app's decision doesn't admit) carries
its OAuth `error` and `error_description` and no `error_uri`. OpenIddict's own refusals keep theirs, a word the client
isn't permitted (ID2051) or no operation declares (ID2052) among them ([held](scope-refusals-in-levees-words.md)).

**Why:** OpenIddict gives any challenge without a URI its endpoint's generic page (ID2024 at the token endpoint, ID2015 at
authorization), so unrelated refusals pointed at one page about neither. The description is Levee's, and there's no
page of one refusal to point at.
