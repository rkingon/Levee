---
status: open
release: 0.0.1-alpha.4
from: the maintainer
---

# A vendor's SDK that takes an `HttpClient`

Open: LEVEE023 refuses handing an SDK one, since it would be the adapter's own. Waits for an app whose vendor offers
only an SDK; then a provider's pipeline, handed to the SDK as its transport.

**Why:** An SDK that builds its own transport isn't seen, and has none of [the provider
client's](outbound-provider-calls-levee-http.md) timeouts, gated retries, failures or redacted logs.
