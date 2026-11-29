---
status: built
release: 0.0.1-alpha.1
from: apps
---

# Failures: `internal` for a bug, declared codes, problem+json, transient retries

A bug is `internal`; every other failure is a code the operation declares, answered as problem+json, and a transient one
is retried.

**Why:** A failure contract every projection and job reads the same way, with the bug's detail in the log, not the
response.
