---
status: open
release: next
from: the maintainer
---

# Levee's tests held to what the code promises

Open, slotted into [0.12.0](../roadmap.md#0120): each shape a flaky test took is fixed everywhere it's written, and a
check in the test projects refuses it where one can see it:

- **Real time in place of a controlled clock:** a margin of wall-clock time a test waits out (a live answer, the window
  in which an act runs at most once, a held connection's wait, a cancelled job) becomes time the test moves.
- **Observation across the process:** a listener that sees every test's spans, not only its own, is scoped to the test.
- **A substring matched in random data:** a value looked for in text full of random hex is matched whole.
- **An order the code doesn't promise:** an assertion on an order nothing guarantees asserts only the order the code
  promises, or none.

The CLI's suite (about 15 minutes, most of it building scaffolds) and the integration suite (about 6.5 minutes per
Postgres version) are made faster, and the repository gets its own local test infrastructure, so runs made in parallel
neither starve nor stop each other.

**Why:** all but one of the flakes 0.11.0 found were bugs in the test, not in Levee, and each cost a re-run and a
diagnosis; a suite that fails for its own reasons teaches whoever runs it to re-run rather than read.
