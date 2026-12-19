---
bump: patch
---

## Upgrading
- **Sign-in's challenge table holds its lifecycle:** the 0.19.1 Tool's `LeveeIdentitySetup.MigrateAsync`, run as every
  deploy runs it, adds check constraints to `identity.levee_sign_in_challenges` (verified only with a code and a
  verification lifetime, redeemed only once verified). Every row a 0.19.0 Host writes holds them, so 0.19.0 Hosts keep
  running beside 0.19.1 ones on the upgraded database.

## Levee.Identity.Host
- **A Basic header `connect/challenge` can't read says so:** answered `invalid_request` with a description of its own,
  never that the credentials were sent twice ([First-party sign-in](docs/sign-in.md#first-party-sign-in-server-to-server)).
- **`connect/guest/end` and a web session's write read only an identity token:** a token of another type the provider signed
  for the web ends no session.
- **A sign-out recorded with a web session's write is written once:** the app's `SignsOut` is told after the commit without
  the write being repeated.
- **One live code per address and purpose, whatever a replica's clock reads:** a code is stamped after the address's last
  one for the purpose, in its turn, so of the codes issued once every Host runs 0.19.1, the last is the one live, never
  two; and the hour's caps count as of that turn, not from before a wait for it
  ([One-time codes](docs/sign-in.md#one-time-codes)).
- **A visitor is counted by one address everywhere:** the Code, Register and second-factor pages, the device code's tries
  and client registration count an IPv4 address mapped into IPv6 as the IPv4 one, as a first-party send and a guest do.
- **A first-party challenge's verification or a code's redemption left unset proves nothing:** neither outcome's default
  is a success.
