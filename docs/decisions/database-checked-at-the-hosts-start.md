---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# The database's isolation checks run at the first operation, so a misconfigured Host starts healthy

The Host's start runs them: connected as the app's role through the context's own connection, before any hosted service
starts, it refuses a role row-level security doesn't bind, a table or view it doesn't hold, Oxbow's tables unregistered,
a child table not held as its root, and a database it can't reach, and the Host doesn't start. A database start didn't
reach (a connection chosen per call, a server restarted since) and a Host built but never started are still checked by
their first operation; a Tool checks nothing at its start. Levee doesn't retry a database that isn't up: the start
fails, and the orchestrator's restart policy (Kubernetes' `Always` or `OnFailure`, with its backoff) retries it.

**Why:** A Host that starts answers its health checks and completes its rollout, so a refusal its first request finds is
a deployment that looked healthy until traffic came. A Host already needs its database at start when it works a queue,
and a database start can't reach is one whose isolation is unknown, so refusing it is the same fail-closed stance. A
Tool's database is the one it's about to migrate, as its owner, so it's left to its operations, as its port settings
are. The check is a hook of Levee's packages (`IStartCheck`), run by the unit of work's package since Levee's core holds
no hosting, so a check of another role's reach joins it.
