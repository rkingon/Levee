---
status: built
release: 0.0.1-alpha.1
from: a fork
---

# Failure model: unions, `Result`/`Error`, or exceptions

`Result<T>` with a closed `ErrorKind`; domain outcomes in the result type; exceptions only for bugs, answered
`internal`.

**Why:** Every projection and job reads one shape; a bug's detail stays in the log.
