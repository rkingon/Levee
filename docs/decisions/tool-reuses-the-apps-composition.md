---
status: built
release: 0.0.1-alpha.3.2
from: a trial
---

# A Tool reuses the app's Composition

A Tool's Projection and Client are judged by what it names, not by its references, so it calls `AddX` and never `MapX`.
A port's setting is read as the port is first resolved: a Host still checks every one at start, naming them all at once,
and a Tool, by the role its entry assembly declares, only what it resolves.

**Why:** A Tool could reference no Composition that mapped a Projection, and one that called the app's registration
needed every port's setting, though it used one. The analyzer can't tell a transitive reference from a direct one, and
naming is what a Tool can misuse. Each process checks what it runs.
