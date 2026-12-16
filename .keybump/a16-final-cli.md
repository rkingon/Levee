---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev signin` always holds its arm to the web's client:** `--client`, else the `Identity:ClientId` the web's
  appsettings name; a client kept in user secrets or the environment takes `--client`, and with neither nothing is armed
  (the collector refuses an arm without a client too), so another web's sign-in can't take it.
- **No process dev starts but a Host it runs in Development inherits the shell's handoff:** the solution's build, a
  package install, git and docker are started without `LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`, `LEVEE_DEV_PROVIDERS` or
  `LEVEE_DEV_RECORDINGS`, whatever the shell that ran it holds.
- **`dotnet levee dev inbound` waits out the collector's own wait on the Host,** so a Host that answers in 12 seconds is
  answered as it answered; where the collector took the replay and its answer is lost, it says the delivery may have been
  taken, not that no collector runs.
- **`generate` reads no `[Operation]` from a file with a conditional block, or of a type declared twice,** and says so,
  rather than guess which declaration builds.
- **`dotnet levee diagram` proves nothing of a migration that keeps its `MigrationBuilder` in a local or a field:** what
  calls through that copy make, drop or change isn't read, so its context's tables are unknown from there, not listed as
  they were.
- **The collector's `/model?host=` takes a Host's assembly name as its build names it** (an `AssemblyName` of its own
  included), and its answer to several Hosts lists each by it.
