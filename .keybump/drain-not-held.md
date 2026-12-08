---
bump: minor
---

## Upgrading
- **Run Levee's schema upgrade for drains to read by passes** (`migrationBuilder.UpgradeLeveeSchema()`,
  `LeveeSchema.Upgrade(schema)`, or what `dotnet levee db schema` prints): it adds the pass's columns to
  `levee_event_cursor` and, last, the trigger that holds them. Until then a drain reads as before, below the oldest running
  transaction. The drain's role needs no grant again.
- **Going back to an earlier Levee, let a 0.11.0 worker end each drain's pass first:** an earlier worker that takes a
  drain in the middle of one is refused before it delivers anything. Clearing a pass by hand delivers it again from its
  start, regrouped: the owner, holding the drain's lock (events.md, The cursor), clears it whole in one statement,
  `update levee_event_cursor set pass = null, pass_txid = null, pass_id = null, pass_pending_txid = null,
  pass_pending_id = null where drain = '<drain>'`; the table refuses clearing `pass` while a position or a batch of it is
  left.
- **A drain's `BatchSize` under one is refused as the app starts.**

## Levee.Oxbow
- **A drain isn't held back by a transaction held open:** it reads in passes, each up to a snapshot it takes as it opens,
  and a transaction running then (a job's handler waiting on a vendor under its attempt's lock) is read by a later pass
  once it commits, never skipped. `levee.events.held` stays 0 once the schema is upgraded
  ([decision](docs/decisions/a-drain-not-held-back-by-a-vendors-wait.md)).

## Levee.EntityFrameworkCore
- **`levee_event_cursor` keeps a drain's pass** (`pass`, `pass_txid`, `pass_id`, `pass_pending_txid`, `pass_pending_id`),
  its trigger refusing a worker from before 0.11.0 while one is open, as `levee_event_replay_take` does; a 0.11.0 worker's
  replay waits on a pass's batch in flight.
