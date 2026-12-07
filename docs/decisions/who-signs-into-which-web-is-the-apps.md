---
status: built
release: next
from: a consumer
---

# An app `SignsIn` operation sent at authorize, given the web and the external login's claims (Admin only for staff, Console only for members)

Built as `o.SignIn.Decides(attempt => new <YourDecision>(...))`: the app's internal, unscoped read answering `SignInAs`
(`Person`, `Staff`, `Guest` or `Refused`), sent by Levee as the system with the subject, the client, how the provider's
sign-in was proved and the external login's scheme and claims. It's asked at `connect/authorize` and a device's approval,
and again for every token issued (the code's exchange, each refresh), so the decision is bound to the client and the sign-in
and rechecked as the session goes on: a refusal or another kind ends the session for good, and a decision that can't answer
refuses nothing for good. Guests are asked too, admitted only as guests. Named `Decides`, since `SignsIn` is already the
operation flag for an app's own credential check (LEVEE045).

**Why:** which web a person may use, as what, is a per-app choice behind a hook, and the provider is the one place every
token passes. Asked at authorize alone, the evidence (the external login's claims, cleared before authorize) and the
decision would be lost by the code's exchange and the refresh, which rebuilt a person from the account.
