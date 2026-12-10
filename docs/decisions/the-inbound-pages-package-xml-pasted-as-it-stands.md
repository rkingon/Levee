---
status: built
release: 0.12.1
from: a trial
---

# The inbound page's package XML, pasted as it stands

Built: the `Directory.Packages.props` lines [You write](../inbound.md#you-write) shows for `Oxbow.DataProtection` are XML
MSBuild reads, their comment free of `--` and the version the one `Levee.Oxbow` takes (1.0.0), not a placeholder in the
attribute. A test parses the page's XML and holds its version to the one Levee builds against.

**Why:** a comment holding `--`, or a `<` in an attribute, makes MSBuild drop the whole file, and restore then fails on
every package with nothing pointing at the comment. A version written out is the one a consumer needs; one they had to
find with `dotnet list package` is a step the page can do for them, and a test keeps it current.
