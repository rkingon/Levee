---
status: built
release: 0.10.0
from: a consumer
---

# `IRegisteredClients`, like `IApiKeys` for OAuth clients: issued and revoked in a scope's write, read on every call, pending until the hand-over, an admission at the token endpoint

Built: `IRegisteredClients` issues a client in a scope's own write, bound to that scope key whole (mode and all), limited
to the access words it's issued and to what its issuer holds (an organization's role included), its secret answered once
as the app's `[Secret]` result and kept as a SHA-256 hash in Levee's table (`levee_registered_client`). The row is the
client. Registering writes nothing of the provider's: the client is pending until its first token request presents its
secret, which hands it over (the provider's copy, made with that secret, marked with the row), and it's active once the
app's admission admits it and its activation, which locks the row, commits; only what the activation answers binds the
token. Every token request reads the row, and so does every request with one of its tokens, at the Host and at
introspection, so a client revoked stops at once and a stream it opened ends at its next recheck.
`o.SignIn.AdmitsClients(...)`, beside `Decides`, is the app's internal read in the client's own scope, asked for every
client-credentials token of a client bound to a scope (the Tool's too): a tenant suspended, a mode not served.

**Why:** the Tool registered clients as the owner, every deploy, so a tenant couldn't register its own server, and every
app that let it kept a clients table beside OpenIddict's and a hook in its token endpoint. OpenIddict's applications are
another context on the identity role, so a handler writing one could leave a usable client behind a write that rolled
back; a row in the write's own transaction can't, and a copy made from it only by a request that proves its secret needs
no secret kept or carried anywhere else. A client's token read against its row on every call is what a key already costs,
and what "revoked" has to mean for a credential a tenant hands out.

Not taken:
- **0.9.1's client registration:** a client a third party registers (a metadata document, dynamic registration) is a
  public client a member consents to, by authorization code, its token a `Caller.Delegate`'s; a scope's client is a
  confidential server bound to its scope by the tenant's write, its token by client credentials. They share the provider
  and nothing else: a scope's client id leads `lvs_`, never a third party's `lvc_`, and neither is ever taken for the other.
- **The hand-over as a job:** it would carry the secret, or a hash only Levee reads, to a process that may not compose
  sign-in at all; the client's own first request carries the one and reaches the other.
- **Pending until the secret is delivered:** the secret is delivered once, as the write's answer; one lost is a revoke and
  a new client. Handing it to a vendor is the app's job ([held](secret-handover-as-a-job.md)).
- **Deleting a revoked client's copy:** it authenticates nowhere once its row is revoked, so it's left.
- **The Tool's clients read on every call:** they keep their local validation until they expire; a registered client's
  token is told apart by the row it carries.
- **An organization's client:** a client is a partition's, registered in a scope key's write; an organization's level
  changes memberships and invitations alone ([membership at a parent's level](membership-at-a-parents-level.md)).
