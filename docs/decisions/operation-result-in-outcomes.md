---
status: built
release: 0.0.1-alpha.5
from: app-b
---

# An operation's result in `IOperationOutcome`

`OperationOutcome.Result`: what a successful operation answered, redacted as its input is, and the same result a write's
audit record and a read's product event keep ([product analytics](product-analytics-first-party.md)).

**Why:** A result in outcomes needed a redaction story first; product analytics brought one, and the result is written once
and read back, so what's kept is what the caller got.
