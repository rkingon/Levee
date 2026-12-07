---
status: built
release: 0.10.0
from: a consumer
---

# Replaying a drain's rejected events

Built: the owner asks for a drain's rejections again, every one or each by its id (`dotnet levee db replay <drain>
[--event ID]...`, `LeveeSchema.ReplayRejected`), and the drain's next run delivers each as it was kept, its id and source
preserved, to the drain as it is now: what its filter no longer takes is let go, what it still can't place or its
receiver still refuses is rejected again, at rest until asked again. A replay's batch has a key of its own and is kept in
flight before it's delivered, so a lost answer's retry is the same batch; it waits for an ordinary batch in flight. The
requests are the owner's table; the drain's role takes and settles them through two functions run as the owner, so it
can neither ask nor erase a rejection nobody asked about.

**Why:** a rejected event was skipped with nothing to send it again, so an app wrote SQL on Levee's table, and an observed
one, which no rewound cursor reaches, was lost to the receiver for good. Owner-initiated, since a replay re-sends what a
receiver refused, and the drain's grants stay narrow.
