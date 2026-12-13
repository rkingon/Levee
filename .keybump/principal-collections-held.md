---
bump: patch
---

## Levee.Analyzers
- **LEVEE021 refuses a collection of principals held where a principal isn't:** a field, property or constructor
  parameter of a class deriving from a collection of one (`class Callers : List<SystemPrincipal>`) in Kernel, Contracts,
  Domain, Application, an Adapter, a Projection or a Host part, as it refused a `List<SystemPrincipal>` or an array.
