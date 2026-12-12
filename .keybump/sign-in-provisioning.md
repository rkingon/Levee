---
bump: minor
---

## Upgrading
- **A migration of the Users store, `identity.levee_provisionings`:** `LeveeIdentitySetup.MigrateAsync` adds it; the
  identity role's grants cover it as they do every table of the schema.

## Levee.Identity
- **A first sign-in the app provisions:** a supplied scheme answered `ExternalScheme.ProvisionedIn(<partition>)`, and
  `o.SignIn.Provisions(first => new <YourProvision>(first.Partition, first.Subject))`, an internal, idempotent write in that
  partition, sent as the system once Identity holds the account's login, before the cookie. `FirstSignIn` carries the
  partition, the subject, the provider's key and what the provider answered. Done once for that account and login for
  good, under a claim of Levee's kept in the write's own transaction: concurrent callbacks, a retry after a lost answer,
  or the operation changed since make one effect, and what the app revokes later isn't granted again. A write that fails
  is sent again at the next sign-in or by the sweep; a login added on the Logins page or confirmed on an account is
  provisioned too, a guest's once its promotion finished. It runs before `Decides`, so it's judged first: where the app
  declares `EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)`, its trust read must vouch now for the
  address the provider answered at the login's attachment, the scheme still provisioned in that partition; otherwise,
  or on the write's own `Forbidden`, nothing is granted, no one is signed in ("isn't admitted here"), and the login
  waits for its next sign-in.
- **`ProvisionedIn(partition, newWithoutAsking: true)`** skips "new here, or add to an account?" for that scheme: a
  login no account holds makes the account, or keeps the guest's.
- **What the provider answered is kept for a provisioned scheme's first sign-in**, as it is where the app decides, under
  the same 2 KB bound.

## Docs
- **[A first sign-in the app provisions](docs/sign-in.md#a-first-sign-in-the-app-provisions).**
