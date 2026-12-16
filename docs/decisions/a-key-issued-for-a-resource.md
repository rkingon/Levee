---
status: built
release: 0.17.0
from: the maintainer
---

# A key issued for a resource: a source's or an agent's own key, its caller that resource

What calls into a tenant as itself (a Segment-style source with its own write key, an app's agent with its own key) is
issued a key for itself: `IApiKeys.IssueForAsync(id, holder, access, expiresAt)`. The resource is a holder
([a holder below the scope](a-holder-below-the-scope.md)), its name the app's (`agent:{id}`, `source/{id}`), and the key's
caller is the scope's client holding it: the app's `[SignedIn(Caller.Client)]` record taking `string Holder`, an
`IHeldPrincipal`, made from the key's `levee_holder` claim. Everything #294 carries follows from that: Postgres keeps it to
its holder's rows, and its kept reads, idempotency keys, records, jobs and sealed credentials are its holder's. An operation
takes the resource where Levee carries it, `context.Scope.Holder`, never its input.

- **Issued by its manager, or itself:** an operation reaching every holder (`Holders = Holders.Any`), or a call holding that
  holder; any other `scope.holder`. Its words are within its issuer's (`access.beyond_issuer`), as any key's. The database
  holds both signatures of `levee_api_key_issue` to the same holder rule, and LEVEE004 refuses the app's SQL calling them.
- **A holder's keys are its own:** listing and revoking hold to the call's reach (its holder's keys; none's for a call
  holding none; all for every holder's). A held call issues no key of the scope's own and registers no client.
- **The subject is the key:** its public id, as an issuer key's, so the audit names which key and its `holder` which
  resource; two keys for one holder are two subjects of one holder.

**Why:** an API key's caller was its issuer's stand-in, named by the key alone, so a source's write key could write as
another source wherever an operation took the source from its input. Inbound deliveries already had the right shape (the
caller is the connection, and a hook's write takes it from its caller), and #288 already named what a source or an agent
is inside a project: a holder. Issuing a key for a holder makes its caller that holder, so the database, not a handler,
keeps it to its own, and every place the holder already goes (#294) carries the resource with nothing new to learn.

## Compatibility

- **Keys of a scope's own** are what they were: the same claims, the same record holding `""`, the same subject and audit.
  A client's record of three parameters (every app's before) still compiles and maps them; a key issued for a holder is no
  caller to it (401), never a caller holding none.
- **Keys issued before 0.17** hold none and resolve as before; API access's schema goes to version 2 with the column, and an
  app's historical migration (`LeveeSchema.CredentialLeads`) installs it over version 1, keys kept.
- **An instance of 0.16** still running against an upgraded database keeps its functions: its issue issues a key of the scope's
  own, its resolve answers none for a held key (401), its list reads the columns it named.

## Not taken

- **A resource apart from its holder** (a key naming `source/abc` without holding it): a caller trusted as a resource
  Postgres doesn't hold, and one more identity a job, a kept read or a credential would have to carry. Every resource a key
  is issued for is a holder; a table it shouldn't narrow isn't held, and a held caller writes the tenant's unheld rows.
- **A principal of Levee's own** (a `ResourceInScope`, as `ConnectionInScope` is): a handler needs no record to read its
  resource, since `context.Scope.Holder` is Levee's and goes through jobs and processes; the app's own client record, opted
  into by its `Holder`, keeps its policy, its kind and its tests.
- **A rule refusing an input that names a resource:** the build can't tell which caller sends an operation (the policy
  decides that), and a table held by holder refuses a row naming a sibling whatever the input says; an input naming its
  holder by Levee's interface is LEVEE215's already.
- **A registered client issued for a holder, not yet:** its token is minted by the identity provider (Levee.Identity, a
  module of its own this release), which names no holder; until a client's row carries one to its token, a held call
  registers none.
- **Holders.Any as manage alone:** issuing a key for a holder hands its manager a credential that opens what the holder's do.
  A manager rotating a held row's credential chooses, so knows, the new secret already; issuing a key is that, from the write
  the app's policy grants to whoever manages its agents.
