---
status: held
release: 0.8.0
from: a consumer
---

# A seed step in `dotnet levee dev`

Held: dev has no seed step. It already runs the app's Tool as the owner every run, with no verb, so a Tool's run without
one is its owner setup: migrating, then, in Development alone, seeding what a developer starts from, each safe to run
again. The guide says so ([in development](../postgres.md#in-development)).

**Why:** a seed is the app's data, written as the owner before any operation exists, which is the Tool's work in every
environment; a step of dev's would be a second place for it, run only on a developer's machine.
