---
status: built
release: 0.9.0
from: a trial
---

# A delivery whose record didn't read is lost, even when the same event comes again

A delivery whose payload doesn't read as the source's record is logged at `Warning` (its source, event id and what didn't
read, never a value), kept rejected, and taken over by a later copy of the same event (the vendor's retry, a poll's), which
is verified as any arrival is and processed afresh, counted on the delivery as `Reopened`. A copy that still doesn't read
is rejected again; a copy of a delivery that ended any other way is its duplicate. The record's naming is the source's
`o.Naming`, or a member's `[JsonPropertyName]`.

**Why:** a rejected delivery never ran its hook, so nothing it did is repeated by processing a copy, and the cause is most
often the app's own mapping, fixed by a deploy; a rejection that kept every later copy a duplicate lost the event to it.
