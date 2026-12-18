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
  sign-in decision ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)). An earlier Host neither
  holds a staff delegate's token to its connection nor ends a connection's standing as it revokes its consent, and a
  replica not taking them refuses a connection's code or refresh token for good. An app that doesn't take staff
  connections changes nothing.

## Levee.Identity.Host
- **Staff through any MCP client is on:** `t.Staff()` and `.LeveeStaffAccess(...)` compose as written
  ([the decision](docs/decisions/staff-through-any-mcp-client.md)); the startup checks refusing them are gone.

## Levee.Analyzers
- **LEVEE180 is the record-shape rule again for `t.Staff()`:** a Host taking staff connections whose mapping can make no
  `[SignedIn(Caller.StaffDelegate)]` record doesn't build, told the record to write
  ([LEVEE180](docs/rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)); 0.18.0's message saying
  `t.Staff()` arrives later is gone.
