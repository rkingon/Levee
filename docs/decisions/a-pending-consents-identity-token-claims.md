---
status: open
release: 0.21.0
from: a trial
---

# A pending consent's identity token claims (`sub`, `email`, `email_verified`)

Open: `PendingConsent` names its row, the generation it becomes and the scopes the vendor granted, never what the token
answer's OpenID Connect identity token claims. Asked for: its `sub`, `email` and `email_verified` on the pending consent,
the token validated (its issuer and audience checked) before the app reads them, so who consented is known without a send.

**Why:** not in 0.21, because a claim is worth reading only once the identity token is validated, which means its signature
checked against the vendor's published keys (discovery, a key set fetched and cached, rotated keys, a key it doesn't know
yet) and its issuer, audience, expiry and nonce held to the consent's own: a feature of its own, with its own failures to
name, not a field on the pending consent. Meanwhile the vendor's own reads cover the need: each action marked
`ReadsWhoConsented = true` (its user info for `sub` and a verified address, its mailbox's profile) is sent once under the
pending consent, before the app decides ([A consent the app confirms](../connections.md#a-consent-the-app-confirms),
[its decision](a-consent-confirmed-by-the-app.md)).
