---
status: built
release: 0.17.2
from: the maintainer
---

# A ledger key of any length

0.17.1 keyed the idempotency keys by their scope, subject, operation, key and holder's key, and the once markers by
their scope, holder's key, reach, effect and key, each part whole but the holder in one index entry. A key whose parts
passed Postgres's 2,704-byte entry together (after compression) failed the write that claimed it (`54000`), a long
subject or holder beside its key among them; and a 0.17.0 key at the limit, beside a holder of 32 bytes or more that
compressed below 32 in its entry, refused 0.17.1's upgrade
([a holder of any length](a-holder-of-any-length-in-the-ledgers.md)).

Built: each ledger is keyed by `ledger_key` alone, `levee_ledger_key` of the five parts: the SHA-256 of each part's own
SHA-256 in turn, a null part (the platform's scope) apart from any text, so 32 bytes hold a key of any length and no two
keys meet by moving text from one part to the next. A trigger keeps it from the row, so no writer sets one that isn't
its row's, and every writer still compares the key whole: a row of another key under the same `ledger_key` is refused as
the statement's error, never claimed, read, replayed or removed, the writer's policies or its own comparison refusing
one of another scope. The writers' signatures and answers are 0.17.0's, so 0.17.0 and 0.17.1 Hosts keep working through
the upgrade and after it.

**Why:** the parts are the app's to name, an `Idempotency-Key` its caller's (1 to 255 characters over HTTP), and a
ledger's key Levee's to hold; a bounded key per part would still sum past the entry. The upgrade rebuilds 0.17.0's and
0.17.1's keys as this one directly, so a 0.17.0 key 0.17.1 couldn't upgrade is kept, and fills the column by an update,
not a rewrite of the table, which a transaction whose snapshot predates it would read as empty
([From 0.17.1 to 0.17.2](../deploying.md#from-0171-to-0172)).
