---
status: held
release: 0.8.0
from: the maintainer
---

# A connection's secret referenced in a vault (an ARN, a Key Vault name) rather than sealed on its row

Held: a tenant's credential is sealed on its connection's row, and the tenant supplies it again to rotate it. The
platform's own key, the common case for a vault, is already a setting its configuration reads from one. Reopened by an
app whose tenants' secrets must live in a vault.

**Why:** not yet. A reference a tenant can write is one it can point at the platform's own secret, which the app's role
would then open for it, so a reference needs a prefix the app declares per scope, held as it's opened and not only as it's
written. That's a shape of its own, with a port and an adapter per vault; the platform's own key, the common case for a
vault, is already a setting its configuration reads from one.
