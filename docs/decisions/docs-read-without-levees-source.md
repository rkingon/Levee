---
status: built
release: 0.12.1
from: a trial
---

# Docs that send a reader to Levee's repository for the whole shape

Built: the brief, the needs page and a new app's `AGENTS.md` no longer send an agent to `docs/Examples` in Levee's
repository; where a page shows too little, it reads the section whole and what it links, then names what's missing as
Levee's gap. The pages drop their paths into Levee's repository (the Postgres fixture, the sample app's files, the docs'
Tool's files, which the site served as broken links), and say what each showed: `dotnet levee generate adapter`
scaffolds an adapter's every piece, and the Tool whole is on its page.

**Why:** an app has Levee's packages and its tool, not its source; a page is held to being enough, and a gap in it is
Levee's to fill.
