---
bump: minor
---

## Upgrading
- **To replay a drain's rejections, run `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then the drains'
  grants again (`dotnet levee db drain <role>`):** the upgrade adds the owner's requests (`levee_event_replay`) and the two
  functions the drain's role settles them through. Until then a drain drains as before, and one whose role isn't granted
  them says so as it runs.

## Levee
- **`EventBatch.Id` of a replay is its own,** `{drain}.{source}.replay.{first}.{hash}`, from every event it holds: a sink
  keyed by the batch writes a replay beside the batches it was rejected from, never over one.

## Levee.EntityFrameworkCore
- **`LeveeSchema.ReplayRejected(drain, eventIds)`:** the owner asks for a drain's rejected events again, every one (no ids)
  or each named; the drain's next run delivers each as it was kept. See
  [Replaying what a drain rejected](docs/events.md#replaying-what-a-drain-rejected).
- **`LeveeSchema.DrainGrants` grants `levee_event_replay_take` and `levee_event_replay_settle`:** the drain's role takes and
  settles what the owner asked, and can neither ask nor erase a rejection nobody asked about.

## Levee.Oxbow
- **A drain's run replays what the owner asked:** each event as it was kept, its id and source preserved (an observed one
  too), to the drain as it is now: what its filter no longer takes is let go, what it can't place or its receiver refuses
  is rejected again, at rest until asked again. A replay's batch has a key of its own (`EventBatch.Id`,
  `{drain}.{source}.replay.{first}.{hash}`) and is kept in flight before it's delivered, so a retry after a lost answer is
  the same batch; it waits for an ordinary batch in flight, and one that fails is sent again next run, holding back
  nothing past the cursor.
- **A record a type-filtered drain can't place names the command that replays it,** `dotnet levee db replay <drain>
  --event <id>`, where it said to send it again from `levee_event_rejected`.

## Levee.Cli
- **`dotnet levee db replay <drain> [--event ID]... [--schema S]`:** prints the owner's request for a drain's rejected
  events again, every one or each named; any other argument is refused rather than widening it to every rejection.

## Docs
- **[Replaying what a drain rejected](docs/events.md#replaying-what-a-drain-rejected),** and
  [the decision](docs/decisions/a-drains-rejected-events-replayed.md).
