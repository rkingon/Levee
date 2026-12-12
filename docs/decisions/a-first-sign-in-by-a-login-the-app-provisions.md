---
status: open
release: next
from: a trial
---

# A first sign-in by a login the app provisions

Open, slotted into [0.14.0](../roadmap.md#0140): the app names a write, internal and scoped as `Guests(...)` is, sent
once per account and login at that login's first sign-in, with what the provider answered (`ExternalSignIn`), so the
app grants the membership the provider's tenant says in the transaction that records it. The app can also say a
scheme it provisions skips "new here, or link an account?", its account made at once. Linking to an account that
exists stays [a code's](an-external-login-linked-to-an-account-that-exists.md).

**Why:** nothing runs when an account is made: `Decides` is a read, and `IMemberships.GrantAsync` needs a partition's
write. So a trial sealed the provider's answer into a cookie in the handler's events, and put a middleware in front of
`/connect/authorize` that checked the login through `UserManager` and sent its own provisioning as the system. That's a
hook in front of Levee's endpoint, and Identity's store in the app's Host code, both of which Levee's shape keeps out.
And the person still clicked through "new here?" for a provider their tenant had already vouched for.
