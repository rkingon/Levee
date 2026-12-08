---
bump: patch
---

## Repository
- **A process cancelled mid-write is seen cancelled wherever it hears its token:** the cancel commits once the step's
  write does, so a run can hear it while that step's result is still being recorded, before its wait between writes;
  `JobCancelTests`' mid-write case asserted it was heard only in that wait, and failed now and then under load. Levee
  kept its promise each time: the cancel waited for the write, and the run ended cancelled without sending its second.
