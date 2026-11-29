---
status: declined
release: 0.0.1-alpha.4
from: an audit
---

# When a listener's failure is .NET's

Documented rather than worked around.

**Why:** An `ActivityListener` whose `ShouldListenTo` throws breaks making every `ActivitySource` in the process,
Levee's shipped `Dispatcher.Source` with every library's: that's .NET's behaviour, and the source is public API.
