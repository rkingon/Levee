---
bump: patch
---

## Upgrading
- **Staff connect any MCP client (`t.Staff()`, `.LeveeStaffAccess(...)`):** in 0.18.0 `t.Staff()` failed the build
  (LEVEE180) and both refused the Host's start; 0.18.1 takes them. To turn them on, first run the 0.18.1 Tool's install (as
  every upgrade does, connector or not) and roll every Host that validates, introspects or revokes tokens or consents, and
  every queue worker, to 0.18.1; then compose `o.ThirdPartyClients(t => t.Staff(...))` beside `o.Staff()` on every replica
  that serves the provider before staff connect, mark the resource's staff words with `.LeveeStaffAccess(...)`, write the
  `[SignedIn(Caller.StaffDelegate)]` record LEVEE180 asks for, and answer `SignInAs.Staff` for a third-party client in the
  sign-in decision ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)). A 0.18.0 Host
  refuses a staff delegate's token, and a replica not taking them refuses a connection's code or refresh token for good.
  Whatever a 0.18.0 Host revokes of a staff connection, its consent (Connected apps) or its authorization as it refuses
  the connection's refresh, it revokes the authorization and tokens alone, leaving the connection's standing row live:
  its tokens are dead, but a credential's receipt it asked for before can still be taken by its staff member until the
  receipt or the connection runs out, so turn staff connections on only once no 0.18.0 Host serves. A staff member's client connected as a
  member before the app answers `SignInAs.Staff` is refused at its next code exchange or refresh, its consent revoked: they
  connect it again, selecting staff words; grant the `[SignedIn(Caller.StaffDelegate)]` record its words in the access
  policy as staff's are. An app that doesn't take staff connections changes nothing.

## Levee
- **A staff connection's write holds it:** every write through a client staff connected holds the connection's standing
  and grant from before its admissions to its commit, its deadline read again as its handler starts: a revocation commits
  before (`unauthenticated`, nothing written) or after.

## Levee.Identity.Host
- **Staff through any MCP client is on:** `t.Staff()` and `.LeveeStaffAccess(...)` compose as written
  ([the decision](docs/decisions/staff-through-any-mcp-client.md)); the startup checks refusing them are gone.

## Levee.Analyzers
- **LEVEE180 is the record-shape rule again for `t.Staff()`:** a Host taking staff connections whose mapping can make no
  `[SignedIn(Caller.StaffDelegate)]` record doesn't build, told the record to write
  ([LEVEE180](docs/rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)); 0.18.0's message saying
  `t.Staff()` arrives later is gone.
