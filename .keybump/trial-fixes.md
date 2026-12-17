---
bump: major
---

## Upgrading
- **An organization's invitation needs its own delivery where a partition's is declared.** A Host serving the staff's
  `levee.invitations.invite` with `o.Invitations(i => i.Deliver(...))` alone no longer starts, and an organization's
  invitation made by any write is refused rather than made and never sent: declare its email apart,
  `i.Deliver(...).DeliverToParents(invite => new <YourSendOrganizationInvitation>(...))`.
- **Staff founding an organization through a client they connect** need the resource to offer them every word the top
  role grants: `.LeveeStaffAccess("levee.directory.read", "levee.directory.write", "owner", "member")`, each word described
  (`[assembly: AccessWord(...)]`); without them `levee.orgs.found` and `levee.invitations.invite` answer `access.beyond_issuer`.

## Levee
- **A composition of no module of Levee's own registers its owner's plan:** a fresh `dotnet levee new --composition --tool`
  app's Tool, and `dotnet levee dev` with it, no longer stop at `LeveeOwnerPlan.Of(services)` saying the services hold no
  composition of the app's.
- **A member's write at its parent's level refused by a row's policy** (a project moved to another organization, a row
  written to a table not opened to its members) answers `scope.violation` with the fix, as one the parents' trigger
  refuses does.

## Levee.Invitations
- **`Deliver` without `DeliverToParents`**, beside the staff's invite to an organization, refuses the start; an
  organization's invitation made where it's declared alone is refused, never written undelivered.

## Levee.Analyzers
- **The generated `AddLeveeHost` registers authentication and authorization**, which `MapLeveeHost` runs after, so a Host
  serving a Host side that brings no scheme (Levee.Inbound's alone) starts as LEVEE196's Fix writes it.
- **LEVEE253's Fix is the one call as the project's package takes it:** a web's, or a Host's with Levee.Identity's session
  scheme and mapper where it serves Levee.Identity, else its own cookie's; each, where a project references both.

## Levee.Cli
- **`dotnet levee diff` on an app's access word beginning `levee.` renamed** (LEVEE261) fixes it by granting the new word
  as the old was, never by keeping the old, which no build accepts.

## Docs
- Admin and sign-in say what a staff connection offers to found an organization and invite to one, and that an
  organization's invitation is delivered through `DeliverToParents`; the Examples declare both and offer staff the top
  role's words.
- Deploying's upgrade to 0.18.0 says exactly what a 0.17.0 Host does on a moved database, and the consent's refusal page
  the start requires.
