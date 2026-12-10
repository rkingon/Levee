---
status: held
release: next
from: an audit
---

# A child its converter can't read, holding back its siblings' poll

Held for 0.12.1: a root polled per child reads each candidate child's key, name and age through the model's mapping
before the model's query (its filters, then the app's `where`) has said which children there are, so a row the query
would leave out (a retired number) holding a value its converter refuses (a name from before the converter) throws as
it's read, and the poll of every child of that root stops with it, until the row is changed.

**Why held:** the fix reorders the read under its lock: the model's query decides which rows are children first, and
only those are converted and locked, with the transaction's ownership checks kept as they are. That's a rewrite of the
read three rounds of this release have already reshaped, not a gate's change. Until then a child row the converter
can't read is the app's to correct (or to remove), whatever the query makes of it.
