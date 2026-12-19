---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# Field descriptions kept in a data dictionary, not on each member

Superseded by [field descriptions kept in one vocabulary, read by wire name](vocabulary-describes-members-by-wire-name.md): since 0.0.1-alpha.6.2 a vocabulary describes members by their wire name, LEVEE122 holding it, so no analyzer of the app's own is needed.

Held: a member's description is its own `[Description]`, which now reaches `catalog.json` (each member's
`description`) as it reaches every schema a projection shows, and whose change `levee diff` lists as never breaking. An
app that keeps a closed dictionary of fields describes each member by its term, `[property: Description(Terms.FirstName)]`
over the dictionary's `const string`s.

**Why:** whether fields come from a dictionary, and which, is the app's choice, and an attribute's constant already
says the term once, where the build and the run time both read it alike. A hook that looked members up by wire name
would be a second reading of descriptions, one from the source and one from metadata, kept in step by nothing.
