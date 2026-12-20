---
status: built
release: 0.20.0
from: the maintainer
---

# Authenticator-app codes (TOTP) as a second factor

Built: a password's second factor may name an Identity token provider,
`o.SignIn.Passwords(secondFactor: true).SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider)` (Identity's own
authenticator, which Levee registers) or one of the app's mapped under its own name. An account that has enabled two-factor
and that the provider makes a code for is asked for that code after its password, and only for it; one that hasn't is sent
the declared code, and with none declared its password doesn't sign it in. Levee checks it with
`UserManager.VerifyTwoFactorTokenAsync` through the challenge a sent code's flow has (bound to the account and the stamp the
password proved, five tries, the account's lockout, spent once while the account still holds that stamp) and completes it
as `pwd+otp`. A password counts as a way in, where a login or passkey is removed, only with that provider enabled (or an
address a code can reach). Setting one up (the shared key, its QR code, recovery) stays the app's own page in the Host,
over Identity's store ([sign-in](../sign-in.md#an-authenticator-app-as-the-second-factor)).

**Why:** declining authenticator apps as Levee's feature was right, but the escape this record named couldn't be built:
the only way to finish a Levee sign-in is its own, so a page of the app's over Identity's provider lost the sign-in's
session, its proof for `prompt=login` and `max_age`, and the staff pages. Naming the provider is the seam: Identity's
provider and the app's enrollment page do the rest, and passkeys and declared codes stay the ways Levee offers first.

**Stated limits:** it's the password's second factor: a declared code is still a sign-in of its own (`otp`), which the
app's decision can refuse. Identity's authenticator keeps no record of a code once used, so within its window a code seen with the
password completes another challenge, as in Identity's own pages. Levee redeems no recovery code; an app wanting them maps
a provider of its own that also takes Identity's. A Host before this release can't check the flow: declare
`SecondFactorBy` once every replica runs it.
