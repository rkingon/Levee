---
status: built
release: 0.0.1-alpha.6.2
from: a consumer
---

# An app's own token, refused and exchanged again, sent twice as two billed sends nothing links

Built: `ProviderCredentialExchange`, the app's own exchange for a call's credential (a token per connection, its
connections in its own database), sent `WithCredential(exchange)`. Levee has the credential before the send, and when the
action's read answers `reply.CredentialRefused(...)`, hands the exchange the refused one, has another and sends once
more, the same bytes under the same key. The second send's record names the first, `levee_billed_send.retry_of`, read
back as `BilledSend.RetryOf`; the first's failure is `provider.credential_refused`; the second's span is tagged
`levee.provider.retry_of`. An exchange that hands back the credential refused is sent nothing more. Levee's own
client-credentials 401 resend links its pair the same way. An installation upgrades (`LeveeSchema.Upgrade`) for the
column and the writer that keeps it; alpha.6.1's writer and alpha.6's are kept, forwarding no send retried, so an instance
of either still running records through the upgrade.

Held: a replacement refused too is the call's answer, and the exchange isn't asked again within the call, which would be
a third exchange for one call; the app's cache keeps it until the next call's first send is refused, one send more than
Levee's own client credentials spend.

Declined: a `RetryOf(sendId)` the adapter sets on its own resend. The send id is Levee's, made as the send is recorded,
so the adapter would have to be handed it to hand it back, and a resend it forgot to mark, or marked against another
send, would be a link reconciliation trusts. The shape every app converges on is the one Levee already runs for its own
tokens: refused, had again, sent once more. Held inside one action call, nothing of it is the adapter's to get wrong.

**Why:** the two sends are each a request the vendor received, so they stay [two records](oauth-refresh-is-two-sends.md);
what was missing is that they're one call the app made. Reconciling them by "the first row's status was 401" reads a
pairing from a status some vendors use for other refusals, and Levee tagged its own refusal and nothing of an app's.
