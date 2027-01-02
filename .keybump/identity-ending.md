---
bump: minor
---

## Levee.Identity
- **An account's ending, recorded in the app's own transaction** (internal, for the account's deletion this release
  builds on): Levee's function `levee_identity_account_end`, the person's own call alone, writes it into sign-in's store
  once the provider proves, by a fresh nonce it wrote, that the app's transaction reaches the store it does; a store of
  the same names elsewhere, or a copy, is refused, nothing changed. An address staff grant bound to the person is revoked
  with it (never unbound, so the address's next account claims nothing), a domain grant loses only their link, and staff's
  match refuses an ended account, read with the subject held shared. The ending takes the subject polled, never queued,
  as a partition's fence does (`store.contention` after ten seconds). The module's schema is version 5.

## Levee.Identity.Host
- **An account ended is refused everywhere from its ending's commit**: every token of it as it's used (a person's with no
  sign-in of its own included, which now reads whether its account ended), a stream at its next recheck, introspection, a
  code's or refresh token's redemption, a web's recorded refresh answered again, the provider's cookie and every page and
  sign-in it reaches. A client's own token is unaffected. Its finisher erases the rest (its user, authorizations, tokens,
  consent requests, the codes and verifications sent to its addresses, but a spent one its vendor checked, kept until the
  sweep's hour as what refuses its reference again), taking the subject polled as the ending does, run
  again by the provider's sweep until nothing is left, and a sign-up at its address runs it first and is a new account.
- **A token bound to a partition is held to it** as it's used, at introspection and at its stream's recheck; at the token
  endpoint it's refused without ending the consent it came from.
- **Sign-in's store gains `identity.levee_account_endings` and `identity.levee_store_proofs`**
  (`20270101000000_AccountEndings`), which a Host of this release needs before it starts; readiness asks the identity role's
  grants on them, and DELETE on codes, challenges, consent requests and staff choices, always.

## Docs
- **What's immediate when an account ends** in the sign-in guide, and the sweep's finisher
  ([Revoking, and what's immediate](docs/sign-in.md#revoking-and-whats-immediate)).
