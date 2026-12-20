---
bump: minor
---

## Upgrading
- **An authenticator app as a password's second factor:** declare `SecondFactorBy(...)` only once every replica runs 0.20.
  A 0.19 Host can't check an authenticator's code: a flow it's handed answers as a code that didn't sign in, and its own
  password sign-in follows what its own build declares.
- **A Host refuses to start on a sign-in store its Tool hasn't migrated:** run the 0.20 Tool's
  `LeveeIdentitySetup.MigrateAsync` and grants before the Hosts, as every deploy does (0.20 adds no migration of its own).
  A Host whose identity login can't reach the database refuses to start too, saying so.
- **A pipeline test's fixture for a Host on Levee.Identity sets up sign-in's store:** the `identity` role,
  `LeveeIdentitySetup.MigrateAsync`, its grants and the Host's `Postgres:Logins:identity`, as
  [the fixture](docs/testing.md#you-write) does, before the Host is built. A fixture written before 0.20 that
  skips these now fails the Host's start, as a deploy would.
- **Codes from a 0.19.0 Host during the rollout:** a 0.19.1 or 0.20 Host stamps a code after the address's last one, a
  0.19.0 Host its own clock's time. Beside a 0.19.0 Host whose clock runs behind, the code it sends after a newer Host's is
  not the live one (the earlier is, on every Host), and one at the very same stamp leaves both live, until the last 0.19.0
  Host stops; roll through 0.19.1, or keep the replicas' clocks together.
- **`CodesPerClientPerHour` counts a client address's requests:** each request for a code counts, whatever came of it,
  where it counted the codes sent, so a visitor asking for addresses past their own hour's codes reaches it sooner. A 0.19
  Host's requests aren't among them during the rollout.

## Levee.Identity.Host
- **`SignInMethods.SecondFactorBy(tokenProvider)`:** a password's second factor (`Passwords(secondFactor: true)`) is the
  code an Identity token provider makes, for an account that has enabled it: Identity's authenticator app
  (`TokenOptions.DefaultAuthenticatorProvider`, registered by Levee) or the app's own under the name it maps. Checked
  through the code challenge's tries, lockout and single use, bound to the account's stamp, completed as `pwd+otp`; an
  account without one set up is sent the declared code, or, with none declared, isn't signed in by its password, and the
  Register page makes no account by a password. A password with the provider enabled counts as a way in. Setting one up is
  the app's own page ([An authenticator app as the second factor](docs/sign-in.md#an-authenticator-app-as-the-second-factor),
  [the decision](docs/decisions/authenticator-app-codes-held.md)).
- **`CodeState.Authenticator`:** the Code page asks for an authenticator's code, with no address and nothing to send again.
- **A visitor past its hour's codes is told so, and keeps the code it was sent:** sending again past
  `CodesPerClientPerHour` no longer replaces the flow of the code already sent; a password's second factor and registering
  say so on their own page, and a registration refused so isn't kept
  ([the decision](docs/decisions/a-visitor-past-its-codes-keeps-its-flow.md)).
- **A code whose key the Host's key ring can't open is logged:** a Warning naming the fix, one key ring and one
  `SetApplicationName` on every replica ([Every replica](docs/deploying.md#every-replica)).
- **A sign-in store short of its newest migration refuses the Host's start**, with `Fix:` run the Tool
  ([the decision](docs/decisions/a-sign-in-store-checked-at-start.md)).
