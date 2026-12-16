---
bump: patch
---

## Levee
- **A job's attempt ends in its trace as its worker told the queue:** a failure after the call it dispatched (its discard
  not kept or delivered) is the attempt's outcome, not the call's earlier one; where the call's refusal or failure is why
  the attempt ended, its code, rule and fix stay.
- **A job's attempt says who it ran as and its span on every path,** a discard's included: the call it dispatches tells
  the attempt's record, its id and start kept.
