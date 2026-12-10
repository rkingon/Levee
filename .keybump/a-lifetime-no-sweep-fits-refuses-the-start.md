---
bump: major
---

## Upgrading
- **A Host declaring `o.SignIn.Guests` or `o.SignIn.SignsOut` with an `IdempotencyKeyLifetime` under 20 minutes refuses
  to start:** keep it at 20 minutes or more (24 hours by default).

## Levee.Identity
- **A guest's promotion or a confirmed sign-out's operation that fails is sent again by the provider's sweep while the
  dispatcher still answers it as its first:** the sweep, every ten minutes, takes it once it's had five to settle, each
  sweep every sign-out and promotion waiting, once (a send that fails waits for the next, and one past the window holds
  back none after it), and a lifetime too short for a sweep to come inside that window refuses the start rather than
  leave the app never told.
