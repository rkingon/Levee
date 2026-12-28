# Changelog

## 0.26.0 (2026-12-27)

Native apps under `dotnet levee dev`. The dev sign-in page leads a native app's sign-in back to its registered redirect. `dotnet levee dev --public-url https://<tunnel>/` serves the Host that signs in at a tunnel's URL for a phone; every sign-in waits on this machine's approval of the code its page shows (`dotnet levee dev signin --challenge`), and the page goes on by itself once it's approved. `--port Name=https:NNNN` gives a Host its https, its issuer following, so two checkouts run side by side. An `AddLeveeAuthorizationCode` provider whose client is missing starts in Development and refuses only consents. Nothing to migrate.

### Levee.Cli
- **`--port Name=https:NNNN`:** dev gives a project its https port, and a Host's issuer pinned on this machine follows the
  port dev serves its scheme at, each web's authority with it, so two checkouts run side by side with no tracked file
  changed.
- **`dotnet levee dev --public-url https://<tunnel>/`** serves the Host that signs in at a tunnel's URL for a phone, its
  issuer and every web's authority this run; **`dotnet levee dev signin --challenge <code> --as <who>`** approves the one
  sign-in whose page shows that code, with no web running.

### Levee.Http
- **A consent provider whose client is missing starts in Development:** an `AddLeveeAuthorizationCode` provider whose
  client id or secret is unset logs why as the Host starts and refuses every consent with it, its addresses still held;
  anywhere else the start is refused as before. `AuthorizationCodeClient` takes the id and secret as `string?`.

### Levee.Identity.Host
- **The dev sign-in page reaches a native app's redirect:** under `dotnet levee dev`, the dev provider's page lets its form
  lead to a `NativeClientAsync` client's registered redirect (its private-use scheme, or its claimed link's origin), as it
  does to a web's callback, so a native app's sign-in through the page ends back in the app.
- **A phone signs in under `dotnet levee dev`:** a Host served at a tunnel's public URL (`--public-url`) has its dev
  provider answer there too, and every sign-in, at localhost as well, only by this machine's approval of the code its page
  shows (`dotnet levee dev signin --challenge`), the page going on by itself once it's approved, and the Host's lines
  saying each waiting sign-in's code. The Host refuses to start where its issuer isn't that URL, and fetches no third
  party's document from this machine while it's served.

### Docs
- **A native app in development:** the simulator, an emulator and a device, each with how it reaches and trusts the Host.

## 0.25.0 (2026-12-26)

Roles a tenant defines. A member holds a set of roles in a place, and may do what any of them grants, a parent's set reaching each partition under it beside their own (`MembershipRole`, `IMemberships.GrantAsync(subject, roles, ct)`, `context.Roles`). Beside the roles the app declares, a tenant names its own as data: a name and the access words it grants, of those the app lets a tenant hand out (`o.Membership(m => m...Assignable(...))`), defined, edited and removed through `ITenantRoles` at its home and held by members by id (`TenantRole`); what it grants is read as each call opens, and no one defines, assigns, invites or issues beyond what their own roles grant (`access.beyond_issuer`). A page asks what its person may do here (`context.Access`), and `GET /ops?scope=` and a delegate's `tools/list` hide what the caller's roles there don't grant. The upgrade is a deploy of its own: a migration of the app's calling `UpgradeLeveeSchema()`, every 0.24 Host and worker stopped before the 0.25 Tool runs ([From 0.24 to 0.25](docs/deploying.md#from-024-to-025)).

**Upgrading:**

- **A grant names only roles whose every word its granter holds:** `IMemberships.GrantAsync(subject, roles, ct)`, at a
  partition and at a parent's level, is refused `access.beyond_issuer` (thrown as the operation's refusal) for a role
  granting a word the caller doesn't hold, as an invitation already was; a member with a lesser role who granted a greater
  one is refused now. A credential bound to one scope key grants no membership at all.
- **An invitation's delivery names its roles by `invite.RoleNames`:** a tenant's role in `invite.Roles` is an id; map
  `string.Join(", ", invite.RoleNames)` into the email.
