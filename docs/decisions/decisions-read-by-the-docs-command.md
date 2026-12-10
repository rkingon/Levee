---
status: built
release: 0.12.1
from: a trial
---

# `dotnet levee docs` refusing the `decisions/<file>.md` links the pages print

Built: the tool ships every decision, so `dotnet levee docs decisions/<file>.md` opens one as a page links it, the site's
`decisions/#<title's anchor>` opens the same one, and `dotnet levee docs decisions` lists them.

**Why:** a guide's "Not here" says what to write instead by linking its decision; a link the tool can't open sends an
agent to the site, whose anchor isn't the file's name.
