---
status: built
release: 0.17.1
from: the maintainer
---

# A holder of any length in the ledgers' keys

0.17.0 kept the holder whole in the idempotency keys' primary key and the once markers' unique key, so a holder whose
index entry passed Postgres's 2,704 bytes (after compression) failed the write that claimed its key, and
[Operations](../operations.md#known-limits) said to make a holder an id, never a document.

Built: each ledger keys the holder by `holder_key` (`levee_holder_key(holder)`): its bytes in the database's encoding
while under 32 of them, its SHA-256 from 32 on. A trigger keeps it from the holder, so no writer sets one that isn't its holder's, and every
writer still compares the holder whole: a row of another holder under the same key (two long holders of one SHA-256) is
neither claimed nor read, refused as the statement's error. The writers' signatures and answers are 0.17.0's, so a 0.17.0
Host keeps working through the upgrade and after it.

**Why:** a holder is the app's to name, and a ledger's key is Levee's to hold. A digest of every holder would have grown
each unheld and short-held key by 32 bytes, so a key 0.17.0 kept at the limit could no longer be upgraded or claimed
again; a short holder kept as its bytes takes the room it took. The upgrade fills the column by an update, not a rewrite
of the table, which a transaction whose snapshot predates it would read as empty.

**Not covered:** a 0.17.0 key at the limit whose holder of 32 bytes or more compressed below 32 bytes in its entry: its
SHA-256 takes a few bytes more, so its claim, which 0.17.0 took, is refused after the upgrade, and the upgrade refuses, as one transaction, changing nothing, until the row is gone:
swept once its lifetime ends (a key held for a process, or a once marker pending, may keep it), or deleted by the owner
([From 0.17.0 to 0.17.1](../deploying.md#from-0170-to-0171)). 0.17.2 keys each ledger by its whole key's SHA-256, which
keeps it ([a ledger key of any length](a-ledger-key-of-any-length.md)).
