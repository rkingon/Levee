---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A web crashed before it listened under `dotnet levee dev`, and the only clue was a build path in its log

Built: what fails before it listens is reported at once, naming the project, its exit code (and the HRESULT in hex, when
it's one) and its last 20 lines together (an exception's frames left out, so its message stays in), with a `Fix:`. An
app under its watch that exits before it listened, or whose build fails, leaves the rest running: the watch builds and
starts it again on the save that fixes it. A `dotnet watch` that itself ends before its process listened stops the
rest, and `dev` exits with its code: nothing would start it again, and the list of where each listens would never
come. One that ends after it listened is said, and the rest go on, as before.

**Why:** three processes' lines interleave, and the line that says why one died scrolls past among the others'. Stopping
everything on a crash under a watch would throw away the loop that recovers from it.
