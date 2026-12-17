---
bump: patch
---

## Levee.Identity.Host
- **A staff member lands on the staff pages from any fresh sign-in:** the Approvals and Credentials pages match their person
  to the platform's grant by the addresses the Host verifies for them, as signing in through a client does, so one who never
  connected a client is no longer sent back to sign in again and again.
- **A destructive call is kept for approval only for staff the Approvals page serves:** where the app recognizes its staff
  itself and keeps no platform staff (no `o.Staff()`), or no live grant holds the caller, the call is refused naming no
  receipt and nothing is kept, where an approval no one could give was kept before.
- **A metadata document's client id is one a person reads as written:** an id holding a control, format, space, private or
  unassigned character is refused before its document is fetched.

## Levee.EntityFrameworkCore
- **Staff's audit query reads a client as the provider takes one:** a metadata document's URL with a path in any script is
  projected, where only ASCII was; an id that reads other than it's written is read as none.
