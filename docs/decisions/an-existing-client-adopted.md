---
status: built
release: 0.12.0
from: a consumer
---

# An existing client adopted: registered with the app's id and its secret's hash, for an app moving from another provider

Built: the Tool adopts a client a tenant's server already sends as a registered client of that tenant's scope key,
`LeveeOwner.AdoptClientAsync(transaction, scopeKey, id, clientId, secretSha256, access, ct)`, in the owner's transaction at
read committed. The row owns the id for good: an adopted id is the app's own (RFC 3986's unreserved characters, never a lead
of Levee's, `lv<letter>_` or `lv<letter>/`), refused if a provider application or another row holds it, and the Tool's
`LeveeIdentitySetup` refuses an id any row holds, the two taking one advisory lock through commit so they never both find it
free. The one hash format is SHA-256 of the secret's UTF-8 bytes, what Levee keeps already. A rerun with the same values keeps
the row as it is (revoked, active, included). The client is let in at once, pending until its first token, which makes the
provider's copy with the secret it presents, as any client's; its tokens name it `lvs/<client id>`, a subject no person, key,
system caller or Tool client takes (the Tool refuses ids leading `lvs/`), and Hosts from before 0.12.0 never read it.

**Why:** an app moving from another provider can't make each tenant's server take a new client id and secret on the day it
switches, and kept them in a table beside OpenIddict's until it could. A migration is the owner's work, as adopting Identity's
users and memberships is, so it's the Tool's; and an id the app chose has to be one client's alone, or a token issued to it
could be taken for another caller's, wherever the subject is kept (the audit, idempotency).

Not taken:
- **Adopting in a scope's write (`IRegisteredClients.AdoptAsync`):** no one in a tenant holds another provider's hash to hand
  to a write, and a write registering an id the app chose would let one tenant take a name another's server sends.
- **Another hash (bcrypt, PBKDF2):** a client's secret is high-entropy, so a fast hash is right and one is Levee's to keep; a
  provider that kept a slow one hands over the secret to hash, or the client is registered anew.
- **An adopted client's own id as its subject:** an app's id can be anything a subject already is (a person's id, a system
  caller's name), and the idempotency of a scope's writes is kept by subject.
