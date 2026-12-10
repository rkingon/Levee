---
status: built
release: 0.12.1
from: an audit
---

# A child its converter can't read, holding back its siblings' poll

Built: a root polled per child reads nothing of a candidate row as the model maps it until the model's own query (its
query filters, then the app's `where`) has taken it, matched by the key as it's stored, in the database, and its owner,
as the database holds it, fits its root's connection. A row the query leaves out, or another owner's, is never decoded,
so one holding a value its converter refuses (a retired number's name from before the converter) holds back no sibling.
A poll's accept and back-off hold every candidate row for share before the query judges it, then take only those rows the
query still takes and whose owner still fits: a child retired or moved as its page is kept is waited for, and nothing is
kept nor its cursor moved. A row the query takes, and whose owner fits, that the converter can't read still fails the
read, as the model's own read of it would.

**Why:** which rows are children is the model's answer, so the model's mapping is owed only to the rows it names; a row
it leaves out is the app's history, not its configuration, and shouldn't stop every other child of the connection.
