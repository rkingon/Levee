---
bump: patch
---

## Repository
- **What each module and Host side binds of Levee's internals is listed beside it** (`src/<Package>/InternalsReached.txt`):
  generated from its source as its build compiled it, constants the compiler inlines and generated pages included, held by
  a test and rewritten by `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests`, so a change to a module's reach is a
  diff. Packable libraries record their compile under `obj/` for it.
- **CI names each test as it finishes, and stops a suite in which no test starts or finishes for ten minutes**, naming the
  tests still running, where a hang sat silent until the job timed out.
