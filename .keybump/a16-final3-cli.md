---
bump: patch
---

## Levee.Cli
- **`dotnet levee diagram` lists no table, and gives no count, that raw SQL, a helper, a branch or a name at run time
  leaves unproved:** a context where one ran has an unknown count of tables, and a table made before it is listed only
  where a call read acts on it after.
- **`diagram diff` reads no table as added or removed where its context's list isn't proved on either side:** it says
  the count changed to or from unknown, and counts nothing else of it.
- **`generate` sees a directive after a comment a bare carriage return ends:** a file's directives are found in its
  source as written, and a `//` comment ends on every line terminator C# has.
