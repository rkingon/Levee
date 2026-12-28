---
status: built
release: 0.27.0
from: a consumer
---

# A DELETE that carries a body

Built: `ProviderRequest.Delete` takes a body as `Put` and `Patch` do: one of the vendor's records,
`Delete<TBody>(path, body)`, or a document's bytes or parts, `Delete(path, ProviderContent)`, to a path or a tenant's
endpoint. The body is held to LEVEE023's rule for a body and to every hold a send has (written once per call, so each
attempt carries the same bytes; signed over; its key in a member where the action declares one). The bodiless `Delete`
stays as it was. Either, in an action declared `Acts.Reads`, is refused by the build (LEVEE023).

**Why:** a vendor's webhook removal takes a DELETE naming what it removes in its body, and the only DELETE Levee sent had
none, which left that vendor with no shape at all short of an SDK through `Transport()`.

HTTP gives a DELETE's body no general meaning, and some proxies and gateways drop it, so the docs keep it to vendors that
document one.
