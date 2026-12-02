---
status: held
release: 0.0.1-alpha.6.2
from: a consumer
---

# An error code an operation stops declaring, recorded as replaced by another

Held: `levee diff` refuses an operation that stops declaring a code, since a client that branches on it never takes
that branch again, and recording the change with `dotnet levee catalog --write` is the deliberate act. What replaced it
is said where it's read: a `Projection` that keeps the old code for clients built against it maps
the new one back in its own code, the mapping that runs; a client built on `catalog.json` reads the codes the platform
answers now. The catalog records no `replacedBy`.

**Why:** a recorded replacement changes nothing a deployed client does. It was built on the old code and never sees it
again, so the change is breaking whatever the catalog says, and nothing that reads `catalog.json` (the diff, a client
built on it) would act on the mapping. `[Retired]` is built because it refuses wrong code, a name taken again with
another shape; a replacement refuses nothing, and a map nothing reads drifts from the code that does the mapping. When
Levee generates a client or a Projection from the catalog that could map an old code for its caller, the mapping gets a
home beside that reader.
