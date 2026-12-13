---
status: built
release: 0.14.0
from: a trial
---

# A first sign-in by a login the app provisions

Built: the app's source answers a supplied scheme `ProvisionedIn(<partition>)`, the partition it binds the scheme to,
and `o.SignIn.Provisions(first => ...)` names a write, internal as `Guests(...)` is, that Levee sends as the system once
Identity holds the account's login by the exact scheme and provider key the sign-in used, before the person's cookie is
written. `FirstSignIn` carries the partition, the account's subject, the provider's key and what the provider answered
(`ExternalSignIn`, its `Provider` the scheme's name), the same at every send; what the write makes is the app's. It's
done once for that account and login for good: Levee claims it under a key of its own in the write's own transaction,
kept with no lifetime and apart from the app's operation, so two callbacks at once, a write sent again after its answer
was lost, or one the app has since renamed make one effect, and a membership revoked later isn't granted again at the
next sign-in. Identity's attaching the login and the app's write are two transactions: the attachment leaves the
provisioning waiting in Identity's store, in the same transaction, and a write that fails leaves the person unsigned-in,
sent again at their next sign-in or by the provider's sweep. It runs before any client asks the app's decision, which
may admit only members, so Levee judges the sign-in before every send of the write, whichever path sends it: the scheme
still provisions the partition the login was recorded in, and where the app trusts its schemes to vouch for an email
(`EmailVouchedBy`), its trust read vouches now for the address the provider answered at the sign-in that attached the
login. Otherwise nothing is written, no one is signed in, and the login waits, admitted once the tenant vouches; a write
committed before is still acknowledged. Without the trust declared, the write judges the sign-in itself. A login whose
provisioning hasn't committed isn't counted as a way in when another credential is removed ([A first sign-in the app
provisions](../sign-in.md#a-first-sign-in-the-app-provisions)).

`ProvisionedIn(partition, newWithoutAsking: true)` opts a scheme out of "new here, or add to an account?", sending its
first sign-in straight down the path that makes a new account or keeps a guest's. Other schemes keep the choice. To add
the login to an account that exists, the person signs into that account by one of its own ways in and confirms it, as [a
login linked](an-external-login-linked-to-an-account-that-exists.md) is, and that login is provisioned too. A provider's
address never picks the account. A scheme added at start is bound to no partition, so it isn't provisioned.

**Why:** nothing runs when an account is made: `Decides` is a read, and granting a partition's membership needs that
partition's write. A trial, granting a membership in the tenant its scheme names, in
the role the tenant configured, sealed the provider's answer into a cookie in the handler's events, and put a middleware
in front of `/connect/authorize` that checked the login through `UserManager` and sent its own provisioning as the
system. That's a hook in front of Levee's endpoint and Identity's store in the app's Host code, both of which Levee's
shape keeps out. And the person still clicked through "new here?" for a provider their tenant had already vouched for.
