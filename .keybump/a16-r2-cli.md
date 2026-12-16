---
bump: patch
---

## Levee.Cli
- **The playground shows an answer as the Host sent it:** indented from its own text, so an id past 2^53 shows as
  itself, not another.
- **A webhook's replay reads its Host's answers only to a cap:** the hello's proof and a refusal's message are read as
  they come, as the playground's are, so an answer that's large or never ends is answered by its status, not waited out.
- **A diagram's fact can't lose its source however it's made:** a `with` is held to the same rule as the constructor,
  so the model `dotnet levee diagram --json` prints is always one `diagram diff` reads back.
