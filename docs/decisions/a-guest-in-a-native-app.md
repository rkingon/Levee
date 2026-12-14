---
status: built
release: 0.9.1
from: a consumer
---

# A native app whose person builds something before signing in, and keeps it once they do

Built: `LeveeIdentitySetup.NativeClientAsync(owner, id, displayName, redirect, guests, ct)`, a public client signing in
through the system browser by the authorization code flow with PKCE, sent back to an address the app owns (RFC 8252). With
`guests: true`, the app starts the same guest a web does at the token endpoint, no browser
(`urn:levee:params:oauth:grant-type:guest`), and keeps its rotating refresh token in the platform's secure store. To sign
in, it mints a proof with the guest's token (`connect/guest/proof`: once, five minutes, its client and session) and opens
`/Identity/Account/GuestHandoff` with the proof after the `#`; the browser becomes that guest for the sign-in alone, and the
sign-in pages promote or merge it as they do a web's guest. Grants are counted per client address
(`GuestsPerAddressPerHour`), or per device an app's `IGuestAttestation` vouches for (`GuestsPerDevicePerHour`). Since
0.15.0 the handoff is gone (`connect/guest/proof`, `GuestHandoff`): a native app's guest stays its guest, and the person
signs in through the system browser as themselves ([a guest moved only by its web's
sign-in](a-guest-moved-only-by-its-webs-sign-in.md)).

**Why:** a guest started only from a web route held by a browser's cookie, so a native app could sign a person in but not
keep what they built first, and each app would invent a draft store and a merge. A native app is a guest's other holder;
the proof carries it to the browser the way the guest's link does, and the promotion stays the one the web's guest has.
Attestation is a per-app choice of vendor, so it's a hook, and what Levee holds is the count.
