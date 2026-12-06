---
status: held
release: 0.8.0
from: the maintainer
---

# Authenticator-app codes (TOTP) as a second factor

Held: Levee composes no authenticator-app enrollment or its recovery codes. A password's second factor is a code the app's
declared method sends (`Passwords(secondFactor: true)` with `EmailCodes` or `SmsCodes`), and a passkey is a second factor
and a phishing-resistant first one at once. An app that needs authenticator apps writes its pages over Identity's own
authenticator token provider, in the Host.

**Why:** Identity's authenticator pages came with its default UI, password-first throughout; passkeys and declared codes
cover what they did with less to enroll and recover, and a second enrollment path per account is a second way to lose one.
