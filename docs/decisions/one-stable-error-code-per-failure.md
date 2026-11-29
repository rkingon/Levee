---
status: held
release: 0.0.1-alpha.1
from: app-a
---

# Error codes built at run time (`{field}.required`, `externalId.tooLong`)

One stable code per failure (`notes.invalid`), with what's wrong per field in `Error.Fields`.

**Why:** A code is what a client branches on, so it can't vary by field; the field is detail. A code per field is a
contract that grows with every property.
