---
status: built
release: 0.12.0
from: an audit
---

# LEVEE142 held to every way a long step's port is reached

Built: LEVEE142 holds one model of a long step's port: its value goes on only as itself, and its task only to an await.
Handed on as anything else, an interface it extends, `object` or a type parameter, as an argument, a conversion, a
method or delegate handed as the step's run, or named by a pattern's local, it's refused, since nothing follows it there;
a member it inherits is still called on it. Its task is awaited where it's called, or is what a function that isn't async
returns where no cleanup (a `finally`, a `using`, a `foreach` disposing its enumerator) runs first; kept in a local, discarded, handed to `Task.WhenAll` or `ContinueWith`, it's
refused, and so is a helper handed the port that's `async void` or an iterator. A long port's instance members, its own
or those it inherits, are only methods and indexers: an indexer's accessor is a member as a method is (it takes the step's
token, is called only in the step, and its task is awaited where it's read), and a property or an event is refused, since
its accessors can't take the token and run the adapter all the same. Each method answers `Task`, `Task<T>`, `ValueTask`
or `ValueTask<T>`: a `void` one, or any other answer, is refused where the port declares it, so no adapter implements it
`async void` and returns while the step disposes it. A static member runs no adapter and is out of the rule's scope,
declared and called as any static member is. `nameof` names the port without running
anything, so it's allowed. A long step's port is never a type parameter (LEVEE143). The catalog reads each step's name by
its `name` parameter, so a named argument in any order is the step `dotnet levee diff` holds.

**Why:** 0.11.0's release audit found each in its third round on LEVEE142, after two rounds of narrower fixes; a rule
that can be walked around lets the wrong shape compile, so the rule's model of a port's reach gets one design. The step
disposes the adapter as its run completes, so anything that lets the port or its task outlive the run calls it with its
adapter gone.
