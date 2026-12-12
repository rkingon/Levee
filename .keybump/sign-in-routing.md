---
bump: minor
---

## Upgrading
- **A confirmed phone number held in another form than a code's** (`+` and its digits) no longer counts as a way in when
  a passkey or login is removed, since a code to it can't find its account: an existing account whose only other way
  in is such a number can no longer remove its last passkey or login.

## Levee.Identity
- **An address routed to its sign-in method:** `o.SignIn.RoutesAddresses(address => new <YourRouteAddress>(address))`
  names the app's internal read (unscoped or platform, never `[Cached]`) answering the external scheme an address signs
  in by, or null for none. It's asked wherever a code would be issued (the Code page's send, registering, a password's
  second factor) and again where one is redeemed: only none issues or honors a code; a scheme sends the person to its
  provider, so stock Login routes a tenant's address and keeps every declared method for any other; a read that fails,
  or a scheme not offered now, issues none. A routed address counts as no way in when a passkey or login is removed.
  The Host doesn't start with a route beside no code or no external login.

## Docs
- **[An address routed to its provider](docs/sign-in.md#an-address-routed-to-its-provider):** the read, what each answer
  does, and why it routes by a verified domain.
