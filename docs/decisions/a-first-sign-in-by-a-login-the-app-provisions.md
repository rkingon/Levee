---
status: open
release: next
from: a trial
---

# A first sign-in by a login the app provisions

Open, slotted into [0.14.0](../roadmap.md#0140): the app names a write, internal as `Guests(...)` is, that Levee sends
as its system caller once Identity holds the account's login by the exact scheme and subject this sign-in used. It
carries the account's subject, the login Identity holds (its scheme and the provider's key) and what the provider
answered (`ExternalSignIn`), in the partition the app binds to the scheme, and what it makes is the app's. It's sent
until the app's write records it done for that account and login, in the same transaction as what it made.
So a reply lost or two callbacks at once repeat nothing, and a membership revoked later isn't granted again at the
next sign-in. Identity's attaching the login and the app's write are two transactions, the handoff between them
recovered when the second fails.

The app can also opt a scheme it provisions out of "new here, or add to an account?", sending its first sign-in
straight down the path that makes a new account or keeps a guest's. Other schemes keep the choice. To add the login to
an account that exists, the person signs into that account by one of its own ways in and confirms it, as [a login
linked](an-external-login-linked-to-an-account-that-exists.md) is. A provider's address never picks the account.

**Why:** nothing runs when an account is made: `Decides` is a read, and granting a partition's membership needs that
partition's write. A trial, granting a membership in the tenant its scheme names, in
the role the tenant configured, sealed the provider's answer into a cookie in the handler's events, and put a middleware
in front of `/connect/authorize` that checked the login through `UserManager` and sent its own provisioning as the
system. That's a hook in front of Levee's endpoint and Identity's store in the app's Host code, both of which Levee's
shape keeps out. And the person still clicked through "new here?" for a provider their tenant had already vouched for.
