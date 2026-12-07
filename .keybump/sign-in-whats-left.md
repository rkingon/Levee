---
bump: minor
---

## Upgrading
- **An invitation's email is sent as the platform, `InvitationSender.Subject` (`levee.invitations`):** grant the delivery
  operation's access to it, `("<your-access>", { Subject: InvitationSender.Subject, Kind: SubjectKind.System }) => null`,
  which matches it as it's enqueued and as its job runs; until then an invitation is refused. `InvitationDelivery` gains
  `InvitedBy`. Deliveries already queued run as their inviter: keep the old grant, and give the operation's new member a
  default (`string? InvitedBy = null`), until they've drained; deploy every node before the old grant goes, since a node
  from before can't run a delivery enqueued as the platform.
- **Run `UpgradeLeveeSchema` and the grants:** a founding reads the audit by partition through a new index on it, built
  as the upgrade runs (on a large audit, a while), and probes every isolated table for the partition's rows. Index a
  table's scope column if it isn't, or a founding reads it whole.
- **Run the Tool's `LeveeIdentitySetup.MigrateAsync`:** sign-in's store keeps registrations waiting on their code and
  guests' links. An unconfirmed account from before is kept.
- **A Host route sending an operation whose input carries a `[Secret]` as a principal it makes there fails the build
  (LEVEE045):** make the link's principal where the app authenticates, from the token, and send as it; a sign-in that
  establishes its caller says so, `[Operation(..., SignsIn = true)]`.

## Levee
- **`[Operation(..., SignsIn = true)]`:** the operation that establishes who its caller is, the one a Host may send a
  credential to as a principal it makes ([LEVEE045](docs/rules.md#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler)).
- **An invitation's email whatever becomes of its inviter:** enqueued with the invitation and run as the platform
  (`InvitationSender.Subject`), the inviter named in its input (`InvitationDelivery.InvitedBy`)
  ([security](docs/security.md#an-invitation-by-address)).

## Levee.EntityFrameworkCore
- **A founding that sees everything written:** `scope.taken` also where the audit names the partition (from before writes
  were counted too), or any isolated table holds a row of it (a platform's write, a backfill's, raw SQL's), read as the
  platform for that check alone ([security](docs/security.md#a-tenant-founded-by-a-person)).

## Levee.Oxbow
- **A job of Levee's own enqueued as the platform:** the invitation's delivery, held to the queue's insert policy as the
  platform for its insert alone.

## Levee.Identity
- **An external login linked to an account that exists:** a login no account holds asks whether the person is new or has
  an account; having one, they sign into it and confirm adding the login, never added silently. The Logins page adds one
  within ten minutes of a sign-in and removes one, never the last way in that still works ([sign-in](docs/sign-in.md#an-external-login-added-to-an-account)).
- **An abandoned registration removed:** a password's registration whose code never came is removed by the sweep an hour
  on; an account unconfirmed by design is kept ([sign-in](docs/sign-in.md#the-providers-sweep)).
- **A guest beyond one browser:** a link the guest keeps brings another browser, or a cleared one, back to it, its key
  after a `#` that no server sees ([sign-in](docs/sign-in.md#guests)). A credential a lost or abandoned attempt attached to a
  guest ends when it becomes a person by another; a guest manages no passkeys or logins.

## Levee.Web
- **`/_levee/guest/link?returnUrl=` (`LeveeSignIn.GuestLinkPath`):** a guest's way back, made on the provider's page; a
  return comes back through `/_levee/guest?resume=1`, which takes that guest and never starts another ([webs](docs/web.md#signing-in)).

## Levee.Analyzers
- **LEVEE045:** a Host sending an operation whose input carries a `[Secret]` as a principal it makes there (inline, a local,
  a static or read-only field), unless the operation is `SignsIn`.

## Docs
- **Decisions:** an external login linked to an account that exists, an abandoned registration removed, a guest beyond one
  browser, a founding that sees everything written, an invitation's email whatever becomes of its inviter, built; a link's
  token checked by its handler, refused (built).
