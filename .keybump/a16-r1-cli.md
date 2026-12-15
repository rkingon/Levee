---
bump: patch
---

## Levee.Cli
- **A rescue never runs a finished job again:** `POST /jobs/{id}/retry?attemptedAt=` (the UI's retry of a running job, and
  `dotnet levee dev jobs retry` of one) asks Oxbow's rescuer for that attempt and nothing else, so a job that completed
  between its read and the retry is answered 409, not made available again. The UI names the attempt only for a running
  job ([jobs](docs/dev.md#jobs)).
- **A webhook's replay rides the connection its Host proved itself on:** as the playground's call does, so a process that
  takes the Host's port after the `LEVEE-DEV-HELLO` never receives the delivery; a replay whose answer never comes is
  said to have maybe been taken, and isn't sent again.
- **`dotnet levee dev signin <web> --as <email>` arms the collector:** the CLI wrote the arm without the members it left
  null, which the collector refused; it now writes every member, as a Host does.
- **The playground sends an operation's input as it's written:** a number past what JavaScript holds exactly (an id past
  2^53) went as another.
- **`dotnet levee diagram <assembly>` refuses an assembly that isn't a Host's,** as a project or a build's directory
  already did.
- **`dotnet levee diagram diff` refuses a model v1 never writes:** a dev choice it doesn't know, a reason on a choice
  other than `real`, or a fact that says neither what proves it nor why nothing does.
- **The collector keeps no connection pool for a queue it couldn't verify,** however often the UI polls it.
