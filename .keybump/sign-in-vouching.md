---
bump: minor
---

## Levee.Identity
- **A tenant's provider vouches as its tenant does:** `o.SignIn.EmailVouchedBy((scheme, login) => ..., (scheme, address) => new <YourTrust>(...))`
  is one trust for every scheme the app supplies. The first reads the address the provider's last answer says; the second
  makes the app's internal read (a read, never `[Cached]`, of no one's scope or in the scope its scheme says), sent as the
  system each time a verified address is read, answering whether that scheme vouches for it now. What it vouches for is
  `Vouched`, matched by invitations and staff grants and nothing else; a scheme with no tenant, a failed read, an address
  outside its tenant's domains or a name no longer resolving to its login's provider vouches for nothing. Declared with
  no source, or with a read sign-in can't send, the Host refuses to start, with the fix.
- **A refusal in a supplied provider's handler events lands on the sign-in's own page:** an app's `context.Fail` (an
  `OnTokenValidated` of every OpenID Connect handler) shows that the sign-in didn't finish, as Levee's own refusals do,
  where it went back to Login.
- **A write at a parent's level reading its caller's addresses** where a supplied scheme's login would be judged is
  refused with the fix (it can't send the read that judges it), never answered without the address.

## Docs
- **[An invitation's first sign-in](docs/sign-in.md#an-invitations-first-sign-in):** a tenant's provider vouching for its
  tenant's domains, and refusing an out-of-domain answer as the app's admission.
