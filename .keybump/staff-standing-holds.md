---
bump: patch
---

## Upgrading
- **Sign-in's module is at schema 3, API access' at 4:** run the 0.18.1 Tool's install, as every deploy does, before
  rolling 0.18.1 Hosts; a 0.18.1 Host refuses a database at sign-in's 2 or API access' 3 with the start's Fix, and a
  0.18.0 Host on the upgraded database runs as before. Nothing in the app changes.
- **A grant revoked from a call another call's handler sent no longer waits:** where a call in flight holds the grant,
  `IStaff.RevokeAsync` throws, answered `conflict`, nothing revoked (it waited up to 5 seconds, then answered
  `store.contention`). Revoke from a call of its own, or send it again once the holding call returns.

## Levee.Identity
- **What a call stands on is held while it's kept for approval:** a destructive call refused for approval is kept with
  its staff member's live grant held to the keeping's commit, so a revocation commits before (nothing kept, no receipt)
  or after ([A destructive call staff approve](docs/sign-in.md#a-destructive-call-staff-approve)).
- **A grant's hold waits at most 5 seconds** on a revocation in flight, refused `store.contention`; one taken by a call
  another call's handler sent doesn't wait at all.

## Levee.Identity.Host
- **A call through a client staff connected holds the connection in one order:** its consent, then its grant, then what
  the call itself waits on, with the connection's deadline read after the last wait and again as a destructive call's
  handler starts; past it, nothing runs, nothing is kept, and the approval stays for the retry. A call kept for approval
  is kept under the same holds, and a call its handler sends under the same connection leases its sender's hold rather
  than taking another identity connection, keeping it held until both end
  ([A destructive call staff approve](docs/sign-in.md#a-destructive-call-staff-approve)).
- **Nothing a call does waits without end on what another call holds:** each hold waits at most 5 seconds, an
  admission to the identity store too (refused `store.unavailable`), and none from under a call that holds one;
  `IConsents.RevokeAsync` of a consent a call holds waits at most 5 seconds, and not at all from a call another call's
  handler sent or from the holding call itself, refused `conflict`, nothing revoked.

## Levee.ApiAccess
- **A receipt asked for through a staff connection is issued and redeemed with the connection held,** its deadline read
  after the write: past it, nothing is issued or minted and the receipt stays open. A receipt's own lifetime is read once
  its credential's lead is held ([A credential staff take](docs/sign-in.md#a-credential-staff-take)).
