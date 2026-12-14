---
bump: patch
---

## Docs
- **A module's work on the queue, as it runs:** Oxbow works a module's jobs as the jobs login, and its worker's database
  work runs as the app's role in a unit of Levee's own; the app's role enqueues only Levee's kinds
  ([a module's Host side, its hooks and its jobs](docs/decisions/a-modules-host-side-its-hooks-and-its-jobs.md)).

## Repository
- **A module's queued and periodic jobs are proven run end to end** under the real roles, beside a process that only
  enqueues; **`dev`'s module discovery is proven against a built Host**.
