---
bump: patch
---

## Levee
- **A staff delegate's claims stay what the Host validated:** claims validated as a staff delegate's token, renamed
  another kind by a claims transformation since, make no one, and a token of any kind but a delegate's that names a
  client (`levee_client`) is no one's; the generated mapping holds both (`LeveeDelegation.Caller`, refused by hand by
  LEVEE020 as `LeveeDelegation.Bound` is).
- **A resumable stream's position is bound to the staff connection's client too:** another client of the same staff
  member reads it whole.

## Levee.Identity.Host
- **A staff connection's access-token duration is bound as it's granted:** the app lengthening `s.Duration` since
  issues it no longer tokens, and shortening it ends a token already issued once it's older than the new duration.
- **A stream's recheck reads the token as it was validated,** whatever the Host's claims transformation changes of the
  request's claims since.

## Levee.EntityFrameworkCore
- **Staff's audit query names an MCP client by its metadata document's URL** as the audit recorded it.

## Docs
- **A staff connection is held to the grant it was issued under** until that grant is revoked, whichever grant matches
  the staff since ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).
