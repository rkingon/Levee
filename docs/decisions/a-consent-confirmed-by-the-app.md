---
status: built
release: next
from: a consumer
---

# A consent the app confirms before it's sent

Built: `AuthorizationCode<T>.FinishPendingAsync(callback)` finishes a consent as `FinishAsync` does (the attempt taken, its
code spent once and exchanged) and keeps what the vendor answered beside the consent that stands, which goes on being sent
and refreshed. Nothing is sent under the new one but its one read of who consented: the provider's action marked
`[ProviderAction(..., Acts.Reads, ReadsWhoConsented = true)]` (one such action among the grant's provider and those sharing
it), sent `ProviderCredential.Pending(pending)`, once, as one handoff to the wire, never again after a 401, from the
operation that finished it. The app then confirms it, `ConfirmAsync(pending)`, in the callback operation's own
transaction, so it commits or rolls back with what the app wrote of it, and answers its `ConsentGeneration`; or rejects it,
`RejectAsync(pending)`, beside that transaction, so it's forgotten whatever the operation answers after. Confirmed, it's the
one sent, and every send and refresh under the one before is fenced; rejected, rolled back, superseded by a newer consent,
past its attempt's lifetime, or ended with the consent before by a disconnect or the row retired, it's never sent, and a
late decision on it touches nothing. Levee's jobs and `LeveeSchema.SweepExpiredKeys` forget one no one decided on, and
attempts past their lifetime, which nothing swept before. The pending consent names its row (`Connection`), the generation
it becomes (`Generation`) and the scopes the vendor said it granted (`Scopes`, its token answer's `scope`).

A grant's generation is a count of its own, of that very grant (its provider, its row, and the grant as `OAuthGrant.New()`
made it), which grows with each consent and each disconnect: `ConsentGeneration`, kept by its text (`ToString`, `Parse`),
read without opening anything by `AuthorizationCode<T>.GenerationAsync(grant)`, and sent under by
`ProviderCredential.Granted(grant, generation)`, which sends nothing once another consent stands.

**Why:** a consent may reach a vendor account the app didn't mean (another of the member's accounts, one an agent mustn't
use), and an app that kept the grant first and checked the account after had already sent under it: a send, a poll or a
tool could act on that account in the meantime, and the consent before was gone. A store decision that never hands a
pending token to a send makes the wait hold by construction, and a confirm in the app's own transaction makes the account
it recorded and the consent it sends under one commit. Opt-in: `FinishAsync` keeps what it got at once, as before; a
person's consent for a holder is finished pending alone ([its decision](a-person-consents-for-a-holders-grant.md)).
