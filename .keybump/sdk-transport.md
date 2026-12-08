---
bump: minor
---

## Levee.Http
- **A vendor's SDK on a provider's pipeline:** `ProviderClient<T>.Transport()` is handed to the SDK (its `HttpClient`, or
  returned from its HTTP client factory, as AWS's asks), and each SDK call is made in an action,
  `SendAsync(t => <the SDK's call>, ct)`, or `SendAsync((key, t) => <the SDK's call with key>, sendId, ct)` where it's keyed,
  the SDK handed the key Levee makes of the send id: its one request has the
  provider's timeouts, retries, failures, billed record and logs. Whatever Levee doesn't answer is handed back to the SDK
  to read, its trailers included; a 401 is `provider.credential_refused`, a redirect `provider.unexpected_response`. A request outside any action,
  a second in one call (the SDK's own retry), or an SDK call of an `Acts.Once` action is refused before anything leaves
  ([decision](docs/decisions/a-vendors-sdk-on-a-providers-pipeline.md)).
- **An answer to HEAD keeps its `Content-Length`**, past `MaxAnswerBytes`: it's the object's, not a body.

## Levee.Analyzers
- **LEVEE023 allows the transport handed straight to a vendor's SDK and nothing looser**: kept, used or handed to anything
  else it's refused. An SDK call is a send, held to an action, its key to the key language, never `Acts.Once`, and
  `Error.Unavailable` in it only with the vendor's wait.

## Docs
- [Vendor calls](docs/providers.md#a-vendor-reached-by-its-sdk) shows S3 reached by AWS's SDK.
