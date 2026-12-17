---
bump: patch
---

## Levee.Identity.Host
- **A credential a staff connection asked for is taken under its grant held:** the staff grant behind the connection is held
  in the credential's own transaction to its commit (`levee_staff_hold`), as an approval's spend holds it: a revocation of the
  grant commits before the credential is read, which then takes nothing, or after its write, never between.
- **A call holding its connection takes one of the provider store's connections:** the consent is read on the connection that
  holds it, and a call its handler sends through the same connection reads its sender's hold, so neither waits on the
  identity login's pool or its admission, even at its least ceiling with a revocation waiting.
- **A destructive call whose connection no longer holds is answered `unauthenticated`:** revoked (its consent or its grant)
  before the call's approval is spent or kept, the call is answered as its revoked credential is, and nothing is kept on the
  Approvals page for a connection no one can call through again.

## Levee.Identity
- **`levee_staff_hold(uuid, text)`:** what an approval's spend and a credential's redemption hold the staff grant by, in the
  identity module's schema 2 (unreleased, amended: a database a 0.18 preview Tool installed runs the Tool again).

## Levee.Oxbow
- **A client staff connected is refused its enqueue or its process's start before what it asks is judged:** the refusal is
  the call's whatever its handler catches, a mistake staff's own session would be refused for included (a destructive
  operation enqueued, a process given a deadline).
