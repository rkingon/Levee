---
bump: minor
---

## Levee.Client
- **`SendAsync(operation, key, ct)` sends a write under the caller's own idempotency key**, kept across its retries, so
  a write resent after its answer was lost gets the first one's. A key a header can't carry intact, or any key on a
  client with `IdempotencyKeys` off, is `idempotency.invalid_key` before it's sent.

## Levee.Web
- **A form sent again after its answer was lost gets the first answer:** `HxForm` carries an idempotency key, kept
  across its own 422, and a signed-in visitor's post sends its writes under it, with no change to the post fragment.

## Docs
- [Clients](docs/clients.md#a-typed-client) says what a caller's key answers and refuses;
  [Failures and 422](docs/web.md#failures-and-422) what a form sent twice gets, and a button's.
