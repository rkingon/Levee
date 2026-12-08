---
status: built
release: 0.11.0
from: a consumer
---

# An idempotency key for a vendor account several tenants share

Built: the key an `Acts.ByKey` action sends is never the send id itself but an HMAC of it and the operation's scope, under
a secret Levee makes once with its schema (`levee_vendor_key_secret`) and never changes, written as a 36-character UUID
(RFC 9562's version 8). Two scopes' equal send ids are two keys; one send id in one scope is one key on every node, run and
release. It's every keyed send, to the provider's own address and to a tenant's endpoint, with any connection: a tenant's
own connection doesn't need it, but Levee can't tell one from the platform's (a credential chosen per call may be the
platform's own), and two tenants can name one endpoint. The connection isn't part of it, so a vendor account connected again
under a new connection keeps its keys. A key in the body is the send id as the app writes it, carried there as the vendor's
key by Levee; an SDK's call is handed the vendor's key to give the SDK, since an SDK may sign the request it builds. An
`Acts.Once` action keeps its send id (its marker is kept per scope already, and its landed read looks it up by it). A
billed send's record keeps no key. `ProviderOptions.UnscopedKeys` sends the send id as before 0.11.0, for the upgrade's
deploy, until every intent sent under it that could be sent again is settled.

The secret is keyed, not a hash of the scope, so the key confirms no guess of a tenant's name to the vendor or anyone it's
shown to; it's read by the runtime role, which already sends as the platform to the vendor, once per database, rather than
the key made in the database on every send. It's never rotated: a key made under another secret is a new act.

**Why:** a key an app makes from its own ids is unique within a scope, not across scopes; tenants sending through one
vendor account could make the same key, and the vendor would answer the second with the first's result. Confirmed in the
code: `WithIdempotencyKey(sendId)` went to the wire as written, in every place a key goes (`ProviderRequest.Snapshot`),
and an SDK's request was held to carry the send id itself.
