# Error codes

<!-- generated from LeveeErrors, src/Levee/Result.cs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

The codes Levee fails with itself. Any operation may answer with these, besides the codes it declares; a client
branches on the code. Over HTTP each is `application/problem+json` at its kind's status ([Failures](../failures.md)).
A transient failure may succeed if the same call is made later: jobs and `LeveeClient` try it again.

| Code | Kind | HTTP | Transient | What it means |
|---|---|---|---|---|
| `access.beyond_issuer` | Forbidden | 403 | no | A key was to be issued an access word its issuer doesn't hold (a member's role here, a key's own access): nothing was issued. |
| `access.not_granted` | Forbidden | 403 | no | The caller's credential (an API key, a registered client) wasn't issued the operation's access word: nothing was read, whatever the access policy grants. |
| `access.unknown` | Validation | 400 | no | A key was to be issued an access word no operation in the catalog declares, or none at all: nothing was issued. |
| `caller.unconfirmed` | Unavailable | 503 | yes | A stream's caller couldn't be confirmed as it was rechecked (an identity lookup that failed or timed out): open it again. |
| `conflict` | Conflict | 409 | no | The store refused a duplicate: what a repeated `Conflicts` write gets. |
| `effect.in_flight` | Unavailable | 503 | yes | Another run holds the effect's key: try again. |
| `effect.may_have_acted` | Conflict | 409 | no | May have acted, unseen: a discard or an operator settles it. |
| `effects.undeclared` | Forbidden | 403 | no | A write through a read-only unit of work: the contract or the handler is wrong. |
| `idempotency.invalid_key` | Validation | 400 | no | An idempotency key that isn't one (empty, longer than 255 characters, or holding a control character), or any key an anonymous caller sends: a key is held by a caller who signs in. |
| `idempotency.mismatch` | Conflict | 409 | no | The idempotency key was sent before with other input: a key names one request. |
| `idempotency.replayed` | Conflict | 409 | no | The request with this idempotency key was done already, and its result isn't kept: it carries a secret, shown once. |
| `inbound.attempts_spent` | Unavailable | 503 | yes | A vendor's delivery whose attempts were spent on failures that may pass: kept, and replayable. |
| `inbound.binding_changed` | Forbidden | 403 | no | A vendor's delivery whose connection is gone, or isn't bound as it was when the delivery was accepted (reassigned, moved to another scope): it isn't processed as whoever holds the connection now. |
| `inbound.handed_elsewhere` | Forbidden | 403 | no | A vendor's delivery bound to the platform, handed to a partition after it wrote at the platform's level, or to another partition than an earlier attempt handed it to: a delivery is handed to one partition, once, so it ends refused. |
| `inbound.undecided` | Unavailable | 503 | yes | A vendor's delivery whose processing read something that decides what it does next (where a text is routed) and found it not decided yet (no project takes the conversation): it's tried again later, and nothing is recorded. |
| `inbound.unreadable` | Validation | 400 | no | A vendor's delivery whose payload couldn't be read as its source's record, or named no event: kept, and not processed. |
| `input.invalid` | Validation | 400 | no | The input couldn't be read as the operation's (malformed, a member missing or mistyped) or its own validation refused it; the error's fields say where. |
| `internal` | Internal | 500 | unless it repeats | The operation threw: a bug, logged under the error's trace. |
| `job.deadline_passed` | Conflict | 409 | no | A job's deadline (`JobOptions.Deadline`) passed: the job isn't run, and nothing more of it that changes a vendor is handed to one. Repeating it can't help. |
| `not_implemented` | Unavailable | 503 | yes | A generated handler that hasn't been written yet. |
| `operation.answers_once` | Validation | 400 | no | The operation answers once, subscribed to as if it streamed: send it. |
| `operation.cancelled` | Unavailable | 503 | yes | The caller cancelled before the operation ended: it was rolled back. What `IOperationOutcome` is told. |
| `operation.streams` | Validation | 400 | no | The operation is a subscription, sent as if it answered once: subscribe to it. |
| `operation.unknown` | NotFound | 404 | no | No operation of that name is in the catalog, or none a client may call. |
| `platform.unreachable` | Unavailable | 503 | yes | A client couldn't reach the platform, or what answered wasn't it (a proxy's error page): try again. |
| `provider.credential_refused` | Forbidden | 403 | no | A vendor refused the credential the call was sent with (a key revoked, a client disabled, a token refused again after it was had afresh): repeating it can't help until the connection's credential is fixed, which is the platform's to do. |
| `provider.credential_unavailable` | Unavailable | 503 | yes | The key ring couldn't reach the key the connection's sealed credential is sealed under (its store, or the KMS protecting it, didn't answer): nothing was sent, and the call may be tried again once the ring's store answers. |
| `provider.credential_unreadable` | Forbidden | 403 | no | The connection's sealed credential doesn't open under its own row (copied, altered, its key gone from the ring), or lacks or can't carry a member the send puts on the wire: nothing was sent, and nothing helps until the tenant enters it again. |
| `provider.destination_refused` | Forbidden | 403 | no | A tenant's endpoint resolved, as the send connected, to an address a tenant may not reach (loopback, private, link-local, the cloud's metadata): nothing was sent, and repeating it can't help until the tenant's endpoint points elsewhere. |
| `provider.endpoint_refused` | Validation | 400 | no | A URL taken as a tenant's endpoint (`TenantEndpoint.Of(url)`) isn't one the platform sends to: not https, user info or a fragment in it, or an IP literal a tenant may not reach. The tenant gives another. |
| `provider.rate_limited` | Unavailable | 503 | yes | A vendor's rate limit refused the call (429): try again after the error's `RetryAfter`, when it said. |
| `provider.unavailable` | Unavailable | 503 | yes | A vendor couldn't be reached, never had the request whole (408), failed (5xx), or didn't answer in time: try again, after the error's `RetryAfter` when the vendor said. Every action of a vendor's is safe to send again, by nature or by its key. |
| `provider.unexpected_response` | Conflict | 409 | no | A vendor answered outside its contract (a status its action doesn't read, a body that isn't its record): repeating it can't help. |
| `quota.exceeded` | Unavailable | 429 | yes | The operation's `QuotaAttribute` is spent for this window: try again after the error's `RetryAfter`, when the window ends. Answered 429 over HTTP: the caller's own rate, not the platform down. |
| `scope.caller` | Forbidden | 403 | no | A caller-scoped operation's caller carries no scope. |
| `scope.guest` | Forbidden | 403 | no | A guest (`IGuestPrincipal`) sent work to a partition that isn't its own, or across every scope: nothing was read. A guest reaches its own partition and what's in no one's, whatever the access policy grants. |
| `scope.last_owner` | Conflict | 409 | no | A membership change would leave the partition with no holder of its top role (the first `LeveeOptions.Membership` declares): nothing was written. |
| `scope.member` | Forbidden | 403 | no | A member (`IMemberPrincipal`) sent work to a partition it holds no membership of, as the unit of work opened: nothing was read. |
| `scope.missing` | Validation | 400 | no | An input-scoped operation's scope key is missing or blank. |
| `scope.parent` | Forbidden | 403 | no | A caller held to a parent (`IParentScopedPrincipal`) sent work to a partition that isn't under its parent as the unit of work opened (another's, moved since, or one with none), or ran where no parent holds it: nothing was read. |
| `scope.role` | Forbidden | 403 | no | A member's role in the partition doesn't grant the operation's access (`LeveeOptions.Membership`): nothing was read. |
| `scope.taken` | Conflict | 409 | no | A person sent a founding write (`Joins = Join.Found`) for a partition that has a member already, or in which a write was audited: the key is taken. Nothing was read or written. |
| `scope.undeclared` | Forbidden | 403 | no | The operation declares no scope, or more than one: its contract is wrong (LEVEE106). |
| `scope.uninvited` | Forbidden | 403 | no | A person sent a write that accepts an invitation (`Joins = Join.Invited`) to a partition where no pending invitation names one of their verified addresses (none was sent, or it expired, was revoked, declined or accepted). Nothing was read. |
| `scope.violation` | Forbidden | 403 | no | A write outside the unit of work's scope. |
| `store.constraint` | Conflict | 409 | no | The store refused the change by one of its rules (a check, a foreign key, a trigger): repeating it can't help. |
| `store.contention` | Unavailable | 503 | yes | Concurrent transactions collided (a serialization failure, a deadlock): try again. |
| `store.invalid_value` | Validation | 400 | no | The store refused a value as its column's type: invalid text for the type (a scope key that isn't the policy's uuid), out of range, too long, a malformed date. The rest of SQL's data exceptions are the query's own bug. |
| `store.stale` | Conflict | 409 | no | An update or delete found no row to change: another write changed it first (a concurrency token), or it isn't the operation's scope's (row-level security hides it). Nothing was written; repeating it as it is can't help. |
| `store.unavailable` | Unavailable | 503 | yes | The store couldn't be reached, or timed out: try again. |
| `unauthenticated` | Unauthenticated | 401 | no | The call has no caller the platform can confirm: no credentials, or ones it doesn't accept. |

## A web's own

What a `Levee.Web` web answers a browser with itself, never an operation: no catalog lists them.

| Code | Kind | HTTP | Transient | What it means |
|---|---|---|---|---|
| `antiforgery.invalid` | Validation | 400 | no | A web refused a request that isn't a GET without its page's antiforgery token, or with one no longer valid (a sign-in since): reload the page. |
| `live.caller_changed` | Unauthenticated | 401 | no | A web ended a live page's stream because the browser's caller isn't the one the page was opened as: signed out, or signed in as someone else since. The page loads again as whoever is signed in now. |

## A device's sign-in

What `Levee.Client`'s `LeveeDeviceSignIn` answers the device itself, never an operation: no catalog lists them.

| Code | Kind | HTTP | Transient | What it means |
|---|---|---|---|---|
| `device.denied` | Forbidden | 403 | no | The person asked to approve a device's sign-in denied it: the device isn't signed in. |
| `device.expired` | Unauthenticated | 401 | no | A device's sign-in code expired before the person answered it: start the sign-in again. |
