---
bump: minor
---

## Upgrading
- **A Test project that references Levee.Testing fails the build naming each declared outcome no test asserts
  (LEVEE127):** send each operation the app declares through the dispatcher, internal ones too; assert each declared code
  with `Outcomes.Failed(result, ErrorKind.<YourKind>, "<code>")` on its send's result; answer each status a vendor action
  maps on its wire. A Test project beside the app's own (its unit tests) sets `<LeveeSecondaryTests>true</LeveeSecondaryTests>`.
- **A Host's `catalog.json` records what the app's tests assert:** run `dotnet levee catalog --write` once the tests pass
  the build, and commit it.
- **A wire made where `AddLeveeOperations` is chained in a Test project that composes itself isn't seen:** build the
  `ServiceCollection`, call `services.AddLeveeOperations(configuration);` on a line of its own, then
  `AddLeveeVendorWire`, as `generate adapter` now writes it.

## Levee.Analyzers
- **LEVEE127, what the catalog declares, a test asserts:** read from what a test method runs: the operation written at a
  dispatcher's send, the code `Outcomes.Failed` asserts on that send's result, the status answered on the wire
  `AddLeveeVendorWire` returned.
- **LEVEE128, a code is asserted on the send that answered it:** `Outcomes.Failed` on a result no send in the test answered,
  or with a code that isn't a constant, counts for no operation and is refused.
- **What a test asserts, and the statuses each vendor action maps, are published on the assembly** for the catalog, and
  written by hand are refused (LEVEE020).

## Levee
- **`LeveeMaps`, `LeveeSent`, `LeveeAsserted` and `LeveeAnswered`:** what the generator publishes on an adapter's and a
  test project's assembly, for the catalog to read from the build; never written by hand.

## Levee.Testing
- **`Outcomes.Failed(result, kind, code)`:** asserts a send failed with its kind and code, returning the error.
- **`InboundCallers.InScope(...)` and `InboundCallers.UnderParent(...)`:** the callers a webhook's delivery runs as, for a
  test that sends its operation as the connection would.

## Levee.Cli
- **`catalog`, `diff` and `check` read what the app's Test projects assert** of a Host's, a Tool's or a Composition's
  catalog, under `tested`; `diff` lists each outcome no test asserts now, as one did, apart, and fails.
- **`generate operation` writes a pipeline test that sends the operation and asserts each code it declares**, red until
  written; `--subscription --errors` is refused.

## Docs
- **[What the catalog declares, a test asserts](docs/testing.md#what-the-catalog-declares-a-test-asserts)**, and
  LEVEE127 and LEVEE128 in [the rules](docs/rules.md#levee127-what-the-catalog-declares-a-test-asserts).