- **Levee's administration's operations carry a tenant's role too:** `Roles` on `levee.members.list`, `.grant`,
  `levee.invitations.list` and `.invite` may hold `{"$type": "tenant", "id": "<role id>"}` (`TenantOrganizationRole`); a
  client reading them accepts the case.
- **A member's roles are a set, everywhere:** `IMemberships.GrantAsync(subject, ["<YourRole>"], ct)` and
  `GrantAsync(parent, subject, roles, ct)` replace the member's whole set (none refused: revoke instead);
  `IInvitations.InviteAsync(address, roles, expiresAt, ct)` and `InviteAsync(parent, address, roles, expiresAt, ct)`;
  `LeveeOwner.GrantMembershipAsync(transaction, partition, subject, roles, ct)` and `GrantParentMembershipAsync(...)`.
  `PartitionMember.Role`, `Membership.Role`, `Invitation.Role`, `PendingInvitation.Role` and `InvitationDelivery.Role` are
  each `Roles`, an `IReadOnlySet<MembershipRole>`; `OperationContext.Role` and `ParentRole` are gone, `OperationContext.Roles`
  the member's roles here, their own and their parent's together. A declared role is written as its name
  (`MembershipRole` converts from a string; `role.ToString()` is its name), and an invitation's delivery names the set by
  `invite.RoleNames` (`string.Join(", ", invite.RoleNames)`).
- **Levee's administration's operations carry a list of roles:** `levee.members.list`, `.grant`, `levee.invitations.list`
  and `.invite` send and answer `Roles`, each `{"$type": "declared", "name": "<YourRole>"}` (`DeclaredOrganizationRole`).
