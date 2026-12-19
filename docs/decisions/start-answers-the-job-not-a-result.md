---
status: held
release: 0.9.0
from: a trial
---

# `IJobs.StartAsync` answers `Enqueued` while `EnqueueAsync` answers `Result<Enqueued>`

Kept as it is. Starting a process asks the access policy nothing (what it may do is decided as each step is sent);
enqueuing an operation is authorized as its caller, and can be refused. Its one refusal, a staff connection starting a
process (`staff.connection_queued`, since 0.18.0), is thrown: it aborts the whole call, its write rolled back, whatever
the handler does with it.

**Why:** a `Result` would offer the handler a branch that changes nothing, since the call fails either way, and changing
the signature would break every caller.
