---
status: built
release: 0.8.0
from: a trial
---

# A page's requests at a token's refresh: one is sent to the platform as no one

Built: a web's session refreshes once however many requests ask at once. Requests on a replica refreshing the same
generation of the session share one call to the provider, and the refresh is published to the web's session store, which
every request after reads, with the cookie it already had. Across replicas, Levee.Identity answers a refresh token
presented again for the same session alike, in the session's turn, so two replicas at the same instant keep one session;
another provider's refresh is claimed in the store by one replica at a time ([a web's session kept behind a
credential](a-webs-session-kept-behind-a-credential.md)). A refused refresh ends the session, and the request is answered as signed out before anything of the app's runs (a
page sent to sign in again, htmx told to reload, anything else 401), never sent on as no one. A token is refreshed in the
last quarter of its lifetime, at most its last minute, or past `Recheck`.

**Why:** each request refreshed on its own, so two fragments of one page redeemed one refresh token; the provider refused
the second, which ended the session for that request alone and sent its platform call with no bearer, as no one. A
one-minute token was always within the minute "near its expiry" meant, so every request refreshed. Sharing the refresh
holds within a replica; across replicas the provider's own reuse leeway, reached by one more ask, holds without sticky
sessions; since 0.15 the store every replica reads holds across them.
