---
bump: patch
---

## Levee.Analyzers
- **LEVEE021 refuses a collection of principals held where a principal isn't:** a field, property or constructor
  parameter of a class deriving from a collection of one (`class Callers : List<SystemPrincipal>`) in Kernel, Contracts,
  Domain, Application, an Adapter, a Projection or a Host part, as it refused a `List<SystemPrincipal>` or an array; and
  a factory of them however deep (`Func<Factory>` where `Factory` returns `Func<SystemPrincipal[]>`), read from each
  delegate's and collection's definition, so one that hands back itself, or a larger instance of itself, still ends.
