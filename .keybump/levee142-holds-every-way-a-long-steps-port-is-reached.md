---
bump: major
---

## Upgrading
- **A long step's port handed on as anything but itself, or its task left unawaited, no longer builds (LEVEE142):** pass
  it to a helper's parameter of the port's own type, not an interface it extends, `object` or a type parameter; await
  `port.Call(..., ct)` where it's called, or return it from a function that isn't async, not kept in a local, discarded,
  or handed to `Task.WhenAll` or `ContinueWith`; and make a helper it's handed to return a `Task`, not `async void` or an
  iterator. A long step's port is named, never a type parameter (LEVEE143). A long port declares only methods and indexers:
  a property or an event, its own or one it inherits, is refused, since its accessors can't take the step's token; make
  it a method that does. An indexer takes the token among its parameters. A long port's method answers `Task`,
  `Task<T>`, `ValueTask` or `ValueTask<T>`: one declared `void` (or answering anything else) no longer builds, so no
  adapter implements it `async void`; declare it `Task` and `await` in the adapter.

## Levee.Analyzers
- **LEVEE142 holds one model of a long step's port:** it goes on only as itself, by an argument, a conversion, a method
  or delegate handed as the step's run, or a pattern's local, and its task only to an await, so the step never ends,
  disposing its adapter, while the port still runs. `nameof` names the port without being refused. A long port declares
  only methods and indexers, its own or those it inherits: an indexer's accessor is held as a method is (it takes the
  token, is called only in the step, and its task is awaited where it's read), and a property or an event, whose
  accessors can't take the token, is refused. Each method answers a task (`Task`, `Task<T>`, `ValueTask`,
  `ValueTask<T>`), so no adapter's is `async void`, returning while the step disposes it. The rule holds a port's
  instance members: a static member runs no adapter, and is declared and called as any is. A task returned from inside
  a `foreach` that disposes its enumerator is returned where cleanup runs first, as from a `finally` or a `using` (one
  over an array, a string or a span disposes nothing). The step's token is written however C#'s data flow reads a write:
  a deconstruction (`(t, n) = (CancellationToken.None, 1)`) or a `ref` taken to it, as an assignment or `out` is.
- **A step's name is read by its `name` parameter,** so `context.StepAsync(run: ..., name: "read", ct: ct)` publishes
  `read` in the catalog, as positional arguments do, and `dotnet levee diff` holds it.
