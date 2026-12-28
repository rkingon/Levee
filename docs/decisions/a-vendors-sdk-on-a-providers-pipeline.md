---
status: built
release: 0.11.0
from: the maintainer
supersedes: vendor-sdk-that-takes-an-httpclient
---

# A vendor's SDK on a provider's pipeline

Built: a typed client hands its vendor's SDK its transport, `ProviderClient<T>.Transport()`, given straight to the SDK (its
`HttpClient` parameter, or returned from its HTTP client factory, as AWS's asks) and held nowhere else (LEVEE023). Each SDK
call is made in one of the client's actions, `SendAsync(t => <the SDK's call>, ct)`, or, where the action is `Acts.ByKey`,
`SendAsync((key, t) => <the SDK's call with key>, sendId, ct)`, Levee handed the send id and the SDK the key Levee makes of
it; its one request is that action's call: the provider's timeouts, retries, failures,
billed record and logs. A request the SDK makes outside any action, or a second in one call (its own retry), is refused
before anything leaves; nothing an SDK sends is undeclared. An action done once was
never an SDK's call until 0.27.0 ([its decision](an-sdks-call-done-once.md)).

**Why:** an SDK that builds its own transport has none of [the provider client's](outbound-provider-calls-levee-http.md)
timeouts, gated retries, failures or redacted logs. Sending what no action declares, held only to an External operation
and to one send within its call, would still be sent again blind by a job's next run, and a GET can be billed: so every
request is declared.
