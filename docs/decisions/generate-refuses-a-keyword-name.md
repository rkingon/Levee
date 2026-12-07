---
status: built
release: 0.9.1
from: a trial
---

# `generate operation` writing a name the scaffold's build refuses

Built: `dotnet levee generate operation` refuses a name it would write that CA1716 refuses: the namespace from the
operation's prefix (`me.who` makes `.Me`), the operation's type, and each result type it declares. The check uses Visual
Basic's keywords as CA1716 lists them, case-insensitive. It writes nothing, and the Fix names what to change.

**Why:** the scaffold builds with `latest-recommended` analysis and warnings as errors, so the generator's own output
failed the next build over a word the developer never chose to be a keyword.
