---
status: built
release: 0.8.0
from: the maintainer
---

# Passkeys as a sign-in method, with pages of their own

Built: `Passkeys()` gives the sign-in page a passkey first, a Register page that makes an account with one (its address
confirmed by a code first, where a code is declared), and a Passkeys page to add and remove them, never an account's last
way in. Identity verifies each ceremony (`PerformPasskeyAttestationAsync`, `PerformPasskeyAssertionAsync`) and keeps the
passkey and its signature count; the page's script runs WebAuthn in the browser and posts the credential with the form's
antiforgery token. Every page is overridable by one at the same path in the Host.

**Why:** Identity 10 keeps and verifies passkeys, and its default UI has no page for them, so an app wrote its own ceremony
pages (the Blazor template's, ported) or went without.
