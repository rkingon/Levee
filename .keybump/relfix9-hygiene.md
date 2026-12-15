---
bump: patch
---

## Levee.Identity
- **A sign-out under a guest's provider cookie an earlier release wrote ends its sign-in and leaves the cookie:** the
  provider's Logout page and a matched `connect/endsession` delete the shared application cookie only for a person's, so
  a guest's sign-out answered after a person signed in on that browser no longer signs them out.

## Levee.Web
- **A refreshed token the session store doesn't take is kept until it does:** a web over a store of its own holds a
  rotated refresh token whose publication (or, after a sign-out, whose queueing for revoking) the store didn't answer,
  and its revoker writes it again on each pass, where it was given up after one read
  ([decision](docs/decisions/a-webs-session-kept-behind-a-credential.md)).
- **`SignInAsGuestAsync` checks the form's antiforgery proof before it reads the form:** a form the antiforgery middleware
  refused is answered `guest.key_missing` (400), never the exception ASP.NET throws when such a form is read.

## Docs
- **Sign-in, the web's session and the trial's notes drop the guest's link and a native guest's proof** where they still
  read as current; the 0.14 → 0.15 removal notices stay. Examples' Tool upgrade is proven on an installation its 0.14
  made, refused, settled and upgraded in place.
