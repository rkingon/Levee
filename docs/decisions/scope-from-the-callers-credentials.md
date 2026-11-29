---
status: built
release: 0.0.1-alpha.1
from: a consumer
---

# Scope from the caller's credentials

`CallerScoped = true`, beside `IScopedOperation` and `Platform`.

**Why:** When a key is issued to one tenant, an input naming the tenant is a field every client repeats and the access
policy must re-check. Input scope stays for a caller who acts across scopes.
