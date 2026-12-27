---
status: built
release: 0.25.0
from: a consumer
---

# Roles a tenant defines, as data, held as each call opens

Built: a tenant defines roles of its own for its people, each a name and the access words it grants, kept as data and held by
its members beside the roles the app declares. A role lives at the organization over a partition when it has one, else at the
partition, and its home is fixed where it's defined: `ITenantRoles.DefineAsync(name, access)` from a partition's write while
the partition is under no organization, or from a member's write at the organization's level, answering its `TenantRole`
(`MembershipRole`'s kind by id, beside `DeclaredRole`); `EditAsync` and `DeleteAsync` from a write at its home's level;
`ListAsync()` what may be granted here, and the platform's `ListAsync(organization)`. Members hold it by id
(`GrantAsync(subject, ["member", new TenantRole(id)])`), invitations carry it, and it grants at its home and, from an
organization, at every partition under it now. The app says which words a tenant may hand out
(`o.Membership(m => m...Assignable("leads.read", "leads.assign"))`), never one of Levee's own, each one an operation
declares or the Host doesn't start; a word taken off stops granting through every role at once. No one defines, edits, removes
or assigns a role granting a word they don't hold (`access.beyond_issuer`), and a grant of a declared role is held to the same
rule now. A member's unit of work reads what their tenant roles grant in the same look that pins their membership, a write
holding those roles from change until it commits, so an edit holds from the next call for the member, their jobs and their
delegates, and for what's issued next (a key, a client, an invitation). A role held or invited is never removed
(`role.held`); an organization ended takes its roles with it.

**Why:** a B2B app with organizations and dealers under them asked that each organization shape its own roles (a dispatcher, a
regional manager) without a deploy, working at every dealer under it, with the app still deciding which words may be handed
out at all and no one able to hand out more than they hold. Roles as data is what every such app ends up writing, and written
by hand it's where privilege escalates: a role widened past its editor's words, a grant checked against a cached word list, an
edit that doesn't reach a running job. Holding it in Levee keeps the ceiling, the reach and the pin in the one path every call
already takes. The home is fixed so an organization's role never silently stops at a dealer that's attached, and a dealer's own
keep granting when it joins one; a dealer that leaves an organization stops being granted through its roles at the next call.
The kind is the type (`TenantRole`, a column of its own in storage) so no declared role's name can ever be read as a tenant's.

**Not:**
- **An issued key re-pinned to its issuer.** A key a member issued keeps the words it was issued after their role is edited:
  it's the tenant's credential, not the member's session, and is revoked like any other. Role edits hold for what's issued next.
- **The platform defining an organization's roles.** Defining and editing is the owning level's write; the platform lists an
  organization's roles to grant and invite them. Presets are the app's code calling `DefineAsync` from such a write; Levee
  ships none.
- **Roles inside roles, or a partition overriding its organization's role.** A role is a flat set of words.
- **Levee's administration listing an organization's roles.** Its operations carry a tenant's role (`TenantOrganizationRole`)
  where they carry roles; a staff page names one by the id an organization's own listing answers.
- **Removal while held, or cascading it.** A role is removed once no member it reaches holds it and no pending invitation
  there names it; a reference a partition kept after leaving the organization neither blocks the organization's removal nor
  ever grants again, an id being never reused.
- **A table policy of its own.** The runtime role reaches the roles through Levee's functions alone, each holding a role to its
  home from the transaction's pinned scope, as Levee's membership tables are held; the table has row-level security on and no
  policy, so a role granted it by mistake reads nothing.
