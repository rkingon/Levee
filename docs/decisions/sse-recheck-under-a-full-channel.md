---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The SSE recheck holds against a producer that keeps the channel full; a subscription can't be enqueued as a job

The recheck runs on time however busy the stream, and enqueuing a subscription as a job is refused.

**Why:** Found in a code review. A busy stream would put off its recheck as long as it stayed busy; a subscription
enqueued would be cancelled by the worker, unrun.
