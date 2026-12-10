---
bump: minor
---

## Upgrading
- **The Tool's `LeveeIdentitySetup.MigrateAsync` adds `identity.levee_ended_sessions`**, then `LeveeIdentitySetup.Grants`
  gives it to the identity role, as every deploy runs them.
- **A sign-in ends for every client from when the provider and every Host run 0.12.0:** a revocation or sign-out a
  0.11.0 provider handles during the rolling deploy records no ended `sid`, then or later, so the sign-in's other clients
  go on; a 0.11.0 Host or provider honors an ended sign-in's tokens as 0.11.0 did.

## Levee.Identity
- **A sign-in (`sid`) ends for every client it reached** when a web revokes its refresh token or its person signs out:
  every token carrying it is refused as it's used (a request, a stream, introspection, a refresh), and its cookie signs no
  one in. `SignInAttempt.Session` is the `sid` the decision's tokens carry.
- **`o.SignIn.SignsOut(ended => new <YourSignedOut>(ended.Subject, ended.Session))`:** the app's operation, sent once per
  confirmed sign-out.
- **Every token held to one rule where it's used:** its guest, its registered client, its sign-in and its staff grant, at
  the Host, at introspection, at its refresh and in a stream's recheck.

## Docs
- **[Sign-in](docs/sign-in.md#signing-out):** signing out, and what's immediate.
