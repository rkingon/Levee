---
status: built
release: 0.9.1
from: a trial
---

# The consent page and Connected apps naming a partition, not showing its key

Built: `t.PartitionNames(partition => new <YourNamePartition>(partition))` names each partition the consent page offers and
Connected apps lists. It's the app's internal read in that partition, sent as the system (`levee.identity`) for the
partitions the member belongs to as the page renders. The key stands in where the app names none, where the read fails, or
where the member has left. The key is still what the form posts. It's held at start as sign-in's operations are.

**Why:** a partition's key is often an id (a promoted guest's is its subject), which a member can't tell apart. The name
is the app's data, so it's the app's read; it runs in the partition and only for its members, so the page tells no one a
name they couldn't read themselves.
