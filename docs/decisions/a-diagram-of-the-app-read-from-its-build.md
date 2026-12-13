---
status: open
release: next
from: the maintainer
---

# A diagram of the app, read from its build

Open, slotted into [0.16.0](../roadmap.md#0160): `dotnet levee diagram` draws a Host's architecture from its build, as `catalog` reads it, nothing of the app run: its projects by role and their references, its modules, what it serves, its ports, adapters and vendors, its migrations' tables and the isolation each installs, and the clients and Tool its solution lists beside it. Mermaid views, C4, and the model as JSON (v 1), which `levee dev`'s collector serves and a pull request's diff compares. What the build doesn't prove is unknown, with why: the access policy's callers, a handler's writes and enqueues, a setting's adapter, Identity's sign-in methods. A running Host may later prove one, as `runtime`; the build never guesses it.

**Why:** every app ends up drawing itself, by hand, and the drawing drifts from the code the day after. Read from the build, it can't; and a fact drawn that the code doesn't hold (a table isolated by a policy raw SQL may have replaced) is worse than none, so what isn't proved says so.
