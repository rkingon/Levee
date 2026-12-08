---
status: built
release: 0.11.0
from: a trial
---

# A caller who isn't signed in answered 403 `access.unconfigured` by the scaffold's policy

The scaffold's `AccessPolicy` answers a caller who isn't signed in 401 for any access it doesn't grant them, and a member
of another tenant 403 `access.denied`; `access.unconfigured` stays for an access nothing grants yet. Its
`AccessPolicyTests` hold all three.

**Why:** Levee's convention is that no caller is 401 and a caller without the grant 403, so a client signs in rather than
reads a refusal as final. The dispatcher answers 401 itself only where it decides the scope from the caller (their own
scope, every tenant's, a parent's, a join); an operation whose input names its tenant reaches the policy, which is the
app's, so the scaffold's default is where the convention has to be written. A member elsewhere was told nothing grants
`member`, which was untrue.
