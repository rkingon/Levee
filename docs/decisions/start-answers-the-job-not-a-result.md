---
status: held
release: 0.9.0
from: a trial
---

# `IJobs.StartAsync` answers `Enqueued` while `EnqueueAsync` answers `Result<Enqueued>`

Kept as it is. Starting a process asks the access policy nothing (what it may do is decided as each step is sent), so
there's no refusal for a `Result` to carry; enqueuing an operation is authorized as its caller, and can be refused.

**Why:** a `Result` that's never a failure invites a branch that never runs, and changing it would break every caller.
