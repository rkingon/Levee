---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# Field descriptions kept in a data dictionary, not on each member

Built: `[assembly: Vocabulary(typeof(Terms))]` in a Contracts project names its data dictionary, a static class whose
`const string` fields are wire names, each with its `[Description]`. A member with no `[Description]` of its own is
described by its wire name's term: the generator writes it into `catalog.json` (each member's `description`, its own
`[Description]` first), and `LeveeJson.Schema` into every schema a projection shows (MCP's tools, `/ops`). `levee diff`
lists a description's change as never breaking.

**Why:** an app that holds its fields to a closed vocabulary keeps each description once, with the term, and forbids it
on the member; its descriptions then reached neither the catalog nor an agent's tool schema. Whether fields come from a
dictionary is the app's choice, so the hook is where the dictionary is named, read the same way by the build and at run
time; Levee doesn't hold a member to being one of its terms. Member descriptions weren't in `catalog.json` at all, so
they're there now whichever way they're written, and a description changes nothing on the wire, so its change strands
no one.
