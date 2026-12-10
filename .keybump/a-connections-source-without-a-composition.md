---
bump: patch
---

## Levee.Analyzers
- **LEVEE013's fix says where the Host's wiring goes:** into the Composition project it references, or, for an app made
  without one, the Composition project to add and how
  ([its decision](docs/decisions/a-connections-source-without-a-composition.md)).

## Docs
- **[From a connection](docs/inbound.md#from-a-connection):** its registration is Composition's;
  [LEVEE013](docs/rules.md#levee013-the-host-reaches-the-application-only-through-the-dispatcher) has the steps to add one.
