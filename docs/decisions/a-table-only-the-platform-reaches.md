---
status: built
release: 0.9.0
from: the maintainer
---

# A table only the platform reaches

Built: `migrationBuilder.EnablePlatformOnly("staff_secrets")` forces row-level security on the table with one policy, read and
write, for platform operations alone: every other operation sees no row and writes none. `Grants` grants it as it grants an
isolated or shared table, the Host's start takes it as one of Levee's, and a scope's operation held to a root on it is refused
at start. A table that was shared or isolated has Levee's policies replaced; one with a policy of the app's own is refused.

**Why:** secrets, staff and their reasons, a challenge before anyone exists: every app has tables no tenant may read, and
`ShareAcrossScopes` reads `using (true)`. An app wrote its own forced policy, which `Grants` didn't grant and the start check
couldn't vouch for.
