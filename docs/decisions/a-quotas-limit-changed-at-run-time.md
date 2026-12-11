---
status: held
release: 0.12.2
from: a consumer
---

# A quota's limit changed at run time, per client or per plan

Held: a quota's limit is declared on its operation; a limit that differs per client or plan is the app's policy, decided
in its own code, with Levee's quota as the ceiling every call shares. Reopened once a second app needs the limit itself to
vary.

**Why:** the one app asking keeps its limits in a policy system of its own, and a resolver hook shaped by one app's
policy would be that app's design in Levee's API.
