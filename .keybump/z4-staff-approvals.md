---
bump: major
---

## Upgrading
- **Levee.Identity's schema moves to version 2:** it keeps the approvals of destructive calls. Run the Tool (its
  `LeveeSchema.Modules`, then the runtime role's grants) before a 0.18 Host that composes Levee.Identity starts; until then
  the Host refuses to start, naming the module and the fix.

## Levee.Identity.Host
- **Staff approve the destructive calls their callers ask for:** where the Host composes sign-in and the platform's staff,
  an operation declared `Destructive = true` is approved on the provider's Approvals page (`o.Paths.Pages.Approvals`,
  `o.Pages.Approvals<T>()`): the refused call kept for the staff member who asked, through the client and connection that
  asked, shown to and approved by them alone, freshly signed in, their account able to sign in, under a live grant, and
  spent once by that very call in its own transaction, the grant held to its commit; a caller no one approves for is refused
  with no receipt ([A destructive call staff approve](docs/sign-in.md#a-destructive-call-staff-approve)).

## Levee.Identity
- **The approvals' table and functions** in the module's schema, reached by the runtime role through Levee's functions alone.
