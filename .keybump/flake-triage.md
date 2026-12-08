---
bump: patch
---

## Levee.Cli
- **An `--acts once` adapter's scaffolded test holds on a loaded machine:** its `Calls:TotalTimeout` is 2 seconds, not
  0.2, and it waits 2.1 before sending again. Its second ask must land inside the first's whole timeout from the
  hand-off to be in flight; a stall of a fifth of a second between the two asks took it past, so its read found none and
  it sent again, failing the test now and then. Levee kept its promise each time.

## Repository
- **Tests that failed now and then under load hold what Levee promises, not a timing or a coincidence:** `LiveTests`
  answers a recheck as it's written, as a browser does, where an answer from the test's thread could miss the next 50 ms
  recheck, which rightly ended the stream unanswered. `SquadTests`' marked column and `PipelineTests`' two secret-input
  job tests look for the secret quoted, its quotes escaped or not, or the whole tax id, not for four digits that the hex
  of a tenant or an id beside it can hold.
