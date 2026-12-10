---
bump: minor
---

## Upgrading
- **The Tool's `LeveeIdentitySetup.MigrateAsync` adds `identity.levee_ended_sessions`**, then `LeveeIdentitySetup.Grants`
  gives it to the identity role, as every deploy runs them.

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
