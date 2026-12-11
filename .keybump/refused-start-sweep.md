---
bump: patch
---

## Levee.Identity
- **A Host refused as it starts never sweeps:** sign-in's sweep waits for the Host to have started, so a check that refuses once it listens is no longer logged beside a database connection's failure from a sweep meeting the Host being disposed ([the decision](docs/decisions/a-refused-start-logging-the-databases-failure.md), its Oxbow half open).
