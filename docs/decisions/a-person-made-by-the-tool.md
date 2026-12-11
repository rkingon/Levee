---
status: open
release: next
from: a consumer
---

# A person found or made by the Tool, holding a confirmed address

Open, slotted into [0.13.0](../roadmap.md#0130): `LeveeIdentitySetup.PersonAsync(owner, address, ct)` answers the subject
of the person who holds `address` confirmed, making one when none does, the address kept in the form sign-in compares
(an email lower-cased, a phone number its `+` and digits); refused for a channel the app doesn't declare, and safe to run
again. A seed's persona then signs in as any person does, by a code to that address.

**Why:** a Tool seeding personas reaches Identity's `UserManager` and writes the address as it was typed, and sign-in finds
an account only by the exact form it normalizes to: a seed that compiles and that no one can sign into. Who holds an
address, and in what form, is sign-in's to keep.
