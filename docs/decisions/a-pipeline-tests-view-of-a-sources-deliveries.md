---
status: held
release: 0.12.0
from: a consumer
---

# A pipeline test's view of a source's deliveries, and `generate operation --internal`

Held: Levee.Testing lists no source's deliveries and waits for none to be processed. A test that proves every delivery
of a page was applied asserts what the hooks wrote, through the app's own reads, and waits as the docs' tests do
(`Until`); an app that shows its deliveries already has `IInboundDeliveries.ListAsync` for an operation of its own.
`dotnet levee generate operation` has no `--internal`: an internal operation (a job's, a hook's) is written by hand, or
generated and marked `Internal = true`, and its generated test is kept in step with its members as any test is.

**Why:** a wire that reported deliveries would be a second way of reading the inbox, one only tests used, so a test could
pass on what no operation of the app can see. `--internal` would be one more flag for a property one word sets, with no
rule it saves an agent from.
