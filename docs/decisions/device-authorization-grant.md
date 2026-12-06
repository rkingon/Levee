---
status: built
release: 0.8.0
from: apps
---

# Signing a person in on a CLI or a TV

Built: the device authorization grant, OpenIddict's: `connect/device`, and `/Identity/Account/Device`, where a person
signed in however the app signs people in allows or denies the device by the code it shows. The device is a public
client the Tool registers (`DeviceClientAsync`), its token the person's, with what it asked for, kept going by refresh
tokens each revocable; their memberships decide the rest. The page is on the sign-in pages' layout, restyled as any of
them, and counts a person's guesses before the provider reads the code. The device's side is `Levee.Client`'s
`LeveeDeviceSignIn`: it asks for `offline_access`, polls as RFC 8628 paces it, and answers the person's tokens.

**Why:** a device with no browser, or no keyboard, can't run the authorization code flow, and every app that ships a CLI
wrote a pairing scheme of its own: a code in a table, a page that wrote a token. The grant is standard and OpenIddict
implements it; what's Levee's is the page, which signs in through whatever the app declared rather than a sign-in of its
own, and the token, the same person's token every other flow issues.
