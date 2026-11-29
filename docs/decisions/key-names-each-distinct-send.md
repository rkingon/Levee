---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# A key names each distinct send

A key is a send id: the operation that decides to send makes it and copies it into the job's input, whose every run keys
on it (`WithIdempotencyKey(sendId)`, LEVEE023's fix too). Guidance, not a rule.

**Why:** Both trial runs keyed a send by the id of what it was about alone, so a second send the app meant about the
same thing was answered by the vendor as the first. A version the caller read is one only where no edit decides two
sends, since two sends from one edit share it, and `xmin` wraps. The build can't tell which sends an app means as one,
so it's guidance.
