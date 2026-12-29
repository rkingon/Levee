---
bump: minor
---

## Upgrading
- **Edit a client's access only once every Host runs 0.29.0, and after the owner has run this release's `LeveeSchema.Modules`
  (API access' version 5) and the grants.** A 0.28 Host refuses a changed client's token requests (`invalid_client`), and
  refuses every token of a client a word was taken from, rather than honor a word the app took away. Clients never changed
  work on 0.28 and 0.29 Hosts alike.
- **The owner's module install can lose a deadlock to a credential write running on a 0.28 Host** (it takes the receipts,
  then the leads, which such a write takes the other way round): Postgres aborts one side. Rerun the install whole if it's the
  one aborted (it's idempotent); a request aborted answers `contention`, and its client retries.

## Levee
- **`IRegisteredClients.ChangeAccessAsync(id, add, remove, ct)` and `ChangeAccessAsync(CredentialTarget, id, add, remove, ct)`:**
  a client's access words changed in place, its secret kept. Words to add and to remove, never a whole set; only the added
  ones are held to the caller (`access.unknown`, `access.reserved`, `access.beyond_issuer`); `input.invalid` for a change
  naming no word, a word both ways, or leaving none; `false` where there's no such client unrevoked. A removal stops every
  token the client holds at once (the Host, introspection, a stream at its recheck); an addition arrives with its next token
  ([A client's access changed](docs/sign-in.md#a-clients-access-changed)).

## Levee.Admin.Contracts
- **`levee.clients.change_access` (`ChangeClientAccess`):** staff change a client's words at a scope key or an organization;
  destructive, so a person approves the very call, and it answers no receipt. Its `Add` is marked `[HandsOutAccess]`, so a
  staff connection lacking a word it adds is challenged for it, as the issuances are; a removal hands nothing out.

## Levee.ApiAccess
- **API access' schema version 5:** a client's access generation, raised by each removal, and the words an adoption made it
  with, which `LeveeOwner.AdoptClientAsync`'s rerun now compares, so it keeps a change made since. Every write of a key or a
  client takes the receipts first, then the leads, as the module's install and an organization's ending do, so a platform
  write composing several (a revoke, a change, a receipt) waits for an ending, or the ending for it. A write that reads a
  credential table (a list) before it changes one can still meet the owner's install in a deadlock Postgres breaks: rerun
  whichever side it aborted.

## Levee.Identity.Host
- **A registered client's token carries the generation of its access it was issued at**, and is refused once a word is
  removed from the client. A token request activates the client only while it holds the words and generation its admission
  was asked against, asking again (three tries, then `temporarily_unavailable`) if a change committed meanwhile. The
  provider's copy is brought to exactly the client's words, a word removed included.
