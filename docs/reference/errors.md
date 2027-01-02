# Error codes

<!-- generated from LeveeErrors, src/Levee/Result.cs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

Levee's own codes, which any operation may answer besides those it declares; a client branches on the code, at
its kind's HTTP status ([Failures](../failures.md)). A transient one may succeed if the same call is made later:
jobs and `LeveeClient` try it again.

| Code | Kind | HTTP | Transient | What it means |
|---|---|---|---|---|
| `access.beyond_issuer` | Forbidden | 403 | no | A key would get an access word its issuer lacks (what a member's roles grant, a key's own access): nothing was issued. |
| `access.not_granted` | Forbidden | 403 | no | The caller's credential (an API key, a registered client) lacks the operation's access word: nothing was read. Asked once the access policy grants the call, so it holds whatever the policy grants; a call the policy refuses is its refusal. A credential's call asking for what only a person's own session reaches (their consents, `IConsents`) is refused it too, its write rolled back. |
| `access.reserved` | Forbidden | 403 | no | A key or a client would get an access word of Levee's own operations' (under `levee.`), which no credential is issued, whoever asks: nothing was issued. |
| `access.staff_only` | Forbidden | 403 | no | A module of Levee's own declares the operation the platform's staff's alone, and the caller isn't staff, nor did the app open the operation to it (`o.BeyondStaff<TOperation>()`): nothing was read. |
| `access.unassignable` | Validation | 400 | no | A role a tenant defines would grant an access word the app doesn't let a tenant hand out (`Assignable`), or none: nothing was written. |
| `access.unknown` | Validation | 400 | no | A key would get an access word no operation declares, or none: nothing was issued. |
| `account.ended` | Conflict | 409 | no | A membership asked for a subject whose account was ended (`ICallerAccount.EndAsync`): a grant, an acceptance, a founding or the Tool's, whichever waited on the ending. Nothing was changed; the subject never comes back. |
| `account.person_only` | Forbidden | 403 | no | An account's ending (`ICallerAccount.EndAsync`, or `JudgeAsync` before it) asked for by a caller that isn't a person ending their own, signed in with their own token and sending the write themselves: a third-party client acting for them, staff, a guest, a key or a server's client, a job or a process run for them, a write sent from inside another, an assistant's or an MCP call. Nothing was changed. |
| `approval.required` | Forbidden | 403 | no | The operation is destructive, and no person approved this very call (its operation, its whole input, its caller): nothing was done. The message carries the receipt a person approves it by, where the app composes an approval. |
| `caller.unconfirmed` | Unavailable | 503 | yes | A stream's caller couldn't be rechecked (an identity lookup failed or timed out): open it again. |
| `conflict` | Conflict | 409 | no | A duplicate the store refused: what a repeated `Conflicts` write gets. |
| `credential.receipt_unavailable` | NotFound | 404 | no | No receipt here that the caller may redeem: unknown, another's, redeemed, cancelled, lapsed, or its delegate's consent withdrawn, alike. Nothing was made. |
| `effect.in_flight` | Unavailable | 503 | yes | Another run holds the effect's key: try again. |
| `effect.may_have_acted` | Conflict | 409 | no | May have acted, unseen: a discard or an operator settles it. |
| `effects.undeclared` | Forbidden | 403 | no | A write in a read-only unit of work: the contract or the handler is wrong. |
| `flag.off` | Forbidden | 403 | no | The operation is behind a flag (`GatedAttribute`) that's off for the partition it runs in: its plan doesn't turn it on, or the platform turned it off there. |
| `idempotency.invalid_key` | Validation | 400 | no | A key that isn't one (empty, over 255 characters, a control character), or any from an anonymous caller: a key is a signed-in caller's. |
| `idempotency.mismatch` | Conflict | 409 | no | The key was sent before with other input: a key names one request. |
| `idempotency.replayed` | Conflict | 409 | no | The key's request was done already, its result not kept: it carries a secret, shown once. |
| `inbound.attempts_spent` | Unavailable | 503 | yes | A vendor's delivery whose attempts were spent on failures that may pass: kept, and replayable. |
| `inbound.binding_changed` | Forbidden | 403 | no | A delivery whose connection is gone or rebound since it was accepted (reassigned, moved scope): never processed as its holder now. |
| `inbound.filter_busy` | Unavailable | 503 | yes | A read a source's filter sent past the lookups its source's filters may have running at once: the delivery is kept without the filter's decision. |
| `inbound.handed_elsewhere` | Forbidden | 403 | no | A platform-bound delivery handed to a partition after writing at the platform's level, or to another than an earlier attempt: it goes to one partition, once, so it ends refused. |
| `inbound.undecided` | Unavailable | 503 | yes | A delivery found what decides its next step undecided (no project takes the conversation): tried later, nothing recorded. |
| `inbound.unreadable` | Validation | 400 | no | A delivery whose payload isn't its source's record, or names no event: kept, not processed. |
| `input.invalid` | Validation | 400 | no | Input malformed, mistyped or missing a member, or refused by its validation; the error's fields say where. |
| `internal` | Internal | 500 | unless it repeats | The operation threw: a bug, logged under the error's trace. |
| `invitation.another_address` | Forbidden | 403 | no | An acceptance that names its invitation (`IAcceptsInvitation`, the id its email linked to) found it pending to an address the person doesn't hold: they're signed in as another account. Its message names the invited address masked; nothing was read or joined. |
| `job.deadline_passed` | Conflict | 409 | no | The job's `JobOptions.Deadline` passed: not run, and none of it that changes a vendor sent. Repeating it can't help. |
| `not_implemented` | Unavailable | 503 | yes | A generated handler not written yet. |
| `operation.answers_once` | Validation | 400 | no | An operation that answers once, subscribed to: send it. |
| `operation.cancelled` | Unavailable | 503 | yes | The caller cancelled before the end: rolled back. What `IOperationOutcome` is told. |
| `operation.streams` | Validation | 400 | no | A subscription, sent: subscribe to it. |
| `operation.unknown` | NotFound | 404 | no | No such operation in the catalog, or none a client may call. |
| `platform.unreachable` | Unavailable | 503 | yes | A client couldn't reach the platform, or what answered wasn't it (a proxy's error page): try again. |
| `provider.consent_discontinued` | Conflict | 409 | no | A pending consent confirmed as continuing a consent (`ConfirmContinuingAsync`) that isn't the one standing: the connection disconnected or its grant retired, never consented to, or another consent standing. Nothing was confirmed, and the pending consent still waits: confirm it without the continuation, its poll cursors starting afresh, or reject it. |
| `provider.consent_required` | Forbidden | 403 | no | The connection's OAuth grant can't be sent with: never consented to, disconnected, or spent (the vendor refused its refresh token, or a refresh may have reached it with no answer that could be kept). Nothing was sent, and nothing helps until the user consents again. |
| `provider.consent_superseded` | Conflict | 409 | no | A consent overtaken: its code delivered before (a callback twice), or the connection's consent changed while it, or a send under the one before, was under way. Nothing was exchanged or sent under the other; what stands is the other's. |
| `provider.consent_unknown` | NotFound | 404 | no | No attempt of the caller's, begun in this scope for this provider, waits for that consent's callback: never begun, finished already, ended, begun again since, disconnected, or another's. Nothing was spent; the user begins again. |
| `provider.credential_refused` | Forbidden | 403 | no | A vendor refused the call's credential (revoked, disabled, refused again once had afresh): nothing helps until the platform fixes the connection's credential. |
| `provider.credential_unavailable` | Unavailable | 503 | yes | The key ring's store (or its KMS) didn't answer for the sealed credential's key: nothing was sent; try again once it answers. |
| `provider.credential_unreadable` | Forbidden | 403 | no | The sealed credential doesn't open under its own row (copied, altered, its key gone from the ring), or lacks or can't carry a member the send needs: nothing was sent; nothing helps until the tenant enters it again. |
| `provider.destination_refused` | Forbidden | 403 | no | A tenant's endpoint resolved, as the send connected, to an address a tenant may not reach (loopback, private, link-local, cloud metadata): nothing was sent; nothing helps until it points elsewhere. |
| `provider.endpoint_refused` | Validation | 400 | no | A tenant's endpoint URL (`TenantEndpoint.Of(url)`) the platform won't send to (not https, user info or a fragment, an IP literal a tenant may not reach): the tenant gives another. |
| `provider.rate_limited` | Unavailable | 503 | yes | A vendor's rate limit (429): try again after `RetryAfter`, when it said. |
| `provider.request_too_large` | Validation | 400 | no | A document's body (`ProviderContent`) larger than its provider holds for a call (`ProviderOptions.MaxRequestBytes`): nothing was recorded or sent, and repeating it can't help. |
| `provider.unavailable` | Unavailable | 503 | yes | A vendor unreachable, never had the request whole (408), failed (5xx) or too slow: try again, after `RetryAfter` when it said. Every vendor action is safe to send again, by nature or by its key. |
| `provider.unexpected_response` | Conflict | 409 | no | A vendor answered outside its contract (a status its action doesn't read, a body not its record): repeating can't help. |
| `quota.exceeded` | Unavailable | 429 | yes | The operation's `QuotaAttribute` is spent this window: try again after `RetryAfter`. 429 over HTTP: the caller's own rate, not the platform down. |
| `role.at_parent` | Conflict | 409 | no | A role defined from a partition's write where the partition is under a parent, whose roles are defined at its level: nothing was written. |
| `role.held` | Conflict | 409 | no | A role a tenant defined removed while a member it reaches holds it, or a pending invitation there names it: nothing was written. |
| `role.taken` | Conflict | 409 | no | A role a tenant defines named as another role its home has already: nothing was written. |
| `role.unknown` | Validation | 400 | no | A role a tenant defined (`TenantRole`) asked for where it isn't one: not homed at the partition or its parent, or at the parent's level not the parent's, or deleted; or an invitation accepted that names such a role, which stays pending. Nothing was written. |
| `scope.caller` | Forbidden | 403 | no | A caller-scoped operation's caller carries no scope. |
| `scope.ended` | Forbidden | 403 | no | The partition was ended (`IMemberships.EndAsync`): nothing in it is read or written from then on, in any scope of it, by any caller; and the write that ended it grants, invites and issues nothing after. Its key never comes back. A job or a process of it ends with it, never attempted again. |
| `scope.guest` | Forbidden | 403 | no | An `IGuestPrincipal`'s work beyond its own partition and what's in no one's: nothing was read, whatever the access policy grants. |
| `scope.holder` | Forbidden | 403 | no | A holder where none may be: a caller held to one (`IHeldPrincipal`) outside its own scope's key or reaching every holder (`Any`), an input naming one (`IHeldOperation`) sent by anyone but the platform, or named outside a partition; or a stream's caller now holding another. Nothing was read. |
| `scope.last_owner` | Conflict | 409 | no | It would leave no holder of the top role (the first `LeveeOptions.Membership` declares), in a partition or at a parent's level: a change that takes it from its last holder, revoking them included, or a lesser role granted where no one holds it yet. Nothing was written. |
| `scope.member` | Forbidden | 403 | no | An `IMemberPrincipal`'s work for a partition it isn't a member of as the unit of work opened: nothing was read. |
| `scope.missing` | Validation | 400 | no | An input-scoped operation's scope key is missing or blank. |
| `scope.parent` | Forbidden | 403 | no | An `IParentScopedPrincipal`'s work for a partition not under its parent as the unit of work opened, or where no parent holds it: nothing was read. Or a call counted by its parent's quota (`Parent`) where it runs under none: nothing was counted, and its handler didn't run. |
| `scope.parent_held` | Conflict | 409 | no | A parent's ending (`IMemberships.EndParentAsync`) refused while something Levee can't end with it still holds it: a partition under it whose only holder of the top role is the parent's, or a credential receipt still open for a client at it. Nothing was changed. |
| `scope.partition_held` | Conflict | 409 | no | A partition's ending (`IMemberships.EndAsync`) refused while something Levee can't end with it still holds it: the partition is under a parent, or a module keeping rows of it refuses (a credential receipt still open). Nothing was changed. |
| `scope.role` | Forbidden | 403 | no | None of the member's roles grants the access (`LeveeOptions.Membership`): nothing was read. |
| `scope.taken` | Conflict | 409 | no | A founding write (`Joins = Join.Found`) for a partition with a member or an audited write: nothing was read or written. |
| `scope.undeclared` | Forbidden | 403 | no | No scope declared, or several: the contract is wrong (LEVEE106). |
| `scope.uninvited` | Forbidden | 403 | no | An acceptance (`Joins = Join.Invited`) no pending invitation to the person's verified addresses matches (none, expired, revoked, declined, accepted): nothing was read. |
| `scope.violation` | Forbidden | 403 | no | A write outside the unit of work's scope. |
| `staff.connection_queued` | Forbidden | 403 | no | A client staff connected asked for work that runs later (a job): nothing was queued. A staff connection is held to its consent and its grant as each call is made, and queued work would run where neither is read. |
| `store.constraint` | Conflict | 409 | no | A check, foreign key or trigger refused the change: repeating it can't help. |
| `store.contention` | Unavailable | 503 | yes | Transactions collided (a serialization failure, a deadlock, a lock waited on past its bound): try again. |
| `store.invalid_value` | Validation | 400 | no | A value its column's type refuses (not of the type, as a scope key not the policy's uuid; out of range; too long). SQL's other data exceptions are the query's bug. |
| `store.stale` | Conflict | 409 | no | An update or delete found no row: changed first (a concurrency token), or hidden from the scope by row-level security. Nothing was written; repeating it as is can't help. |
| `store.unavailable` | Unavailable | 503 | yes | The store unreachable, or timed out: try again. |
| `stream.credential_expired` | Unavailable | 503 | yes | The access token a stream opened with expired, and nothing it was issued under ended: open it again with a fresh one, from the last position it handed where it resumes. |
| `stream.view_changed` | Unavailable | 503 | yes | A resumable stream's caller now sees another view of it than it opened with (another role where it reads): open it again, which reads what is whole, the reader told to discard what it holds. |
| `unauthenticated` | Unauthenticated | 401 | no | No credentials, or ones the platform doesn't accept. |
| `webhooks.event_unknown` | Validation | 400 | no | An endpoint subscribed to an event name the catalog doesn't publish to a tenant: no write operation's event, nor an event the app declares (`[ProductEvent]`). Nothing was subscribed. |

## A web's own

A `Levee.Web` web's own answers to a browser, never an operation's: no catalog lists them.

| Code | Kind | HTTP | Transient | What it means |
|---|---|---|---|---|
| `antiforgery.invalid` | Validation | 400 | no | A request other than a GET without its page's antiforgery token, or with a stale one (a sign-in since): reload the page. |
| `guest.key_missing` | Validation | 400 | no | The request that would start a guest carries no key of its form's (`<GuestKey />`, or an `HxForm`'s), or no antiforgery cookie to tie it to its browser: nothing was made, since a resubmission couldn't be told from a second visitor. |
| `guest.refused` | Forbidden | 403 | no | The provider refused the visitor a guest: the app's sign-in decision, or its attestation, said no. |
| `guest.too_many` | Unavailable | 429 | yes | The visitor's address started its hour's guests already (the provider's `GuestsPerAddressPerHour`): try again after `RetryAfter`. 429 over HTTP: the visitor's own rate, not the provider down. |
| `guest.unavailable` | Unavailable | 503 | yes | The provider couldn't make the visitor a guest just now (out of reach, failing, or its decision unanswered), or the guest an earlier try made is back in the browser with its token's refresh unanswered: try again. A start that just reserved its guest's credential and may be sent again (never a try sent again already, nor one sent before a sign-out), answered by `LeveeResults.Failure`, is a 307 instead, sending the form again once with its query marked `levee_reserved`. |
| `live.caller_changed` | Unauthenticated | 401 | no | A live page's stream ended: the browser's caller changed (signed out, or in as another). The page loads again as whoever is signed in. |
| `session.unavailable` | Unavailable | 503 | yes | The session's token expired and the provider couldn't refresh it just now (out of reach, failing, or a guest's merge undecided): the session is kept until its own end, and the next request asks again. |
| `sign_in.address_invalid` | Validation | 400 | no | The address a first-party sign-in is asked to send a code to is neither an email nor a phone number (`+` and 8 to 15 digits), or its kind of code isn't one the provider sends: nothing was sent. |
| `sign_in.code_expired` | Validation | 400 | no | No code is live for this browser's challenge: it expired, was used, its tries are spent, or none was asked for in this browser. Fix: send a new code (`SendSignInCodeAsync`); no wait makes this one work again. |
| `sign_in.code_wrong` | Validation | 400 | no | The code isn't the one live for this browser's challenge (mistyped, or a newer send replaced it): try it again (a few tries a challenge), or send a new one. |
| `sign_in.elsewhere` | Forbidden | 403 | no | The address signs in at the provider (routed to an external login): send the browser to the web's sign-in, which goes there. Nothing was sent or spent. |
| `sign_in.guest_moved` | Conflict | 409 | no | The browser's guest went to the person an earlier sign-in on this browser proved: sign in as them, or sign out. No one was signed in over it. |
| `sign_in.guest_refused` | Forbidden | 403 | no | The app's `Guests(...)` operation refused to move the guest's work to the person: no one was signed in, and the guest is kept. |
| `sign_in.refused` | Forbidden | 403 | no | The provider refused the sign-in: the app's sign-in decision said no, the account can't sign in (locked out, or the address isn't one it signs in by), or the web isn't a first-party client. No one was signed in; a guest the browser held by its claim alone, given back as the code was asked for, is the browser's again, its cookie and the page's token with it. |
| `sign_in.session_changed` | Conflict | 409 | no | The browser's session changed since its code was sent (signed out, or another guest or person since): no one was signed in here. Send a new code from where the browser is now: a change seen only as the session was written finds the verification spent already, the tokens it issued asked to be revoked. |
| `sign_in.signed_in` | Conflict | 409 | no | Someone is signed in on this browser already: sign them out first. Nothing was redeemed. |
| `sign_in.too_many` | Unavailable | 429 | yes | The visitor's address asked for its hour's challenges: try again after `RetryAfter`. 429 over HTTP: the visitor's own rate. (A code whose tries are spent is `SignInCodeExpired`: a new code, not a wait.) |
| `sign_in.unavailable` | Unavailable | 503 | yes | The provider couldn't be asked, or couldn't answer just now (its decision unanswered, a guest's move unsettled): try again. |
| `sign_in.uninvited` | Forbidden | 403 | no | Sign-in is invite-only (`o.SignIn.InviteOnly()`) and the address just proved has no account, and no pending invitation names it: no account was made. Sign in with the address the invitation was sent to. |
| `sign_in.verification_invalid` | Validation | 400 | no | The verification is spent, expired, another browser's or another client's: verify the address again. Nothing was signed in. |

## A device's sign-in

`Levee.Client`'s `LeveeDeviceSignIn` answers to the device, never an operation's: no catalog lists them.

| Code | Kind | HTTP | Transient | What it means |
|---|---|---|---|---|
| `device.denied` | Forbidden | 403 | no | The person denied the device's sign-in: it isn't signed in. |
| `device.expired` | Unauthenticated | 401 | no | The sign-in code expired unanswered: start the sign-in again. |
