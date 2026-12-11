---
status: open
release: next
from: a consumer
---

# An access word described once, and a third-party client's provenance on its consent

Open, slotted into [0.13.0](../roadmap.md#0130): an access word is described in one line where it's declared, which the
consent page, an MCP listing and the docs each read, in place of the summaries of every operation that declares it. The
consent page says how the client became known (by its metadata document, or by dynamic registration, the two ways a
client reaches it) and that Levee hasn't verified who runs it.

**Why:** a member consenting reads a word as a list of operations' summaries, which says what the code does, not what
they're allowing, and nothing on the page tells a member that the client named itself.
