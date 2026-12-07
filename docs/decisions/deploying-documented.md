---
status: built
release: 0.8.0
from: a consumer
---

# How a Levee app is deployed in containers

Built: [a guide](../deploying.md). The image untrimmed (EF Core, System.Text.Json and Levee reflect); the Tool's
migration a release task before the Hosts roll, its failure the rollout's stop; the database's CA in the image; a
writable `TMPDIR` under a read-only root; one key ring every replica shares.

**Why:** a consumer that runs everything in containers met each of these one deploy at a time. None is a rule a build
could hold, but every app deploys, so the shape every app converges on is written once.
