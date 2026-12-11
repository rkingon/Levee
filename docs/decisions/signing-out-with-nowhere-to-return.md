---
status: built
release: 0.12.2
from: a consumer
---

# Signing out at `connect/endsession` with nowhere to return

Built: a sign-out whose client named no `post_logout_redirect_uri` lands on the provider's signed-out page
(`/Identity/Account/SignedOut`, on `_LeveeIdentityLayout`, open to anyone), under the Host's path base, as its sign-out
confirmation does ([Signing out](../sign-in.md#signing-out)). One that names a registered address still returns there.

**Why:** it landed on `/`, which a Host doesn't serve, so a person who'd just signed out was shown a 404.
