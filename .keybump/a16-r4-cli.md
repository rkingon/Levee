---
bump: patch
---

## Levee.Cli
- **An operation's name is read from its source only where the text settles it:** one `[Operation]` of plain literals,
  with nothing but attributes between it and its record. Where there's more than one, a conditional block (`#if`), a
  raw or interpolated string (or a verbatim one with an escape) in it, or anything else between it and the record,
  `generate` refuses and says which, rather than guess the name a generated test stubs.
- **What a job's attempt threw is taken only from its own queue:** a job attempt's trace names the queue (server and
  database) with the job and the attempt, and `dotnet levee dev jobs <id>` joins only records of the queue it reads, so
  another run's database can't lend its job 9's exception. Where two records match, neither is taken.
- **The playground starts with an empty claim, `sub` suggested:** a form left as it starts calls as anyone, rather than
  being refused for a claim with no value.
- **A playground call whose Host never answers its proof says nothing was sent,** within its deadline.
