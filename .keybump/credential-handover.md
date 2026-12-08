---
bump: minor
---

## Levee
- **`[Adapter(TakesCredentials = true)]` and `ICredentialHandover`:** a sealed credential handed to what isn't an HTTP send
  (a CLI's environment, a socket's handshake), in the marked adapter's own call, the members it uses selected and judged
  first: in a process's long step by its row's key, read as the step's caller in a short transaction of its own that holds
  the run's attempt and the table's isolation and has ended before the adapter uses it, handed only to that step's adapter
  while it runs; in an `External` operation's handler, as that operation loaded it. Told to `ICredentialOpenings`, whose
  `CredentialOpening` names the `Adapter` and the long `Step`. A long step's result that carries a handed secret is refused
  before it's recorded ([decision](docs/decisions/a-credential-handed-to-what-isnt-http.md)).

## Levee.EntityFrameworkCore
- **A long step's handover reads its one column as the step's caller**, the table held for share and its isolation proven
  (Levee's own policies, `EnablePlatformOnly`'s included) in that transaction.

## Levee.Analyzers
- **LEVEE152:** a credential is handed only to an adapter marked for it: `ICredentialHandover` taken in its constructor,
  handed to itself (`this`) into its own code, never made a delegate.
- **LEVEE153:** what's handed stays in the call it's handed to: never returned, kept beyond its body's locals, handed to a
  delegate it didn't make, or put in an error or an exception.

## Docs
- [A tenant's vendor connection](docs/connections.md#handed-to-what-isnt-http) shows a credential handed to a CLI from a
  long step, and from an `External` operation's handler.
