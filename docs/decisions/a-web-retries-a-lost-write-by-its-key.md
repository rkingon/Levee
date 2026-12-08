---
status: built
release: 0.11.0
from: a consumer
---

# `LeveeClient.SendAsync` taking an idempotency key

Built: `LeveeClient.SendAsync(operation, key, ct)` sends a write under the caller's key, as `Idempotency-Key`, on every
attempt of its own retries, so a caller that resends a write whose answer was lost gets the first one's. A key the
client can't send intact (1 to 255 visible ASCII characters) or one given to a client with `IdempotencyKeys` off, whose
callers don't sign in, is `idempotency.invalid_key` before it's sent, as the platform refuses an anonymous caller's.
A web writes none of it: `HxForm` carries a key, fresh as it's shown and kept across its own 422, and a signed-in
visitor's post sends its writes under it (a second write of one operation in the post, the key numbered), so the form
sent again gets the first answer. A button (`HxButton`) carries none: pressed again, a versioned action is a stale
version and an unversioned one is done again.

**Why:** each `SendAsync` minted its own key, kept only across its own retries, so a web resending a form whose answer
was lost sent the write under another key: written twice, or the operation's conflict where the form carried its id.
The form's key is applied by `Levee.Web` rather than passed by the post fragment, so no post can leave it out. A button
is re-rendered by its region's pushes, so a key of its own would change between a lost answer and the press again, and
one derived from what it sends would answer a deliberate second press with the first.
