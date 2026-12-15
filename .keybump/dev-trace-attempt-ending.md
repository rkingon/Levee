---
bump: patch
---

## Levee
- **A job's attempt ends in its trace as the queue was told: done, ended for good, put back, failed or stopped:** one
  refused and put back as its discard waited is no refusal yet; one whose discard was delivered is the refusal.
- **An attempt that resumes a pending discard runs as its caller in its trace,** as every attempt is once its caller is
  restored; the discard is still a call of its own.
