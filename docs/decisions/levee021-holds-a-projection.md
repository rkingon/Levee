---
status: built
release: 0.0.1-alpha.3.2
from: a trial
---

# LEVEE021 holds a Projection

LEVEE021 refuses a principal made or held in a Projection: a Projection's caller is a delegate where the app composes (a
link's token turned into a principal for what it opens). Built as a refusal in a fix release, since it makes the
analyzer do what the docs promised.

**Why:** The README and the rule's page said a Projection makes no principal, and the analyzer never checked, so an
agent following the docs passed an anonymous principal with the token in the input.
