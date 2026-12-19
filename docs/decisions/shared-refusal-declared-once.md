---
status: held
release: 0.0.1-alpha.1
from: app-a
---

# Declare a shared refusal (`because.*`) once, not on every operation

Held: a handler's code is declared on each operation that can return it, the code shared as a constant. A refusal every
operation can meet, decided before any handler runs, is the access policy's or an admission's: declared once on it with
`[Refuses]` ([LEVEE111](../rules.md#levee111-access-policies-and-admissions-refuse-only-with-the-codes-they-declare)) and
listed once in the catalog (`refusals` in `GET /ops`).

**Why:** An operation's error codes are its contract, read by every client from the catalog. One the operation can
return but doesn't list is one no client expects.
