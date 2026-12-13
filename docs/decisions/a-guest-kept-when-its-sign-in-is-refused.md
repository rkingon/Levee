---
status: built
release: next
from: an audit
---

# A guest kept when the sign-in it promotes into is refused

Built: a guest's work moves last, once nothing else can refuse the sign-in that carries it. The account's provisioning
commits first, Identity's checks pass, and the app's decision (`Decides`) is asked for the client the sign-in goes back
to, as that authorization request asks it, before the guest is merged. A sign-in any of them refuses, or that fails,
signs no one in and leaves the guest's cookie, tokens and work as they were, with nothing decided for the sweep to
finish; signed in again once admitted, the guest moves then. An external login is never attached to a guest: its first
sign-in makes the login's own account and merges the guest into it, as a web's guest already was, so nothing is taken
off a guest when a sign-in is refused. A login an earlier release attached to a guest moves to an account of its own at
its next sign-in, its provisioning with it as it was recorded.

**Why:** a guest's work is what the person came to keep; a refusal should cost them the sign-in, not the work. A guest
promoted in place couldn't be provisioned first: its subject is provisioned only once no other attempt can take its
credential, and its promotion, the app's write, can't be rolled back by Identity's transaction. An account of the
login's own has neither problem.

Not taken:
- **Moving the guest at the authorization request instead:** the browser's cookie would be the person's while the guest
  waited, and an in-place promotion or a third-party consent would each need a pending transfer of its own. The decision
  is asked once, just before the move; one that answers otherwise a moment later, at the authorization (unanswered just
  then, or reading the membership the move granted), is past it.
- **A password, passkey or code promotion in place:** its credential is the guest's own, made on it before the promotion,
  so it's still decided before the client's decision is asked. Open.
