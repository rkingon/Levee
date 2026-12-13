---
status: built
release: 0.14.0
from: a trial
---

# External schemes an app supplies as it runs, and whom each vouches for

Built: `o.SignIn.ExternalLogins(name => ..., answer => ...)` names the app's internal
read of one scheme by name (the tenants' providers in its own table), which Levee sends as the system wherever it needs
that scheme: a sign-in's challenge and callback, linking a login, the check that an account keeps a way in, on any
replica and after a restart, never at start. The Host makes an OpenID Connect `ExternalScheme` from its answer, its
callback `/signin-external/<name>`. The start counts the source as a scheme offered even while it offers none. The Login
and Logins pages list the schemes registered at start beside the names a second read lists, each read again, and no
other; one unlisted is reached by its name. A scheme's name is one provider's for good, as [a vouched
email's](a-providers-vouched-email-matches-an-invitation.md) is: an account is found by its login's scheme and the
provider's subject, so a provider replaced, or one deleted and added again, takes a new name. Levee holds the dangerous
half: a supplied name's first login binds it to the issuer answered, for good, and a name answered by another issuer, or
a token naming another, signs no one in and counts as no way in
([External logins the app supplies](../sign-in.md#external-logins-the-app-supplies)).

Vouching stays opt-in and stays what it is: `EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)` is one
trust for every scheme the source supplies, judged each time a verified address is read, from the login's own scheme, the
provider's last answer kept on its row and the app's trust as it is then. The first reads the address the answer says;
the second makes the app's read, sent as the system, answering whether that scheme vouches for it now, so "this provider
vouches for addresses at the domains its tenant has verified" is one read, not one per scheme. A scheme with no tenant, a
read that fails, an address outside its tenant's domains, or a name no longer resolving to the provider its login was
made with vouches for nothing. A vouched address is `Vouched`, never `Confirmed`: it finds no account, earns no code and
links no login. Refusing the sign-in itself, for an answer outside a tenant's domains, is the app's admission (`Decides`,
so the person reaches no client), and a refusal of the provider's answer as its token is validated is a page, not an
error
([An invitation's first sign-in](../sign-in.md#an-invitations-first-sign-in)).

A confidential scheme's client secret (`ExternalScheme { Confidential = true }`) is sealed on the provider's own row, its
key the id the scheme's name carries ([the tenant's own row](a-tenant-configures-its-own-sign-on.md), or one every scope
shares), in a `[Credential]` record beside the issuer it was entered for, where the Composition's
`AddLeveeSchemeSecrets<TRoot, TCredential>(...)` says. Levee.Identity reads it as the code is redeemed, in the scope the
scheme's read ran in, and adds it to that one token request, sent to the token endpoint of the scheme's own issuer's
discovery: a secret entered for another issuer, copied from another row or out of the read's scope sends nothing, and the
app's `ICredentialOpenings` is told of each opening. It's never in an operation's answer, and no opener of a sealed value
comes with it. Every supplied provider's discovery, keys and tokens hold to [the destinations a tenant may
name](no-private-destination-for-a-tenants-endpoint.md): https alone, each connection's addresses judged, no proxy, cookie or
redirect, whatever the app configures for every OpenID Connect handler; this machine only with `ReachesLocalhost(true)`,
at the scheme's own authority, refused at start outside Development ([Its client secret](../sign-in.md#its-client-secret)).

What a tenant's single sign-on is, as a feature, isn't decided here: this is the seam a module of the app's own
builds it on ([a module of the app's own](a-module-of-the-apps-own.md)).

**Why:** a trial building a tenant's single sign-on as a module registered each scheme at runtime through ASP.NET's
scheme provider, which Levee already reads per request, and paid for the rest by hand. `ExternalLogins()` with no
scheme is refused at start, so the app registered a placeholder. A replica that hadn't seen a scheme needed a
middleware registering it lazily on its callback. Login listed every tenant's provider to everyone. `EmailVouchedBy` is
fixed per scheme at start and given only the provider's claims, so the trial checked domains in the handler's own
events, refusing an out-of-domain answer with a 500, where invitations, staff grants and `IVerifiedAddresses` never see
it. And with no handoff for a secret (a read answers none, LEVEE116), the trial chose to keep it at rest in the clear.
