---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# What a web is, beside the platform

Built: a web is a driving adapter. It wires its own process and translates what a page asks into operations, sent through
`Levee.Client` as the browser's caller; it owns no data, calls no vendor from the server, and hosts no dispatcher. So the
`Web` role references Kernel, Contracts, Client and other webs alone, and never `Levee.Http`, `Levee.AspNetCore` or
`Levee.Mcp` (LEVEE002); its packages are an allowlist of what serving pages takes (LEVEE008), which Polly isn't on; it
does no I/O of its own (LEVEE012), but for data protection's key ring, which it keeps where it composes. A vendor a page
needs is a port in Application, an adapter, and an operation the web sends.

**Why:** a web that reads a table, calls a vendor's SDK or serves the operations itself does what no operation
authorized, scoped or audited, and is a second platform to test. The allowlist holds that whatever the web reaches for,
rather than a list of what it mustn't: a package nobody thought to bar is refused until it's named as a pure library.
The key ring is the framework's state, not the app's (its keys protect the web's own antiforgery tokens and cookies), so
no operation or port is there to hold it. Polly is refused because the `LeveeClient` already retries a transient failure,
a write under one idempotency key kept across its attempts: a retry wrapped around the client sends the write again under
a new key, and the platform writes it twice.
