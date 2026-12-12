---
status: open
release: next
from: a trial
---

# External schemes an app supplies as it runs, and whom each vouches for

Open, slotted into [0.14.0](../roadmap.md#0140): `ExternalLogins()` takes its schemes from a source the app supplies
(the tenants' providers in its own table), not only those registered at start. Levee asks the source for a scheme by
name when a sign-in or its callback needs one, on any replica and after a restart, and lists on the Login page only
what the source offers. The start refuses a source it can't reach, never a source with no scheme yet. A scheme's
vouching is judged by the app's delegate, given the scheme's name and able to send a read, so "this provider vouches
for addresses at the domains its tenant verified" is one delegate rather than one per scheme. A scheme's client secret
comes from a sealed value the Host opens into the handler's options, never a read answering it in the clear.

What a tenant's single sign-on is, as a feature, isn't decided here: this is the seam a module of the app's own
builds it on ([a module of the app's own](a-module-of-the-apps-own.md)).

**Why:** a trial building a tenant's single sign-on as a module registered each scheme at runtime through ASP.NET's
scheme provider, which Levee already reads per request, and paid for the rest by hand. `ExternalLogins()` with no
scheme is refused at start, so the app registered a placeholder. Every replica that never saw a scheme needed a
middleware registering it lazily on its callback. Login listed every tenant's provider to everyone.
`EmailVouchedBy` is fixed per scheme at start and given only the provider's claims, so the vouch moved into the
handler's own events, where invitations and `IVerifiedAddresses` never see it. And a `[Secret]` can't be answered by an
internal read (LEVEE116), so the secret sat at rest in the clear.
