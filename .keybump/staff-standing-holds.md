---
bump: patch
---

## Upgrading
- **Sign-in's module is at schema 3:** run the 0.18.1 Tool's install, as every deploy does, before rolling 0.18.1 Hosts;
  a 0.18.1 Host refuses a database at schema 2 with the start's Fix, and a 0.18.0 Host on the upgraded database runs as
  before (its functions keep their signatures and what they answer; 0.18.1's are new ones beside them). Nothing in the app
  changes.
- **A grant revoked from a call another call's handler sent no longer waits:** where a call in flight holds the grant,
  `IStaff.RevokeAsync` throws, answered `conflict`, nothing revoked (it waited up to 5 seconds, then answered
  `store.contention`). Revoke from a call of its own, or send it again once the holding call returns.

## Levee.Identity
- **A staff connection's standing is held where its calls run:** a row per connection in the app's database (its
  consent's terms as granted), kept as the consent is made and ended before any revocation Levee makes of it; a call
  spending under the connection holds that row and its grant for share in its own transaction, so a revocation commits
  before it reads them or after its write, and Postgres sees every wait between the two
  ([A destructive call staff approve](docs/sign-in.md#a-destructive-call-staff-approve)).
- **A destructive call kept for approval is kept under the same holds:** a revocation commits before (nothing kept, no
  receipt) or after; from a session, one live grant of theirs is held; an approval's lifetime is read again as it's spent.

## Levee.Identity.Host
- **What a call stands on, its clock read last:** a connection's deadline is read after the last wait of what spends
  under it, and again as a destructive call's handler starts; past it, nothing runs, nothing is kept, and the approval
  stays for the retry. Each token's use also refuses a connection whose row has ended.
- **Every revocation Levee makes of a staff connection's consent ends its row first:** the Connected apps page,
  `IConsents.RevokeAsync`, a reconnection replacing it, its client revoking its refresh token, and the sweep forgetting
  its client. From inside a call it waits at most 5 seconds for a call holding it, and not at all from a call another
  call's handler sent: refused `conflict`, nothing revoked.

## Levee.ApiAccess
- **A receipt asked for through a staff connection is issued and redeemed with the connection held,** its deadline read
  after the write: past it, nothing is issued or minted and the receipt stays open
  ([A credential staff take](docs/sign-in.md#a-credential-staff-take)).
