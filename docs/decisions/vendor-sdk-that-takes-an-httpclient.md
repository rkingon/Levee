---
status: held
release: 0.8.0
from: the maintainer
---

# A vendor's SDK that takes an `HttpClient`

Superseded by [a vendor's SDK on a provider's pipeline](a-vendors-sdk-on-a-providers-pipeline.md): built in 0.11.0
(`ProviderClient<T>.Transport()`).

Held: LEVEE023 refuses handing an SDK an `HttpClient`, since it would be the adapter's own; the adapter calls the
vendor's HTTP API through `Levee.Http`. Reopened by an app whose vendor offers only an SDK; then a provider's pipeline,
handed to the SDK as its transport. Built in 0.11.0, for a vendor reached only by its SDK:
[its decision](a-vendors-sdk-on-a-providers-pipeline.md).

**Why:** An SDK that builds its own transport isn't seen, and has none of [the provider
client's](outbound-provider-calls-levee-http.md) timeouts, gated retries, failures or redacted logs.
