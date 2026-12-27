---
status: open
release: 0.26.0
from: a consumer
---

# Typed clients for Swift and Kotlin, from the catalog

Open: a consumer's native apps call the platform through clients it generates itself from `catalog.json` (Codable and
kotlinx.serialization types, and each operation's spec). Asked for, in effect: an official shape for a non-.NET client
generated from the catalog, as `dotnet levee generate web` is for a web's.

**Why:** not built yet. The catalog is already the contract every client is held to ([Clients](../clients.md)), so the shape
would be a generator of it, `dotnet levee generate client --lang swift|kotlin`, its retries keyed as a .NET client's are and
its stale-edit conflicts surfaced the same way; what each language's client owns at run time (a refresh, a key store) is
the open question.
