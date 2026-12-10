---
status: built
release: 0.12.0
from: a consumer
---

# A client pending until the app's hand-over write, its secret delivered out of band before it's let in

Built: `IRegisteredClients.IssueForHandOverAsync(id, access, ct)` issues a client whose secret is answered once, as any
client's, and refuses its token requests (`unauthorized_client`, after its secret is checked, so a wrong one learns nothing)
until the app's own write, `HandOverAsync(id, ct)`, lets it in once the secret is where its server reads it (a secrets
manager, a vault). The row tells the two apart: `handed_over_at` (when it was let in, `RegisteredClient.HandedOverAt`) and
`activated_at` (its first token, `ActivatedAt`); its `State` is `AwaitingHandOver` until then. Activation requires the
hand-over under the row's lock, so the two can't race, and nothing is made at the provider before it. A client issued with
`IssueAsync`, and every client registered before 0.12.0, was let in as it was issued: the upgrade fills `handed_over_at` from
`issued_at` in the step that adds it, so a rerun lets in no held one, and a `RegisteredClient` built with the old constructor
is let in as issued. Hosts from before 0.12.0 never see a held client.

**Why:** 0.10.0 took a client's first token as its hand-over, so a client was usable as soon as its write committed, before
its secret had reached the vault its server reads, and an app that delivered it out of band had no moment to say "now". The
app's own write is that moment, in its own transaction; first use stays the client's.

Not taken:
- **The hand-over as Levee's job:** what "delivered" means (a vault's write confirmed, an operator's approval) is the app's;
  Levee holds the client until the app says so.
