---
status: built
release: 0.0.1-alpha.6.2
from: a trial
supersedes: docs-for-agents-llms-txt
---

# The brief is an agent's one read; the docs are its sections (`dotnet levee docs`), not `llms-full.txt`

Partly superseded by [The brief grows without a ceiling](the-brief-grows-without-a-ceiling.md): since 0.15.0 the brief
prints an index and each need's entry by `--need`; what remains is the brief as an agent's one read, and the pinned docs
as its sections.

`dotnet levee brief` carries what every need sits in, inlined from the pages that say it (the shape of an app, an
operation's path through the pipeline, every kind of failure, Levee's error codes), and each need's entry names the
section to read before writing it as `dotnet levee docs <page>#<heading>`. The tool ships every page an app reads as
markdown, so that section is the pinned version's and one command away. `llms-full.txt` and `llms-small.txt` are gone;
`llms.txt` indexes the site for an agent outside an app.

**Why:** Agents read the brief and found it right but short: in a trial of the alpha.6.1 brief, an agent answering from the
CLI alone had the model right and guessed the rest (the signatures, the test helpers, what each failure does to a job),
since each entry pointed at a page on the site, in HTML. `llms-full.txt`, every page in one file, was the other way in,
and at about 400,000 tokens it doesn't fit in an agent's context; `llms-small.txt`, at about 150,000, barely does and
leaves no room to work. A test holds the brief to one read (140,000 characters) and every section it names to one the
tool prints.
