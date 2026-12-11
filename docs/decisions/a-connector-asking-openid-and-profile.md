---
status: built
release: 0.12.2
from: a consumer
---

# A connector asking `openid` and `profile`, as ChatGPT's does

Built: a third-party client may ask OpenID Connect's `openid` and `profile` beside the words it wants, or instead of them.
They're never access words: a request naming only those (and `offline_access`) asks for what one naming none does, the
resource's every word, shown on the consent page as ever. `openid` granted issues an ID token naming the member by `sub`
alone, with when they signed in (`auth_time`) and, as its `sid`, the consent, never the browser's sign-in, so as a
sign-out's hint it signs no browser out unasked, a provider of 0.12.1 beside it during a deploy included; `profile` adds
nothing. A client already kept (a registration, a metadata document's cached row) asks for them as
it is, with no registering again. A refresh that names its scope is still issued the words it names, and refused when it
names none of them ([Third-party clients](../sign-in.md#third-party-clients)).

**Why:** the connector asked for `openid profile` and was refused before its member saw a page, so it couldn't connect
at all. Neither scope says what the client may do, so neither changes what the member is asked; an ID token is what a
client asking `openid` reads, and one that names no more than who signed in tells it nothing the app holds of them.
A refresh naming no word stays refused because OpenIddict narrows the access token's `scope` to what a refresh names, and a
token carrying words its own `scope` doesn't list would say less than it does.
