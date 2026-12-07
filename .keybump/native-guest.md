---
bump: patch
---

## Levee.Identity
- **A native app's client, `LeveeIdentitySetup.NativeClientAsync(owner, id, displayName, redirect, guests, ct)`:** a public client signing a person in through the system browser by the authorization code flow with PKCE, sent back to a claimed `https` link or a private-use scheme the app owns (RFC 8252); any other redirect is refused as it's registered ([guide](docs/sign-in.md#a-native-app)).
- **A native app's guest:** with `guests: true` and `Guests(...)` declared, the app starts the same guest a web does at the token endpoint, no browser (`grant_type=urn:levee:params:oauth:grant-type:guest`), and carries it into its sign-in with a proof it mints by the guest's token (`POST connect/guest/proof`: once, five minutes, its client and session) and opens after the `#` of `/Identity/Account/GuestHandoff`, where the sign-in promotes or merges it as a web's guest is ([decision](docs/decisions/a-guest-in-a-native-app.md)).
- **`IGuestAttestation` and `GuestsPerDevicePerHour`:** a guest grant is counted per client address, or, where the app's attestation vouches for a device, per device (its key kept as a keyed HMAC); refused starts none, and past either count the grant answers 429.
- **A web's guest (`levee_guest`) is a confidential client's alone:** a public client asking it at the authorization endpoint is sent to sign in, never started as a guest.

## Docs
- **[Sign-in](docs/sign-in.md#a-native-app): a native app**, its client, its guest, the proof that carries it into the sign-in, and the attestation hook.
