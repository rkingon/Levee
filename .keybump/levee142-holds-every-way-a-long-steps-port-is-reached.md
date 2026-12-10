---
bump: major
---

## Upgrading
- **A long step's port handed on as anything but itself, or its task left unawaited, no longer builds (LEVEE142):** pass
  it to a helper's parameter of the port's own type, not an interface it extends, `object` or a type parameter; await
  `port.Call(..., ct)` where it's called, or return it from a function that isn't async, not kept in a local, discarded,
  or handed to `Task.WhenAll` or `ContinueWith`; and make a helper it's handed to return a `Task`, not `async void` or an
  iterator. A long step's port is named, never a type parameter (LEVEE143). A long port's property is refused, since it
  can't take the step's token: make it a method that does; an indexer takes the token among its parameters.

## Levee.Analyzers
- **LEVEE142 holds one model of a long step's port:** it goes on only as itself, by an argument, a conversion, a method
  or delegate handed as the step's run, or a pattern's local, and its task only to an await, so the step never ends,
  disposing its adapter, while the port still runs. `nameof` names the port without being refused. A property's or an
  indexer's accessor, its own or one it inherits, is held as a method is: it takes the token, is called only in the
  step, and its task is awaited where it's read.
- **A step's name is read by its `name` parameter,** so `context.StepAsync(run: ..., name: "read", ct: ct)` publishes
  `read` in the catalog, as positional arguments do, and `dotnet levee diff` holds it.
