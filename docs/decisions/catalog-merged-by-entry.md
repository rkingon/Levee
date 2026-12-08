---
status: built
release: 0.10.1
from: a consumer
---

# catalog.json conflicts whenever changes made in parallel each add an operation

`dotnet levee catalog merge` is git's merge driver for `catalog.json`: it merges entry by entry (an operation, an event,
a process, what's tested of each), stops only on an entry both sides changed differently, and writes what
`catalog --write` would. `new` writes the Host's `src/<App>.Host/catalog.json merge=levee-catalog` in `.gitattributes`; a clone sets the driver up
once, `git config merge.levee-catalog.driver "dotnet levee catalog merge %O %A %B %P"`.

**Why:** the file is sorted and written one way, but it's one file every contract change touches, so two branches whose
new entries land between the same neighbours conflict as lines, and agents working in parallel on one area land there
most of the time. A layout can't avoid it: git conflicts on any two insertions at one place. A shared type one side changed
while the other's new entry carries it as it was shows in the files, and stops the merge; what doesn't show (a term
changed for a member only the other side's new type has) merges clean and stale, and `check` on the merged result holds
it, run before it lands (a merge queue, or a branch required to be up to date). Git runs no driver a repository
declares until its clone configures it, so the setup line is the app's, said in its AGENTS.md and the docs.
