---
bump: patch
---

## Levee
- **A refused poll whose back-off can't be written is answered as an accept is:** `Failed`, its claim given up for the next
  tick, rather than an exception out of the poll; and one whose child changed while it read is `Lost`, with nothing backed off.
- **A webhook's payload that doesn't read names both fixes:** a default on a member the vendor may leave out
  (`string? Phone = null`), or the vendor's naming.
- **Revoking or demoting a partition's last top-role holder says what it would leave:** no one holding the top role, which
  `scope.last_owner`'s reference says too, its last member's revoke included.

## Levee.EntityFrameworkCore
- **A child's `where` may read its version:** a root polled per child whose child's `where` reads the aggregate's `Version`
  (`xmin`) lists and polls it, where it failed the whole fan-out.
- **The start's refusal of an aggregate's unheld tables names the schema Levee is in:** `UpgradeLeveeSchema("<schema>")`,
  `HoldAggregates<T>("<schema>")` and `dotnet levee db grants <app-role> --schema <schema>`, where an installation isn't in
  `public`.
- **The brief's index names a seeded tenant's first member** (`LeveeOwner.GrantMembershipAsync` in a verb of the Tool's).

## Levee.AspNetCore
- **The brief's development sign-in says it's never beside Levee.Identity,** where a command line signs a person in as a
  device does (`LeveeDeviceSignIn`).

## Levee.Http
- **`ProviderRequest.Get`, `Delete` and `Post` of a path say so** in the API reference, which read them as a tenant's
  endpoint's.
- **A send whose token couldn't be had names which:** its client-credentials token, or its OAuth grant's.
- **A sealed credential that doesn't open names a restored or renamed database** among its causes.
- **The brief's index names a provider's stand-in on a developer's machine:** https under a development CA its handler trusts.

## Levee.Cli
- **The brief's `[SignedIn]` records give a credential's kinds their access words** (`IReadOnlySet<string> Access`,
  `IAccessLimitedPrincipal`), as LEVEE044 takes them: a platform's, a client's and an organization's client's.

## Docs
- **The docs' Tool's `first-member` seeds only a tenant with no member and no parent whose members it inherits,** and a verb
  short of an argument is refused before any deploy step runs.
- **Inbound:** a source over several roots polls each whole unless `PolledPer` names it, read by `InboundPoll.Root`; which rows
  are a root's children is its query's answer against the key as stored, a name's converter writes back the value it read,
  and a query filter reading another table isn't held until the page commits; a member whose absence rejects a payload is
  a constructor parameter without a default, or a `required` property.
- **Deploying:** Hosts on Levee.Identity share one public origin (or name one issuer, `o.Issuer`), or each refuses the
  other's tokens.
- **Sign-in, from the scaffold:** a production Tool references `Levee.Oxbow` for the queue's schema and grants.
- **Connections:** each consent in a test takes a code of its own; Providers links a vendor's stand-in.
- **Aggregates:** an aggregate's version is Postgres's `xmin`, which a query compares by `==` and `!=` alone.
