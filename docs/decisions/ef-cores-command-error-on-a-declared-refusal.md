---
status: held
release: 0.12.0
from: a consumer
---

# EF Core's "Failed executing DbCommand" error for a refusal Levee declares

Held: a refusal the database raises on purpose (`scope.last_owner`'s LV001, an uninvited join, a stale aggregate) still
logs EF Core's `Microsoft.EntityFrameworkCore.Database.Command` error beside the operation's own answer, the refusal's
code and its message, as a caller is answered. An app that finds it noisy lowers that category in its
logging settings, knowing it lowers every failed command with it.

**Why:** EF Core logs a failed command (`RelationalEventId.CommandError`) before anyone has read why it failed, and its
switch is by event, not by the error's code: quieting it for Levee's SQLSTATEs would quiet it for every command, a real
fault's included. What a declared refusal means is already said, by the answer and its code.
