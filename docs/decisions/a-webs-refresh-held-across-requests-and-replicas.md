---
status: built
release: 0.8.0
from: a trial
---

# A page's requests at a token's refresh: one is sent to the platform as no one

Built: a web's session refreshes once however many requests ask at once. Requests presenting the same refresh token share
one call to the provider, and its answer for thirty seconds after (never past where its token is near its expiry), so a
request sent with the cookie from before the refresh gets the same tokens. A replica that redeemed the same refresh token
at the same instant is refused once, and asks once more a moment later (100 to 300 ms), which Levee.Identity honors: a
refresh token is honored again for thirty seconds after its first use, and later is a replay that revokes its session. A
refresh refused twice ends the session, and the request is answered as signed out before anything of the app's runs (a
page sent to sign in again, htmx told to reload, anything else 401), never sent on as no one. A token is refreshed in the
last quarter of its lifetime, at most its last minute, or past `Recheck`.

**Why:** each request refreshed on its own, so two fragments of one page redeemed one refresh token; the provider refused
the second, which ended the session for that request alone and sent its platform call with no bearer, as no one. A
one-minute token was always within the minute "near its expiry" meant, so every request refreshed. Sharing the refresh
holds within a replica; across replicas the provider's own reuse leeway, reached by one more ask, holds without sticky
sessions or a store the web keeps.
