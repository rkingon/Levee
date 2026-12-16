---
status: declined
release: 0.16.0
from: a consumer
---

# A test posting a webhook's delivery counts as sending the operations its hook sends

Declined: a route test (`LeveeStandardWebhook.Delivery(...)` posted through the Host) proves the route, and each operation
the hook sends is held to a test that sends it as the connection the delivery came for,
`InboundCallers.InScope(source, table, connection, scope)` (or `UnderParent`), as [Testing it](../inbound.md#testing-it)
shows; LEVEE127's message names that caller.

**Why:** a delivery's 2xx says it was kept, and processing it runs whichever operations its payload chooses: a test of one
event's branch, or of a body processing refused, would credit every operation the hook could send, so the one test of a
branch could be deleted with the build still green. What the build holds is per operation, read from what a test runs
([What the catalog declares, a test asserts](what-the-catalog-declares-a-test-asserts.md)); a route can't be read
reliably either (mapped in a group, under a root, moved to settings). Sending the operation as its connection holds what
it answers, refusals included, and the route test still holds the signature, the keeping and the processing.
