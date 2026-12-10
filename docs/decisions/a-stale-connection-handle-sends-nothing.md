---
status: built
release: 0.12.0
from: an audit
---

# A connection's handle loaded before its grant changed sends nothing

Built: a row removed, or given another grant, retires the grant it named in that write's own transaction, by a trigger
`HoldAggregates` puts on every table mapping an `OAuthGrant` (`levee_oauth_grant_retire`, after every update and delete,
comparing the row's final grant). Retired is recorded by connection whatever the provider, and every writer checks it once
it holds the grant's ledger row: a stale consent takes no turn and spends its code (`provider.consent_superseded`), a stale
send is `provider.consent_required`, or `provider.consent_superseded` for a call already holding the consent, a consent begun
before keeps nothing after, and a disconnect never makes it consentable again. The writers' signatures are unchanged, so a
0.11.0 node is fenced too.

Not taken: proving in each writer that the row still names the grant. The writer is the owner's, which may bypass row-level
security, and the column would be the caller's to name; the trigger reads both from the model, as the owner installs it.

**Why:** 0.11.0 fenced a handle loaded before a disconnect, but an operation that loaded the row before another removed it or
replaced its grant could still consent with that handle and send, and a platform's removal disconnects nothing at all
([its consent](a-users-consent-exchanged-and-its-grant-kept.md)). A grant its row no longer names is a token sent for a
connection that's gone.