- **The upgrade is a deploy of its own, every 0.24 Host and worker stopped first:** a new migration of the app's whose `Up`
  is `migrationBuilder.UpgradeLeveeSchema()`, then the Tool (the migrations, the modules, Levee.Invitations to version 6, the
  grants), then the 0.25 Hosts. A 0.24 process fails every member's call on the upgraded schema, a 0.25 Host refuses to
  start, and the Tool's grants refuse, on one the upgrade didn't reach, so the 0.24 image is no rollback once the migration
  commits ([From 0.24 to 0.25](docs/deploying.md#from-024-to-025)).

### Levee
- **Roles a tenant defines:** a name and the access words it grants, kept as data at its home (the organization over a
  partition, else the partition), fixed there once defined, and held by members by id beside the declared roles
  (`TenantRole`). `ITenantRoles` defines, edits, removes and lists them from the owning level's write; the app says which
  words a tenant may hand out (`o.Membership(m => m...Assignable(...))`); no one defines, edits, removes or assigns one
  granting a word they don't hold; what it grants is read as each call opens, so an edit holds from the next
  ([Roles a tenant defines](docs/security.md#roles-a-tenant-defines), [the decision](docs/decisions/roles-a-tenant-defines.md)).
- **`role.unknown`, `role.taken`, `role.held`, `role.at_parent` and `access.unassignable`:** the refusals of a tenant's role
  not defined where it's asked, named twice at its home, removed while held or invited, defined from a partition under an
  organization, or granting a word the app doesn't let a tenant hand out.
- **`InvitationDelivery.RoleNames`:** each of an invitation's roles by name, a tenant's as it was named when invited.
- **Several roles per member in a place:** a member of a partition, or of a parent, holds a set of roles there, and may do
  what any of them grants, a parent's set reaching each partition under it beside their own; the set is granted whole, the
  top role's last holder kept as before ([A subject in many scopes](docs/security.md#a-subject-in-many-scopes),
  [the decision](docs/decisions/several-roles-per-member.md)).
- **`MembershipRole`, a role whose kind is its type:** `DeclaredRole`, one `LeveeOptions.Membership` declares, by its name;
  a request of a kind Levee doesn't know is refused, and a role named like an id is still the app's declared role.
- **An inviter, a key's issuer and a parent's granter hold what their roles grant together:** an invitation, a credential or
  a membership beyond that is `access.beyond_issuer`, naming the role that grants the word.
- **`OperationContext.Access`: what the caller may do here,** for a page hiding the buttons its person can't use. A
  member's: the words their roles in the operation's scope grant together, held to what their credential was issued (a
  delegate's consent, a job's enqueuer's); any other caller's: its credential's words; null where nothing limits it. It's
  the same ceiling a grant, an invitation or a key is held to, and it only tells: every call is still the policy's. A read
  that reads it isn't kept, nor any read it's part of
  ([What a caller may do here](docs/security.md#what-a-caller-may-do-here), [the decision](docs/decisions/what-a-caller-may-do-here.md)).
- **A listing at a place hides what the caller's roles there don't grant:** a member's its credential binds to a partition (a
  delegate's), and a member's that names one (`GET /ops?scope=`, `?parent=`). A joining write, an
  operation of every scope's and one of the other level stay listed by the policy. A member its credential binds to a partition (a delegate) is listed
  by its member's roles there now, and one no longer a member there is answered `scope.member` rather than its consented
  tools; a person naming no place is listed as before ([What a caller is shown](docs/security.md#what-a-caller-is-shown)).
- **`dotnet levee brief` names a page hiding the buttons its person can't use here:** `context.Access` in a read of the
  app's at the place, and `GET /ops?scope=` ([What a caller may do here](docs/security.md#what-a-caller-may-do-here)).

### Levee.Admin.Contracts
- **`TenantOrganizationRole(Id)`:** a tenant's role on the wire, beside `DeclaredOrganizationRole`.
- **`OrganizationRole`:** a role on the wire, `DeclaredOrganizationRole(Name)` its declared case; `MemberListed`,
  `GrantMember`, `InvitationListed` and `InviteMember` carry `Roles`.

### Levee.AspNetCore
- **`GET /ops?scope=<scope key>` or `?parent=<parent>`** lists at that place, by the member's roles there; only a member
  names one (`scope.violation` otherwise), one at most (`input.invalid`). Every answer of `GET /ops`, a refusal too, is
  `Cache-Control: private`.

### Levee.EntityFrameworkCore
- **`levee_tenant_role`, and `tenant_roles uuid[]` beside `declared_roles`** on `levee_membership` and
  `levee_parent_membership`: a member's pin reads what their tenant roles grant in the same look, holding them from change
  in a write; an organization ended takes its roles with it.
- **Memberships keep their declared roles as a set,** `declared_roles text[]` on `levee_membership` and
  `levee_parent_membership`, each 0.24 row's role its one element; the membership calls take and answer sets. A start on a
  schema the upgrade didn't reach is refused (`RoleSetsNotInstalled`), and so are the Tool's grants.

### Levee.Invitations
- **An invitation carries a tenant's roles:** accepting grants them, and one naming a role that grants there no longer
  (its tenant left the organization that defined it) is refused and stays pending.
- **An invitation holds a set of roles, and accepting takes every one pending to the person:** each pending invitation to
  any of their verified addresses is accepted together, claimed once, and they hold the roles those name together, where
  the highest declared one was taken before; a member already keeps theirs. Schema version 6
  ([An invitation by address](docs/security.md#an-invitation-by-address)).

### Levee.Mcp
- **A delegate's `tools/list` hides what its member's roles in its partition don't grant,** as of the listing; a remote
  projection sees it through the Host's `GET /ops`.

### Levee.Web
- **`<HxLink>` keeps the reader's place in WebKit too:** where a browser clamped the window while a tab's regions
  fetched, it's put back where the reader was once they're in.

### Levee.Analyzers
- **LEVEE004 refuses the app's SQL calling a tenant's role's functions** (`levee_tenant_role_*`): they're `ITenantRoles`'
  alone.
- **LEVEE041 refuses `context.Roles` read in a shared cached read**, as it refuses `context.Principal`.
- **LEVEE041 refuses `context.Access` in a shared cached read's handler,** as it refuses `context.Principal` and
  `context.Roles`.

### Docs
- **[From 0.24 to 0.25](docs/deploying.md#from-024-to-025):** the upgrade, as a deploy of its own.
- **The roadmap's read design moves to 0.26:** a read that records a write of its own and a read that waits for the write
  in flight stay open, proposed for 0.26.
