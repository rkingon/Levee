---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev signin` holds its arm to the client the web runs as:** dev reads each web's `Identity:ClientId` as it
  starts it (its environment, launch profile, user secrets and settings files, as the web's configuration composes them)
  and `signin` takes that, never a settings file's value the web's environment overrides; where dev read none, `--client` is
  required and nothing is armed without it.
- **`dev ui` and `dev signin` open the browser without the shell's handoff:** through the platform's own opener, started
  as every other process dev starts.
- **`generate` reads no `[Operation]` from a file with any line beginning `#`** (whatever whitespace C# allows before it),
  never telling one directive from another.
- **`dotnet levee diagram` gives no list of a context's tables it can't prove:** where a migration keeps its
  `MigrationBuilder` in a local or a field, or writes over it, that context's tables are left out and its count is unknown
  (the model's new `inventories`, one per context, a known count where every migration was read); decided before any table
  is read, so a drop on a builder of its own removes nothing. `diagram diff` and the Mermaid views say so.
- **The collector's `/model?host=` takes an assembly's name first,** a Host's name in the run or its project only where no
  assembly is named so, and offers a `?host=` only where it chooses that Host alone.
- **A replay whose reply never came says so plainly:** "No reply was received. The Host may have taken the delivery."
