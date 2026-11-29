---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# An agent's brief, generated (`dotnet levee brief`)

`dotnet levee brief` prints each need an app meets with the shape that meets it and its doc, then every rule's `Fix:`,
read from the code rather than written beside it. The scaffold's `AGENTS.md` is a pointer to it, so an app updates its
guidance by updating the tool.

**Why:** The scaffold's `AGENTS.md`, written inline in the CLI, stopped at alpha.2's shapes, so a trial's agent
hand-built an outbox and a hosted loop Levee had shapes for. Each need comes from an internal `[Brief(need, Shape = ...,
Doc = ...)]` on each type an app writes against, read from the packages' own assemblies the tool ships (as metadata,
never loaded); a need whose shape is a workflow (a change to an operation clients or queued jobs were built against:
keep the old shape beside the new, record it with `catalog --write`) is on the tool's own command that runs it; and each
fix comes from the analyzers' descriptors, the build's own words, so the pinned tool's brief is its version's. A test
holds every public interface and attribute in a package's `PublicAPI.Shipped.txt` or `PublicAPI.Unshipped.txt` to a
brief, to a briefed shape whose text names it (a handler, with its operation), or to a reason it has none (the
generator's own attributes, which LEVEE020 refuses by hand; a base an app never writes alone), and every doc a brief
names to a heading that exists once on its page, or a rule `explain` has: a shape can't ship unbriefed, or point at a
heading that moved. A need with no shape gets no entry: it's a gap, and the brief tells an agent to name it as one. A
rule's doc is `explain`, which is the pinned version's; a page's is the site's tree for that version ([docs per
version](docs-per-version.md)).
