---
status: open
release: next
from: the maintainer
---

# The docs written for the agent that writes the app

Open, slotted into [0.15.0](../roadmap.md#0150): Levee's docs address a person ("you") reading the site, but the code is written by an agent reading the brief,
`levee docs`, MCP and rule messages, and a person reviews and runs what it wrote. Each page takes one shape an agent
can rely on and search: the need, what to write (its compiled snippet), what's refused and by which rule, then why.
The brief is the front door ([its ceiling](the-brief-grows-without-a-ceiling.md)), its index short and each entry
fetched by name, and `llms.txt` points there. The person gets their own page: what Levee holds so a review never needs
to check it (isolation, the audit, a send safe to repeat), what a review always checks (the policy, the domain, the
hooks), and how to read `levee check` and the audit. The README leads with what Levee is for: built for agents,
governed by architecture.

**Why:** the docs are read most by the reader they address least; an agent that finds the shape writes it, and a
person who knows what's already held reviews what isn't.
