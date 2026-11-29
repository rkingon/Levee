# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

## Product events

### No cursor

```text wrap
The drain … has no cursor row in levee_event_cursor, though its run placed one: something removed it. Fix: leave the drains' cursors to their runs; to rewind one, update its row as the owner, never delete it.
```

### Not registered here

```text wrap
No drain named … is registered here: a job for it was enqueued by a process that registers it. Fix: register every drain in the composition every process shares (AddLeveeEvents).
```

### Tracked no event

```text wrap
… tracked a …, which isn't a product event, so nothing names it or redacts it. Fix: declare it a [ProductEvent] record in Contracts, its members in the contract language: [ProductEvent] public sealed record …(...).
```

### Unplaceable

```text wrap
The drain … filters by type, and … is neither an operation in the catalog nor an event the app declares (renamed or removed), so its filter can't place it: recorded in levee_event_rejected and counted, never left out unseen. Fix: keep the operation's name, or the event's [ProductEvent("...")] name, while its records may still be drained; to deliver it, send it again from levee_event_rejected.
```
