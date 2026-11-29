---
status: built
release: 0.0.1-alpha.1
from: a consumer
---

# Personal data in the audit and logs

`[Personal]`, redacted in the audit and outcomes; denial logs drop the subject.

**Why:** The audit is append-only, so personal data written there could never be erased. The audit still names who
acted; logs, kept and shipped elsewhere, don't need to.
