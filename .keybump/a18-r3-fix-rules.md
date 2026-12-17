---
bump: major
---

## Upgrading
- **A composition delivering a partition's invitations delivers an organization's (LEVEE212).** Where Levee.Invitations
  is composed, `o.Invitations(i => i.Deliver(...))` without `DeliverToParents` fails the build where the build sees the
  whole configuration (the start already refused it): declare the organization's email beside it,
  `.DeliverToParents(invite => new <YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, invite.Role, invite.Expires, invite.InvitedBy))`.
- **A Fix's type argument the app names is written as a name:** `ConsentRefused<YourConsentRefusedPage>()`,
  `MapLeveeConsent<YourFormPage>(...)`, which compiles once the app declares that type, where a Fix wrote the
  placeholder's brackets doubled (`<<YourConsentRefusedPage>>`).

## Levee.Analyzers
- **LEVEE212:** a composition declaring a partition's invitation delivery and no organization's, where Levee.Invitations
  serves the staff's invite to an organization, fails the build; one configured in a helper or a method group is the
  start's to refuse.
- **LEVEE211 reads options where it sees them made:** a `with` on options a `new` or a field or property of the project's
  own makes is judged with what it changes (`Migrated with { Modules = ... }` without a drain said fails; options kept only
  to be changed by a `with` are judged as each of those), and a list of no modules (`Modules = []`) installs none.
- **LEVEE280 judges only ASP.NET Core's own registrations** (`AddGoogle`, `AddOpenIdConnect`, `AddOAuth`,
  `AddRemoteScheme` and their like): a helper of the app's or a vendor's taking a remote handler's options may add no
  scheme, so it's the start's to judge.
- **LEVEE253 holds a static call to the package its class names:** where Levee.Web and Levee.AspNetCore are both
  referenced, `Levee.AspNetCore.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, ..., "<scheme>", <mapper>)`
  is the Host's removed call. Its Fix gives a Host both shapes: its own form page, `MapLeveeConsent<YourFormPage>(...)`,
  or, where it has none, Levee's plain one, `MapLeveeConsent(...)`.
- **LEVEE196 tells a side called by hand once:** a Host calling a side's own activation or mapping as 0.17 did is told
  by the Fix that names the generated call in its place, not also that the side isn't activated or mapped.

## Levee
- **A member's write at its parent's level refused by a row's policy** is told by the store for the level it wrote at,
  its Fix the store's own (`migrationBuilder.EnableScopeParentWrites(...)`), never read back from a message's text.
- **The leads' Fix writes a migration's leads as literals**, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(new
  CredentialLeads { ApiKeys = new("<your-lead>_") }))`: a migration reading the app's declaration would write, replayed
  later, what the declaration says then.

## Levee.Invitations
- **The organization's delivery Fix compiles as written**, its partition's `Deliver` spelled out beside it.
