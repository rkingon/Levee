# Deploying

## Levee decides

An app ships in an image of its own, written as any ASP.NET Core app's is, and Levee generates none: the base image, the
registry and the orchestrator are the hosting's. What Levee holds is the order and what has to be true of every replica:
the Tool migrates as the owner before any Host rolls, every connection to the database is verified TLS, and every
replica shares one key ring.

## You write

The Tool, run as the owner as a release task: an exception it doesn't catch ends it with a non-zero exit, which is the
rollout's stop.

<!-- snippet: tool-owner -->
```csharp
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is. Its content root is beside its build, where its appsettings files
// are copied, so they're read wherever it runs from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
```
<!-- end-snippet -->

In each Host, the key ring every replica shares:

<!-- snippet: deploy-key-ring -->
```csharp
// One key ring for every replica, under one application name: what one seals (a credential, a job's input, a cookie) the
// others open. Its keys are protected at rest as the hosting allows (a KMS key, a certificate).
var keyRing = builder.Services.AddDataProtection().SetApplicationName("examples");
if (builder.Configuration["DataProtection:Keys"] is { Length: > 0 } keys)
{
    keyRing.PersistKeysToFileSystem(new DirectoryInfo(keys)); // a volume every replica mounts
}
```
<!-- end-snippet -->

And an image for each process, the Tool's beside the Hosts', for example:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Acme.Billing.Host -c Release -o /out/host \
 && dotnet publish src/Acme.Billing.Tool -c Release -o /out/tool

FROM mcr.microsoft.com/dotnet/aspnet:10.0
COPY --from=build /out /app
# The database's CA, where its certificate doesn't chain to the OS's trust store.
COPY deploy/database-ca.pem /etc/ssl/certs/database-ca.pem
ENV Postgres__RootCertificate=/etc/ssl/certs/database-ca.pem \
    TMPDIR=/tmp
USER app
# The content root, where the host reads its published appsettings.json.
WORKDIR /app/host
ENTRYPOINT ["dotnet", "Acme.Billing.Host.dll"]
```

The release task runs the same image from the Tool's directory (`--workdir /app/tool`, `dotnet Acme.Billing.Tool.dll`),
so it reads its own settings.

## The image

- **Untrimmed.** EF Core, System.Text.Json and Levee reflect over the app's own types (its model, its contracts, the
  catalog), which trimming and native AOT take out without a build error: publish neither `PublishTrimmed` nor
  `PublishAot`.
- **The database's CA in it.** Outside Development every connection is `SSL Mode=VerifyFull`. Where the server's
  certificate doesn't chain to the OS's trust store (a managed database's own CA, a private one), its bundle goes in the
  image and `Postgres:RootCertificate` names its path ([TLS to Postgres](postgres.md#tls-to-postgres)).
- **A writable `TMPDIR` under a read-only root.** .NET writes its temporary files there, and ASP.NET Core a large request
  body it buffers: mount a writable volume (a `tmpfs`) and point `TMPDIR` at it, and the rest of the filesystem stays
  read-only.
- **A web's assets built by its publish.** `dotnet publish` of a web runs its Vite build, installing with the manager
  its lockfile names, so the build stage has Node and that manager ([the web](web.md)).
- **Settings from the environment or the secret store.** `Postgres:Host`, each login and every `[Secret]` setting are
  the deployment's, never a file in the image.

## The release

Old and new run side by side through a rollout, except where a release's upgrade says otherwise: 0.14 to 0.15 stops
every 0.14 process before its Tool runs ([From 0.14 to 0.15](#from-014-to-015)), and 0.16 to 0.17 rolls its queue's
workers first and holds an existing inbound root by holder in a deploy of its own ([From 0.16 to 0.17](#from-016-to-017)).

1. **The Tool, before the Hosts roll.** A one-off task of the release (a job, a pre-deploy hook), run as the owner
   (`Postgres:Logins:owner`) with the new release's image: the app's migrations, Levee's schema brought up to date,
   Oxbow's, the modules of Levee's own the app composes ([A module of Levee's own](modules.md#a-module-of-levees-own)),
   then the roles' grants ([setup, as the owner](postgres.md#setup-as-the-owner)). Every step is safe to run
   again, so a rerun after a failure picks up where the database is.
2. **Its failure is the rollout's stop.** A non-zero exit fails the release and no Host rolls, but the running Hosts keep
   serving on whatever the Tool committed before it failed: a migration a release ships has to be one the release before
   it still runs against (add first, remove a release later), as it has to be for any rollout where old and new run side
   by side.
3. **Then the Hosts.** Each checks the database as it starts, as the app's role, and doesn't start on one whose
   isolation doesn't hold ([its decision](decisions/database-checked-at-the-hosts-start.md)): it doesn't start, and
   the orchestrator's restart policy retries it. Where the queue's workers are a Host of their own, they roll first: a
   worker from before a release skips what a job keeps that it doesn't know, so it would run a job a credential's limited
   caller enqueued without that limit ([Sign-in](sign-in.md#clients)).

## Upgrading

An upgrade is a release like any other, its Tool first. Each step, in order:

1. **The tool and the packages, to one version.** `dotnet tool update levee.cli --version <version>` moves the app's tool
   manifest, and every `Levee*` `PackageVersion` in `Directory.Packages.props` moves to the same version. Just after a
   release, NuGet's cached list of versions can lag it: a restore answers `NU1102` (only the release before found), and
   `dotnet tool update` or `dotnet tool exec levee.cli@<version>` (a `new` from it too) that the version isn't found.
   `dotnet nuget locals http-cache --clear`, then run it again.
2. **What the release asks of the app.** Each of its **Upgrading** notes
   ([the changelog](https://github.com/rkingon/Levee/blob/main/CHANGELOG.md)) that names something the app declares (a
   long step's port, a sign-in setting, a polled source's roots) is done now, before anything rolls: some stop the build,
   some a Host's start, and some take a deploy of their own.
3. **The build.** A rule the version adds refuses what it holds, naming its fix.
4. **The release's migration, where it gives one** (below): a new migration of the app's, as the owner runs every other.
5. **The Tool, as the owner, before any Host rolls:** the migrations, then the modules of Levee's own the app composes
   (`LeveeSchema.Modules(LeveeComposition.Modules)`) and the credential leads (with API access), then Levee's grants (and
   Oxbow's, with jobs, and a drain's, with drains), then sign-in's store (`LeveeIdentitySetup.MigrateAsync`, then
   `LeveeIdentitySetup.Grants`, with Levee.Identity.Host), as it runs on every deploy
   ([the Tool, whole](postgres.md#the-tool-whole)). `dotnet levee db grants <app-role> [--jobs-role <jobs-role>]` only
   prints the grants' SQL, for a script the owner runs; it runs nothing. In development, `dotnet levee dev` runs the Tool
   and the grants.
6. **Then the Hosts**, as [the release](#the-release) rolls them, or, where the release's section below says so, started once
   the Tool is done, the old release stopped before it ran.

### From 0.36 to 0.37

0.37 ends a partition (a tenant closed) and a person's account (deleted by them), each from a write of the app's. Its schema,
its modules and sign-in's store all move. A Host of 0.37 starts only on its modules and sign-in's store, whether or not the
app ends anything, and only on its schema where its catalog declares an ending (`EndsPartition = true`). In order:

1. **The tool and the packages, to 0.37.0**, as for any release ([Upgrading](#upgrading)).
2. **The release's migration:** a new migration of the app's whose `Up` is `migrationBuilder.UpgradeLeveeSchema()`, and, where
   the app will end partitions, what each table held to a scope keeps or has removed once its partition ends
   (`KeepAfterEnding`, `RemoveAtEnding`, [Rows when a partition ends](postgres.md#rows-when-a-partition-ends)), in it or one
   of its own. Nothing checks a table until an ending meets a row of it, so a test ends a partition that wrote to every table.
3. **The Tool, then the Hosts**, as for any release: the migrations, the modules again (Levee.ApiAccess 6, Levee.Identity 5,
   Levee.Inbound 5, Levee.Invitations 7, Levee.Plans 2, Levee.Webhooks 4), Levee's grants, then sign-in's store
   (`LeveeIdentitySetup.MigrateAsync`, adding `20270101000000_AccountEndings`) and its grants (`LeveeIdentitySetup.Grants`). A
   0.37 Host refuses to start on an older module or without sign-in's new tables, and its readiness fails until the identity
   role's grants have run again. One whose catalog declares an ending refuses to start on a schema the upgrade didn't
   reach, naming a new migration; one whose catalog doesn't starts, and ends nothing.
4. **The Tool's membership and mapping writes at read committed**, Postgres's default: `LeveeOwner.GrantMembershipAsync`,
   `GrantParentMembershipAsync`, `AdoptClientAsync`, a platform write mapping a partition under a parent and
   `EnableScopeParents`' first mapping each refuse another isolation level (SQLSTATE 25001). A Tool that imports members in a
   repeatable-read transaction opens a read-committed one.
5. **Only then offer closing a tenant or deleting an account**, once every Host, queue worker and Tool runs 0.37 and no process
   of 0.36 is left: a 0.36 writer isn't held from an ending and can write into a partition as it ends, and a 0.36 Host doesn't
   read an account's ending and goes on honoring its tokens. An app that deploys by rolling runs both releases side by side
   as it rolls, so this is two deploys: the first moves every process to 0.37, with no operation that ends one; the second,
   once the first has finished, adds the operation (or whatever the app reaches it through). Each call refuses, changing
   nothing and naming its fix, where the schema, a module or the grants are older.

Roll back only the Hosts, and only before anything has ended: once a partition or an account has, a 0.36 Host reopens both
holes above.

### From 0.32 to 0.33

0.33 adds to Levee's schema the read a member's consent page lists the partitions they reach through an organization's
membership with (`levee_membership_reach`), beside what 0.32 reads, so a 0.32 Host runs beside 0.33 ones on the upgraded
database and its image stays the rollback: roll back the Hosts only. In order:

1. **The tool and the packages, to 0.33.0**, as for any release ([Upgrading](#upgrading)).
2. **The release's migration:** a new migration of the app's (`dotnet ef migrations add Levee033`) whose `Up` is
   `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's; add
   `using Levee.EntityFrameworkCore;` to the file `dotnet ef` writes).
3. **The Tool, then the Hosts**, as for any release: the migrations, the modules and Levee's grants, which grant the runtime
   role the read. Until both have run, a Host taking third-party clients starts, and its consent page offers a member only
   the partitions they hold a membership of their own in, as 0.32 did, saying so once in a warning that names this fix; it
   offers the rest from the next page after the grants run, with no restart. One taking none sees nothing.

Through the rolling deploy, a consent page a 0.33 Host showed is answered by 0.33 Hosts alone: a 0.32 Host refuses its
answer (`access_denied`, the request answered), and the client starts the connection again. A page a 0.32 Host showed,
answered by a 0.33 one, comes back to the page, nothing granted. Consents given and tokens issued under 0.32 hold as they
are, and refresh as before.

**A whole organization's connections** (`t.ParentConnections()`, [Sign-in](sign-in.md#a-whole-organization)) are off until
the Host turns them on, and need nothing more of the database than the steps above: the Tool's grants teach the queue's guard
their jobs' kind. Turn them on last:

4. **Every Host that validates, introspects, redeems or revokes tokens, and every queue worker, on 0.33.** A 0.32 Host makes
   no caller of such a token and redeems none, but neither lists nor revokes its consent on Connected apps, and its
   introspection would answer it active; a 0.32 worker never runs such a job, but can spend its attempts on its unknown kind
   and discard it.
5. **Then `t.ParentConnections()`**, with the app's `[SignedIn(Caller.ParentDelegate)]` record, its policy's arm, and
   `t.ParentNames(...)` where its organizations have names.

To roll a Host or a worker back below 0.33 once it's on, turn it off first, let the queue drain, and retry as staff any such
job a 0.32 worker discarded once the workers are back on 0.33. A Host that turns it off honors no such token from then on,
and still lists and revokes such consents.

### From 0.26 to 0.27

0.27 inserts, cancels and retries a job through Oxbow's own functions (`oxbow_job_insert`, `oxbow_job_cancel`,
`oxbow_job_retry`), which Oxbow's schema version 4 adds, so a webhook's, a poll's and a socket's job and a staff retry wake
their queue as they commit. Version 4 adds three functions and changes no table, so 0.26 Hosts (Oxbow 1.2) run on it, and
0.27's functions keep 0.26's signatures and answers: the release rolls as any does. In order:

1. **The tool and the packages, to 0.27.0**, as for any release ([Upgrading](#upgrading)); an app that pins Oxbow's packages
   pins 1.3.0.
2. **Oxbow's version 4, before the modules and the grants.** A Tool that runs `LeveeJobsSchema.Create()` every deploy, as
   the scaffold's and [the Tool, whole](postgres.md#the-tool-whole) do, applies it itself. An app whose own migrations
   install Oxbow's tables adds a migration running it, `migrationBuilder.Sql(LeveeJobsSchema.Create())`, which applies
   Oxbow's migrations past the version installed (a range of `OxbowSchema.GetMigrations` written in would fail on a fresh
   database an earlier migration already took to version 4). A queue at another prefix runs, once, against each database at version 3, the SQL of
   `OxbowSchema.GetMigrations(3, 4, "public", "<prefix>")`: a repair as the owner, never a migration a fresh database replays.
   Passing tests don't show the migration is there: a test's database is made fresh, where an earlier migration that calls
   `OxbowSchema.GetMigrations(0)` already reaches version 4, while a database deployed under 0.26 stays at 3.
3. **The Tool's modules and grants**, as every deploy. Without version 4 each refuses, naming step 2, and commits nothing,
   so the running 0.26 Hosts keep their functions; a 0.27 Host doesn't start on such a database either.
4. **Then the Hosts.**

### From 0.24 to 0.25

0.25 holds a set of roles a member and an invitation where 0.24 held one: Levee's schema keeps the declared ones by name in
`declared_roles`, each 0.24 row's role its one element, the roles tenants define in `levee_tenant_role` and by id in
`tenant_roles` (none, on every row upgraded), and Levee.Invitations' schema is at version 6. The membership and
invitation calls answer sets, so **no 0.24 process runs on the upgraded schema** (a member's every call fails, never more
than it held) and a 0.25 Host doesn't start on one the upgrade didn't reach: this upgrade is a deploy of its own, with no
Host of either release serving members while it runs. In order:

1. **The tool and the packages, to 0.25.0**, as for any release ([Upgrading](#upgrading)).
2. **What the build asks of the app:** every role it grants, invites or reads is a set
   (`GrantAsync(subject, ["<YourRole>"], ct)`, `InviteAsync(address, ["<YourRole>"], expiresAt, ct)`, `member.Roles`,
   `context.Roles`, `invite.Roles`, an email naming them by `invite.RoleNames`), and a call naming Levee's administration's
   operations sends `Roles` as a list of `{"$type": "declared", "name": "<YourRole>"}` (and reads `{"$type": "tenant"}` too).
   A grant names only roles whose every word its granter holds, so a member who granted a greater role than their own is
   refused it now ([A subject in many scopes](security.md#a-subject-in-many-scopes)).
3. **The release's migration:** a new migration of the app's (`dotnet ef migrations add LeveeRoleSets`) whose `Up` is
   `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's; add
   `using Levee.EntityFrameworkCore;` to the file `dotnet ef` writes).
4. **Drain, then stop every 0.24 process:** each Host and each worker, and the jobs in flight. An app that changes its
   invitation delivery operation's input to carry the set (`invite.Roles`) works the queued deliveries off under 0.24 first,
   or keeps the old field readable. Once the migration below commits, keep 0.24 stopped: a failure in the modules or the
   grants after it is fixed and the 0.25 Tool run again, never 0.24's.
5. **The Tool:** the migrations, the modules (Levee.Invitations to version 6) and Levee's grants. A Tool whose migration left
   out `UpgradeLeveeSchema()` stops at the grants with this fix (`RoleSetsNotInstalled`), as a 0.25 Host's start does.
6. **Then the 0.25 Hosts.** A resumable stream's position from 0.24 was bound to the role it was read as, so its reader
   reads it again from the start, once.

### From 0.24.0 to 0.24.1

0.24.1 moves sign-in's module (`Levee.Identity`) to schema 4: a read of whether a staff grant would match an address,
which invite-only's admission asks, beside what 0.24.0 reads. Levee's own schema is as 0.24.0 left it, and the app writes
no migration. In order:

1. **The tool and the packages, to 0.24.1**, as for any release ([Upgrading](#upgrading)).
2. **The Tool, then the Hosts**, as for any release: the modules and Levee's grants. Until both have run, every 0.24.1 Host
   that composes `Levee.Identity`, staff declared or not, refuses to start, naming this fix (`ModuleOlder`). A 0.24.0 Host
   runs as before on schema 4, so the 0.24.0 image stays the rollback: roll back the Hosts only, never the Tool, since the
   0.24.0 Tool refuses to install schema 3 over 4.

Under `o.SignIn.InviteOnly()` with `o.Staff()`, a live staff grant now admits a new account for an address it would match,
as a pending invitation does ([Invite-only](sign-in.md#invite-only)). An app that meant invitations alone to make its staff's
accounts revokes its domain grants and the address grants no one has taken, and invites them instead.

### From 0.23 to 0.24

0.24 adds to Levee.Invitations' schema (version 5) the read an accepting write that names its invitation is told the
invited address by, beside what 0.23 reads, so a 0.23 Host runs beside 0.24 ones on the upgraded database and its image
stays the rollback: roll back the Hosts only. Levee's own schema is as 0.23 left it. In order:

1. **The tool and the packages, to 0.24.0**, as for any release ([Upgrading](#upgrading)).
2. **The Tool, then the Hosts**, as for any release: the modules and Levee's grants. Until the modules have run, a Host that
   composes invitations doesn't start, naming this fix (`ModuleOlder`); one that composes none starts as before.

Nothing the app wrote has to change. Invite-only sign-in, the provider's hint and an accept that names its invitation are
each the app's to take up ([Invite-only](sign-in.md#invite-only)).

### From 0.22 to 0.23

0.23 adds to Levee's schema the record of a recorded meter's reports (`levee_usage`) and its writer, beside what 0.22
reads, so a 0.22 Host runs beside 0.23 ones on the upgraded database and its image stays the rollback: roll back the
Hosts only. In order:

1. **The tool and the packages, to 0.23.0**, as for any release ([Upgrading](#upgrading)).
2. **The release's migration:** a new migration of the app's (`dotnet ef migrations add Levee023`) whose `Up` is
   `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's; add
   `using Levee.EntityFrameworkCore;` to the file `dotnet ef` writes).
3. **The Tool, then the Hosts**, as for any release: the migrations, the modules and Levee's grants, which grant the runtime
   role the reports' read and writer once the holder's reads are on them. Until the grants have run, a Host declaring a
   recorded meter (`[Meter(..., Recorded = true)]`) doesn't start, naming this fix; one declaring none starts as before.

Nothing the app wrote has to change.

### From 0.21 to 0.22

0.22 adds to Levee's schema a consent's line (two columns of a grant, and the confirm that continues a consent beside
0.21's, which stays), to the inbound module (its version 4) a cursor bound to its consent, and to the events module (its
version 3) a drain's cursor counting its batch in flight's failures. In order:

1. **The tool and the packages, to 0.22.0**, as for any release ([Upgrading](#upgrading)).
2. **The release's migration:** a new migration of the app's (`dotnet ef migrations add Levee022`) whose `Up` is
   `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's; add
   `using Levee.EntityFrameworkCore;` to the file `dotnet ef` writes). Until it runs, Hosts start and poll as before, a send
   fenced at generation 0 is answered as 0.21 answered it, and a confirm declared continuing
   (`ConfirmContinuingAsync`) is refused, naming this fix.
3. **The Tool, then the Hosts**, as for any release: the migrations, the modules
   (`LeveeSchema.Modules(LeveeComposition.Modules)`), Levee's grants and a drain's. A Host of 0.22 composing drains
   doesn't start on the events module 0.21 installed. A 0.21 Host runs beside 0.22 ones on the upgraded database (it
   confirms consents through 0.21's confirm, and drains as before), its image the rollback: roll back the Hosts only.

It brings the inbound module to version 4 too: a polled cursor is bound to its root's row and, where the root keeps an
OAuth grant, to that grant's consent. The same run of the Tool installs it. A cursor 0.21 kept has no binding: one of a
root with a grant is read from nothing at its first claim (its first page again, once, each child's too; a source whose
first page means "from now" skips what arrived since its last 0.21 poll, once), one without a grant is adopted as it
stands. Through the rolling deploy a 0.21 Worker never claims a cursor a 0.22 one bound to a grant, and its fan-out sweeps
only cursors none bound: roll every Worker to 0.22 for the binding to hold for every cursor.

Nothing the app wrote has to change. Where it applies:

- **A send fenced at generation 0** (`ProviderCredential.Granted(grant, generation)` with a generation read before any
  consent) is answered `provider.consent_required` while none stands, no longer `provider.consent_superseded`.
- **A drain whose events can't all be delivered:** a refusal (`access.denied`, `input.invalid`) is rejected on its own and
  the rest delivered, where 0.21 retried the whole batch forever; a transient failure still retries unless the drain sets
  `DrainOptions.Attempts` ([Product events](events.md)).
- **An `IHeldOperation` whose `HolderKey` is `""` or null** names no holder, where 0.21 counted it held and refused it to
  anyone but the platform.

### From 0.20.1 to 0.21.0

0.21.0 adds to Levee's schema: a consent's staged tokens beside the one that stands, and an attempt's sign-in, access
word and the holder it's for, each a column or a function added beside what 0.20 reads. 0.20's writers of an attempt and
of a consent's end are kept as wrappers for this release, so a 0.20.1 Host runs beside 0.21 ones on the upgraded database,
finishes the consents it began, and its image stays the rollback: roll back the Hosts only. In order:

1. **The tool and the packages, to 0.21.0**, as for any release ([Upgrading](#upgrading)).
2. **What the build asks of the app,** only where it maps a person's consent for a holder: its signed-in record declares
   `ISessionPrincipal` (a record taking `string SessionId`, which Levee's generated mapper fills from the token's `sid`),
   and the begin and finish one `MapLeveeConsent` maps both declare `Holders = Holders.Consent` under one access word
   ([LEVEE254](rules.md#levee254-a-persons-consent-for-a-holder-is-begun-and-finished-under-one-access-word)). Nothing else the app
   wrote changes: `OAuthConsentRequest` and `OAuthConsentCallback` keep their positional constructors.
3. **The release's migration:** a new migration of the app's (`dotnet ef migrations add Levee021`) whose `Up` is
   `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's;
   the file `dotnet ef` writes lacks `using Levee.EntityFrameworkCore;`: add it), then Levee's grants, as the Tool runs
   them every deploy.
4. **The Tool, then the Hosts**, as for any release. Map a person's consent for a holder, or a consent the app confirms,
   only once every Host runs 0.21: a 0.20.1 Host finishes neither.

What changes at run time with nothing the app wrote:

- **Attempts and consents no one decided on are swept past their lifetime**, by Levee's jobs, or with no queue worked by
  the owner's `LeveeSchema.SweepExpiredKeys()`; an attempt in flight across the upgrade, and its cookie, finish after it.

### From 0.20.0 to 0.20.1

0.20.1 gives the app no migration and changes neither Levee's schema nor Oxbow's: the tool and the packages to 0.20.1,
the Tool as every deploy runs it, then the Hosts, as for any release ([Upgrading](#upgrading)). A 0.20.0 Host runs beside
0.20.1 ones on the upgraded database, and the 0.20.0 image stays the rollback.

What the build asks of the app, where it applies:

- **Oxbow 1.2.1:** an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` in its own
  `Directory.Packages.props` pins 1.2.1, which `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take.
- **`LeveeWebPaths.SignIn` is `string?`:** code that reads `o.Paths.SignIn` and passes it where a `string` is expected
  sees a nullable warning (an error under warnings as errors): read it as
  `o.Paths.SignIn ?? o.Paths.SignInAgain ?? throw new InvalidOperationException("No sign-in path.")` (`MapLeveeSignIn`
  refuses to start with neither), or keep the path the app set. A web that sets it, or leaves it, works as it did.

What changes at run time with nothing the app wrote:

- **A job's cancel, or a queue's pause or resume, acts only on what its row says** (Oxbow 1.2.1): a node told to by
  Oxbow's control message reads the job's `cancel_attempted_at` or the queue's `paused_at` and acts on that, so a role that
  can't write the row (the app's runtime role) cancels, pauses or resumes nothing by the message alone. It holds once
  every Host that works the queue runs 0.20.1; a 0.20.0 Host still acts on the message alone. `IJobs.CancelAsync` and
  staff's cancel behave as before ([the decision](decisions/oxbow-control-messages-held-to-the-queue.md)).
- **The paths beneath the app's own sign-in page answer a session that just ended as no one:** where the web names
  `o.Paths.SignInAgain`, for the thirty seconds a session's cookie is read as ended, a request to a path beneath the page
  (`/log-in/verify`), any method, runs as an anonymous visitor, where 0.20.0 answered it as ended (a GET or an htmx
  request sent to the page, anything else refused as unauthenticated). A path that only begins with the page's name
  (`/log-in-x`) and one Levee answers beneath it (a path it maps, the provider's callback) keep their answer. An endpoint
  of the app's beneath the page that isn't a sign-in step and relied on the ended answer moves elsewhere
  ([Webs](web.md#in-production)).

New, and opt-in: `o.Paths.SignIn = null` beside `o.Paths.SignInAgain` is a web that signs in only on its own page, mapping
no provider sign-in ([the decision](decisions/a-web-signs-in-only-on-its-own-page.md)). Each web replica answers by its
own build, so roll every replica of a web before relying on either sign-in change.

### From 0.19 to 0.20

0.20.0 brings Levee.Invitations' and API access' schemas to version 4 and adds one function to Levee's own,
`levee_parent_end`, each a function added beside what 0.19 reads, so a 0.19.1 Host runs beside 0.20 ones on the upgraded
database and the 0.19.1 image stays the rollback: roll back the Hosts only, and don't rerun the 0.19.1 Tool on the
upgraded database, which refuses modules a newer release recorded. Sign-in's store gets no migration of its own. From 0.19.0, [From 0.19.0 to 0.19.1](#from-0190-to-0191) holds
too: the Tool's `LeveeIdentitySetup.MigrateAsync` adds 0.19.1's constraints, which a 0.20 Host checks for. In order:

1. **The tool and the packages, to 0.20.0**, as for any release ([Upgrading](#upgrading)).
2. **What the build and the start now ask of the app,** each named where it fails:
   - **An MCP server that sends over the wire (`LeveeMcpOptions.Send`) sets `List` too, or it refuses to start:**
     `o.List = (request, ct) => ...` sends `GET /ops` over the same wire as `Send`, as the same caller, and hands back its
     answer as it came (`Error.FromResponseAsync` reads a failure), and its `tools/list` shows each caller what the platform
     lists them ([MCP options](clients.md#options)). Where the platform's Host serves a `[Gated]` operation, one whose
     `[OperationMetadata]` holds a type, one with a metadata attribute put on twice, or one with two whose names differ
     only by namespace or the `Attribute` suffix, roll that Host to 0.20 before the MCP server: a 0.19 Host's `GET /ops`
     fails listing one, and the server's `tools/list` answers that error until it runs 0.20.
   - **An in-process MCP server's `tools/list` asks `Principal` who's listing** whenever it lists a tool of Levee's, and
     lists as `GET /ops` does, within the credential's access words
     ([What a caller is shown](security.md#what-a-caller-is-shown)). Where neither the access policy nor an admission
     answers listing and no operation is listed to staff alone, it used to list every tool asking no one: now a
     `Principal` that throws for a `tools/list` request (no tool's parameters) fails the listing with
     `caller.unconfirmed`, as a call does, and one that maps a presented credential or a signed-in user to no one lists
     none. A request that presented nothing and maps no one is still listed every tool there.
   - **An MCP client that reads a refused `tools/list` by its JSON-RPC code:** a caller's refusal is now coded as its HTTP
     status (`401` unauthenticated, `403` access not granted, `429` too many), no longer `-32603`; a server's failure
     (`caller.unconfirmed`) stays `-32603`. The message is Levee's problem body, as before.
   - **An action's own `Accept` is the only one sent:** `WithHeader("Accept", ...)` no longer also asks for
     `application/json` (`text/event-stream` for a streamed send). An action that relied on both names both:
     `WithHeader("Accept", "application/vnd.acme+json, application/json")`.
   - **An app's own `IMemberships`** compiles as it is, and refuses `EndParentAsync` with the fix until it implements it.
   - **A pipeline test's fixture for a Host on Levee.Identity sets up sign-in's store:** the `identity` role,
     `LeveeIdentitySetup.MigrateAsync`, its grants and the Host's `Postgres:Logins:identity`, as
     [the fixture](testing.md#you-write) does, before the Host is built. A fixture written before 0.20 that skips them
     fails the Host's start, as a deploy would.
3. **The release's migration, required before the app ends an organization** (`IMemberships.EndParentAsync`,
   [An organization ended](security.md#an-organization-ended)), and harmless to every other: a new migration of the app's
   (`dotnet ef migrations add Levee020`) whose `Up` is `migrationBuilder.UpgradeLeveeSchema()`
   (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's), which installs `levee_parent_end`
   (the file `dotnet ef` writes lacks `using Levee.EntityFrameworkCore;`: add it). Until it
   runs and Levee's grants follow, `EndParentAsync` refuses, changing nothing, with that fix; the modules install without
   it, and nothing else reads it.
4. **The Tool, as the owner, before any Host rolls,** as every deploy runs it: the migrations, then
   `LeveeSchema.Modules(LeveeComposition.Modules)`, which brings Levee.Invitations and Levee.ApiAccess to 4 (an
   organization's pending invitations and its clients ended with it), then Levee's grants, then sign-in's store
   (`LeveeIdentitySetup.MigrateAsync`, then `LeveeIdentitySetup.Grants`). A 0.20 Host refuses to start on a module of an
   earlier version, on a sign-in store short of its newest migration, and where its identity login can't reach the
   database to check, each naming the fix.
5. **Then the Hosts**, as [the release](#the-release) rolls them. Every replica, 0.19 and 0.20 alike, shares the Data
   Protection key ring under one application name ([Every replica](#every-replica)); a 0.20 Host now logs a Warning naming
   that fix where its key ring can't open a code another sealed.
6. **Once every replica runs 0.20, a deploy of its own** for what a 0.19 replica can't answer:
   - **An authenticator app as a password's second factor** (`SignInMethods.SecondFactorBy(...)`,
     [An authenticator app as the second factor](sign-in.md#an-authenticator-app-as-the-second-factor)): a 0.19 Host
     can't check an authenticator's code, so a flow it's handed answers as a code that didn't sign in, and its own password
     sign-in follows what its own build declares.
   - **Flags answered by the app's own flag service** (`IFlagSource`,
     [A flag from the app's own flag service](plans.md#a-flag-from-the-apps-own-flag-service)), registered in every
     process that dispatches: a 0.19 replica reads `Levee.Plans` alone. While it rolls out, by version or by
     configuration, have it answer null (or what `Levee.Plans` answers) for each flag moving to it, until every process
     has it. An app on `Levee.Plans` alone gates and lists as it did.

What changes at run time with nothing the app wrote:

- **The count of wrong tries ends only with the sign-in:** where a code follows the password
  (`Passwords(secondFactor: true)`), every wrong password and code counts towards lockout until the code is proved, and a
  code-only sign-in or a first-party grant ends the count only once nothing else refuses it (lockout, `CanSignInAsync`,
  the app's sign-in decision). Each serving Host ends it as it runs: until every replica runs 0.20, a step a 0.19 replica
  answers ends it as 0.19 did (its password step, a code before the app's checks), and a code it redeems is checked
  against the account as the page found it, its wrong guess counted only if the browser waits.
- **`CodesPerClientPerHour` counts a client address's requests**, each one whatever came of it, where it counted the codes
  sent, so a visitor asking for addresses past their own hour's codes reaches it sooner; a 0.19 Host's requests aren't
  among them during the rollout. A visitor past it is told so, on the Code, second-factor and Register pages, and keeps
  the code already sent.
- **A bare 401 or 403 from the platform is the caller's:** `Levee.Client` and `Error.FromResponseAsync` read one with no
  body (the Host's authentication refusing an expired key before any operation reads it) as `unauthenticated` or
  `access.not_granted`, where `Levee.Client` read `platform.unreachable`; a failure's body past 1 MiB is
  `platform.unreachable`. An app that answered `platform.unreachable` there (a retry, an "unavailable" page) sees the
  caller's kind instead, and a web's htmx region the platform refuses so goes to sign in, and back.
- **Codes from a 0.19.0 Host during the rollout:** a 0.19.1 or 0.20 Host stamps a code after the address's last one, a
  0.19.0 Host its own clock's time. Beside a 0.19.0 Host whose clock runs behind, the code it sends after a newer Host's
  isn't the live one (the earlier is, on every Host), and one at the very same stamp leaves both live, until the last
  0.19.0 Host stops: roll through 0.19.1, or keep the replicas' clocks together.
- **A consent at a sub-scope, where the app offers them** (`t.Subscopes(...)`, [A sub-scope](sign-in.md#a-sub-scope)): a
  0.19.1 replica answers and refreshes a consent a 0.20 replica offered at `acme:live`; a request started on a 0.19.1
  replica offers the partitions alone.
- **A `[Gated]` operation nothing answers refuses the Host's start** as it starts, not only when the dispatcher is first
  made.
- **`GET /ops` lists a `[Gated]` operation, and an operation whose metadata repeats or shares a name,** each of which
  failed the whole listing; a type in metadata is written as its full name. Every listing that answered before answers
  the same.

An app's `AGENTS.md` from an earlier `dotnet levee new` still names the version it was scaffolded at and copies text of
that version's brief: nothing reads it as Levee's, but an agent may. Delete the version and the two copied paragraphs, or
leave the file as it is; `dotnet levee brief` is always the pinned version's.

### From 0.19.0 to 0.19.1

0.19.1 gives the app no migration and changes Levee's own schema in nothing: the tool and the packages to 0.19.1, the
Tool as every deploy runs it, then the Hosts, as for any release ([Upgrading](#upgrading)). The Tool's
`LeveeIdentitySetup.MigrateAsync` adds check constraints to sign-in's challenge table
(`identity.levee_sign_in_challenges`), three: its tries never below none (`attempts >= 0`), verified only with a code and
a verification lifetime past it, redeemed only once verified. Adding them reads the table's rows, holding it until
they're checked; the sweep keeps it to the last minutes' challenges. Every row a 0.19.0 Host writes holds them, so a 0.19.0 Host runs beside 0.19.1
ones on the upgraded database, and the 0.19.0 image stays the rollback, its Tool leaving the constraints as they are.

Every Host replica, 0.19.0 and 0.19.1 alike, shares the Data Protection key ring under one application name
(`SetApplicationName`), as any release's must ([Every replica](#every-replica)): a sign-in code is sealed under it, and a
Host under another name answers the right code as wrong, logging nothing (a first-party check, since 0.19.0,
`invalid_code`).

What changes at run time with nothing the app wrote:

- **One live code per address and purpose, whatever a replica's clock reads:** a 0.19.1 Host stamps a code after the
  address's last one for the purpose, in its turn, so the code issued last is the one live. A 0.19.0 Host still stamps
  its own clock's time: while one serves beside 0.19.1 ones, a code it issues behind a stamp from a clock running ahead
  isn't the live one (the earlier code still is), and two at one stamp are both live. It holds of the codes issued once
  every Host runs 0.19.1.
- **A visitor is counted by one address on every page:** the Code, Register and second-factor pages, the device code's
  tries and client registration count an IPv4 address mapped into IPv6 as the IPv4 one, as a first-party send and a guest
  already did, so a visitor's codes from the pages and from first-party sends fall under one hourly cap. For the hour
  after the roll, what a 0.19.0 Host's pages counted under the mapped form isn't counted against the IPv4 one.

### From 0.18.2 to 0.19.0

0.19.0 adds sign-in's challenge table (`identity.levee_sign_in_challenges`), migrated by the Tool's
`LeveeIdentitySetup.MigrateAsync` as every deploy runs it, the identity role's grants reaching it with the rest of the
schema; the app's own migrations get nothing of it. The tool and the packages to 0.19.0, the Tool, then the Hosts
([Upgrading](#upgrading)). Nothing an app wrote has to change, a 0.18.2 Host runs beside it on the migrated database,
and the 0.18.2 image stays the rollback; nothing first-party is reachable until a client is registered so. The Host maps
one path more, `/connect/challenge`, for every app: an app whose own endpoint has it moves the Host's
(`o.Paths.Challenge`).

To sign people in from the app's own pages ([first-party sign-in](sign-in.md#first-party-sign-in-server-to-server)):

1. **The Host and every replica of the web, on 0.19.0.** The web's helpers ask the provider's `levee_challenge_endpoint`,
   which a 0.18.2 Host's discovery doesn't name: against one, a send or a check answers `sign_in.unavailable`; mid-roll, a
   step a 0.18.2 replica answers (404 at the challenge endpoint, `unsupported_grant_type` at the grant) is
   `sign_in.refused`. A web that read discovery while its Host was still 0.18.2 reads it again as it finds the endpoint
   missing, at most every 30 seconds (`RefreshInterval`), in the background: the request that finds it missing may still
   answer `sign_in.unavailable`, and, while requests keep coming, one within about 30 seconds of the Host's roll, once
   discovery is read from it, signs people in, with no restart.
2. **The Tool registers the web first-party:** `WebClientAsync(..., guests, firstParty: true, ct)` (a native app,
   `NativeClientAsync(..., firstParty: true, ct)`), and a code method the address needs is declared (`EmailCodes`,
   `SmsCodes`). Registering first-party is the app's own clients alone: never a third party's.
3. **A native app's Host registers an `IFirstPartyAttestation`**, which refuses evidence it saw before: without one, a
   public client is refused every step.
4. **The app's decision**, where it decides by how a person signed in, reads `SignInAttempt.FirstParty`, asked at the
   sign-in and at every refresh.

`connect/challenge` takes the web's credentials by HTTP Basic, as the token endpoint does, or in the body, one way; its 401
names Basic (`WWW-Authenticate`), so a client that waits to be asked sends them then. A challenge whose code's tries are spent answers `sign_in.code_expired`: the page sends a new code, never a wait
([the codes](reference/errors.md)). A database a pre-release build of 0.19 migrated (one from `main` before 0.19.0) has
an earlier `SignInChallenges`, with no `registration` column: a development or trial database is made again; one 0.18.2
migrated never ran it.

What changes at run time for every Host and web, first-party or not:

- **`connect/guest/end` answers on every Host:** 0.18.2 answered it 404, unread, wherever guests weren't declared; 0.19.0
  authenticates a web there on every Host, since it ends a first-party session too, and a session made before the Host
  stopped declaring guests or codes still ends (a web over its own session store asks it as it signs out). A proxy or WAF
  rule that expected 404 there lets it through to the Host.
- **A web reads the provider's discovery again sooner:** `AddLeveeSignIn` sets `OpenIdConnectOptions.RefreshInterval` to
  30 seconds, the wait before an endpoint found missing or a signing key not known asks for discovery again (the handler's
  default is 5 minutes).
- **A guest start that reserves its guest's credential answers `307`, not `503`:** from a browser holding a session that
  isn't live (its person signed out, say), `SignInAsGuestAsync`'s `guest.unavailable` answered through
  `LeveeResults.Failure` or a fragment's failure is a `307` to the same address, `levee_reserved=1` added to its query,
  which the browser follows with the same method and body, and that try makes the guest: one action, where 0.18.2 needed
  the form sent twice ([Webs](web.md#in-production)). An app or test that matched the first answer's `503` sees it only
  on a second miss: a try already sent again that still presents no reservation, or one sent before a sign-out that
  retired the reservation it carried; an app answering the failure itself answers it as before. The post runs twice, so
  an endpoint does nothing before the start it wouldn't do again. A `fetch` with a streamed body can't follow a 307: send
  a form's `FormData`.
- **A proxy in front of the web passes the `levee_reserved` query parameter** ([Every replica](#every-replica)).
- **A fragment's failure keeps the cookies its response set:** a post or page fragment whose render fails (`OrFail`, a
  load's failure) used to clear every header; the cookies already set on its response are kept, as an endpoint's failure
  keeps them (but an antiforgery cookie minted for the form it was rendering), and the answer isn't stored.

A sign-out sent before the browser held its reservation, landing between a guest's move into the reservation and its
first write there, leaves that guest signed in: the browser's next request is that guest, and signing out again ends it
([why](decisions/a-guest-start-the-browser-sends-again.md)).

### From 0.18.1 to 0.18.2

0.18.2 changes no schema and gives no migration: the tool and the packages to 0.18.2, the Tool as every deploy runs it,
then the Hosts, as for any release ([Upgrading](#upgrading)). A 0.18.1 Host runs beside it on the same database, and the
0.18.1 image stays the rollback.

What changes at run time with nothing the app wrote:

- **A third-party client's consent form another tab's sign-in outdated is its page again:** answered after the same
  account signed in again elsewhere, it goes back to the consent page with `?expired=1` and a fresh token, nothing
  granted, where 0.18.1 sent the client `access_denied` ([the pages](sign-in.md#the-pages)). Another account's answer is
  still refused to the client. While 0.18.1 Hosts serve beside 0.18.2 ones, which answer a consent depends on the Host
  the form posts to.

### From 0.18.0 to 0.18.1

0.18.1 turns on staff through any MCP client, reads every decision Levee makes about who a request is from what its own
schemes answered, whatever the Host's pipeline does after them, and holds a staff connection's standing where its calls
run. It has no migration of its own (one where 0.18.0's upgrade never ran, step 4) and moves sign-in's module to schema
3. A 0.18.0 Host runs beside 0.18.1 on the upgraded database; staff connections are turned on in a deploy of their own,
once no 0.18.0 Host serves. In order:

1. **Before anything rolls, what runs beside what.** The 0.18.1 Tool runs before any 0.18.1 Host, as every deploy does;
   a 0.18.0 Host on the upgraded database runs as before (sign-in's functions keep their signatures and answers,
   0.18.1's are new ones beside them), and the 0.18.0 image stays the rollback. While both serve:
   - a provider page (sign-in, consent, account, the staff pages) or a Host consent's form rendered by one and posted to
     the other is refused as an expired form and asks again: 0.18.1 binds those forms to the sign-in that rendered them;
   - a 0.18.0 Host refuses a staff delegate's token, and whatever it revokes of a staff connection (its consent on
     Connected apps, or its authorization as it refuses the connection's refresh) it revokes the authorization and
     tokens alone, leaving the connection's standing row live: its tokens are dead, but a credential's receipt it asked
     for before can still be taken by its staff member until the receipt or the connection runs out.

   So staff connections stay off (step 6) until every Host that validates, introspects or revokes tokens or consents,
   and every queue worker, runs 0.18.1.
2. **The tool and the packages, to 0.18.1**, as for any release ([Upgrading](#upgrading)).
3. **What the start and a request now refuse,** the patch's breaks, each deliberate, each where 0.18.0 let a Host's own
   pipeline decide who a request was. A Host that maps as the scaffold and the docs do changes nothing:
   - **An `IAuthenticationService` or `IPolicyEvaluator` of the Host's registered after Levee's refuses the start**, its
     Fix in the message: register it above `AddLeveeHost(...)` (and above `AddLeveeDevelopment()` /
     `AddLeveeApiKeys()`), where Levee's wraps it (`AddScoped` for the service, `AddTransient` for the evaluator). Under
     an evaluator of the app's, an endpoint whose policy names a Levee scheme, or names none where the default is
     Levee's, maps no one: leave policy evaluation to ASP.NET Core's, and put what the evaluator did in middleware or an
     authorization requirement ([startup checks](reference/startup-checks.md)).
   - **Beside Levee.Identity, an `IAntiforgeryAdditionalDataProvider` registered after Levee's refuses the start:**
     register it above `AddLeveeHost(...)`, where Levee keeps its data beside the Host's own.
   - **MCP over the legacy SSE transport, or with `PerSessionExecutionContext`, is answered no one** for listing and
     calling alike. Fix: the streamable HTTP transport with its default per-request execution context.
   - **A Levee scheme's result put in the place of the endpoint's own is no one, answered 401:** on an endpoint
     authenticating by the default scheme, another of Levee's schemes' result the Host authenticates and sets (as its
     `IAuthenticateResultFeature` or `http.User`), a result it copies, renames, builds or merges with another success,
     and a user set by middleware after Levee's scheme authenticated. Fix: name the scheme in the endpoint's policy
     (`RequireAuthorization(new AuthorizationPolicyBuilder(scheme).RequireAuthenticatedUser().Build())`), or make it the
     default; where a Levee token is meant, name one scheme, not a Levee scheme beside another that also succeeds.
   - **The mapping reads the token's caller, not the Host's transformation of it:** an `IClaimsTransformation` that
     renames or rewrites a Levee token's caller still shapes `http.User` for the app's own reads, but the caller is the
     token's. A mapping that makes a record wider than its credential (an API key or a delegate mapped to a plain
     member) maps no one: make the record the credential's kind, its `[SignedIn]` shape.
   - **A credential Levee's scheme refused in any policy evaluation of the endpoint's run refuses the request**, the
     Host's own (middleware's, an authorization result handler's) included, though another scheme succeeded: a token
     meant for the app's scheme alone goes where no Levee scheme is evaluated. The other way, an endpoint whose policy
     names only the app's own scheme (an app JWT beside Levee.Identity) maps by it where Levee's default scheme refused
     the same bearer token, which 0.18.0 answered 401.
   - **`IStaff.RevokeAsync` of a grant a call in flight holds, from a call another call's handler sent, throws
     `conflict`**, nothing revoked (0.18.0 waited 5 seconds, then answered `store.contention`): revoke from a call of
     its own, or again once the holding call returns.

   What the Host's own authentication code still decides, and what Levee defends whatever it does, is [the
   decision](decisions/the-hosts-authentication-pipeline-is-trusted.md).
4. **The Tool, as the owner, before any 0.18.1 Host starts,** as every deploy runs it ([the Tool,
   whole](postgres.md#the-tool-whole)): `LeveeSchema.Modules(LeveeComposition.Modules)` brings Levee.Identity to schema
   3 (a staff connection's standing, a row per connection), and a 0.18.1 Host refuses a database at 2, naming the fix.
   Its `LeveeSchema.Grants` now refuses a schema 0.18.0's upgrade never reached (`levee_policies_read_once()` missing: a
   `Levee018` recorded without `UpgradeLeveeSchema()`), before any 0.18.1 Host rolls and keeping nothing its transaction
   ran, so the 0.18.0 Hosts keep running. Fix: add a new migration as the owner (`dotnet ef migrations add
   LeveeUpgrade`) whose `Up` is `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` for a schema
   of the app's) and run the Tool again; the applied empty `Levee018` isn't run again, so the call can't go in it. A
   schema 0.18.0's upgrade reached, or one made fresh, needs nothing. The refusal is one line with its Fix in the
   message: the scaffold's Tool writes it and exits 1, and an existing Tool can do the same around its grants (`catch
   (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.RaiseException)`, writing
   `refused.MessageText` and any `refused.Hint`, then `Environment.ExitCode = 1`).
5. **Then the Hosts,** as [the release](#the-release) rolls them, the queue's workers first. A 0.18.0 Host runs beside
   them, as step 1 has it.
6. **Staff through any MCP client, a deploy of its own,** once every Host and worker runs 0.18.1 and no 0.18.0 Host
   serves ([Staff through any MCP client](sign-in.md#staff-through-any-mcp-client)). In 0.18.0, `t.Staff()` failed the
   build (LEVEE180) and both it and `.LeveeStaffAccess(...)` refused the start; 0.18.1 takes them:
   - `o.ThirdPartyClients(t => t.Staff(...))` beside `o.Staff()`, on every replica that serves the provider before staff
     connect: a replica not taking them refuses a connection's code or refresh token for good. A connection lasts an
     hour from its fresh sign-in with no refresh token, `s.Duration` changing it; `s.Refreshes(lasting)` keeps it going
     by refresh tokens to `lasting` from that sign-in (`t.Staff(s => s.Refreshes(TimeSpan.FromHours(8)))`, a working
     day's);
   - `.LeveeStaffAccess(...)` on the resource, beside its mark, naming the words it offers staff;
   - the `[SignedIn(Caller.StaffDelegate)]` record LEVEE180 asks for, granted its words in the access policy as staff's
     are;
   - `SignInAs.Staff` for a third-party client in the sign-in decision, under the platform's grant. A staff member's
     client connected as a member before then is refused at its next code exchange or refresh, its consent revoked: they
     connect it again, selecting staff words.

   An app that doesn't take staff connections does none of this.

What changes at run time with nothing the app wrote:

- **A member delegate's stream ends once its consent is revoked**, as a staff connection's does, and an MCP call the
  resource gate reads is held to 1 MiB (413) however it was buffered.
- **A Development token's member fields are its own claims as its form gave them**, whatever a transformation makes of
  them.
- **A Host consent's form under `Levee.Identity.Session` is bound to that one sign-in:** one rendered before the same
  person signed in again is refused as expired and asks again
  ([a Host's consent](connections.md#a-users-consent)). The vendor's return keeps the browser's antiforgery cookie, so a
  form open in another tab still posts, unless the app's own page it lands on mints a token on every request.

### From 0.17.2 to 0.18.0

0.18.0 moves every policy of Levee's to read each of its calls once a statement, and adds staff's administration as
modules of Levee's own. It upgrades Levee's schema and six modules' schemas, and a 0.18 Host composing a module doesn't
start until the database holds it at its package's version, naming the fix. In order:

1. **Every reader of the database on 0.17.2 first.** Each Host, each queue worker and the image a rollback would deploy
   runs 0.17.2 before 0.18's migration runs: the migration moves each table's policies to a form 0.17.2 reads and 0.17.0
   doesn't. On a moved database a 0.17.0 Host refuses its own tables at its start, and one already running fails closed
   where it reads a table's policy, binding a sealed row, an OAuth grant or a child to its root, while what reads none (a
   consent begun) still runs ([the decision](decisions/the-scope-policy-read-once-a-statement.md#the-rollout)). No Tool
   can see the fleet, so this is the deployment's to hold. From 0.17.0 or 0.17.1, every reader moves to 0.17.2 first
   ([From 0.17.1 to 0.17.2](#from-0171-to-0172)). Its migration may run then, or be left to 0.18's, which fills the
   ledgers' keys too and holds both ledgers, reads included, until it commits: a million idempotency keys and a million
   once markers took about 17 minutes ([measured](decisions/the-scope-policy-read-once-a-statement.md#measured)), so a
   large ledger is better upgraded in 0.17.2's deploy, apart from 0.18's.
2. **The tool and the packages, to 0.18.0**, as for any release ([Upgrading](#upgrading)).
3. **What the build and the start now ask of the app,** each named where it fails:
   - **A Host activates the Host sides it references through its generated `AddLeveeHost` and `MapLeveeHost`**
     (LEVEE196, [A module of Levee's own](modules.md#a-module-of-levees-own)).
     `builder.Services.AddLeveeIdentity(configuration, environment, o => …)` becomes
     `builder.AddLeveeHost(host => host.Identity(o => …, auth => auth.AddGoogle(…)))`; `.AddLeveeApiKeys()` becomes
     `o.ApiKeys()` (`o.ApiKeys(asDefault: true)` where Levee.Identity isn't served and keys are the default scheme); each
     `app.MapLeveeWebhook<TSource>(pattern[, root])` becomes `o.Webhook<TSource>(pattern[, root])`; and
     `app.MapLeveeIdentity()` becomes `app.MapLeveeHost()`, after `UseAuthentication()` and `UseAuthorization()`. A
     worker or a Tool that references no Host side, or a Tool that references Identity's for `LeveeIdentitySetup`, changes
     nothing.
   - **A drain names its login, and the Tool grants the drains the app declares.** `d.DataSource = _ =>
     LeveeDataSource.Create(configuration, environment, "drain")` becomes `d.Login = "drain"`. The Tool calls the
     Composition's registration on a collection of its own, as a Host does (`var registered = new ServiceCollection();
     registered.Add<YourApp>(configuration, environment);`), and replaces `LeveeSchema.DrainGrants(drain)` with
     `LeveeSchema.Drains(roles)`, the roles the settings give each login of `LeveeOwnerPlan.Of(registered).DrainLogins`,
     in the grants' transaction after `LeveeSchema.Grants` and Oxbow's ([the Tool, whole](postgres.md#the-tool-whole)).
     Its first run reads the drains an earlier release granted; a role no drain names any longer loses what a drain's
     grants gave it, and a login merely in the settings grants nothing. An app with no Composition, or a drain kept on a
     connection string or a data source of its own, keeps its drain's grants by hand.
   - **A pipeline test's database makes the drains the app declares, no longer the modules it composes.**
     `LeveePostgres.StartAsync` made a `drain` role wherever `Modules` held Levee.Events; now a fixture whose Host
     declares a drain sets `Plan = LeveeHostPlan.Of<Entry>((services, configuration, environment) =>
     services.Add<YourApp>(configuration, environment))` beside `Modules`, the Composition's registration over the settings
     its `WebApplicationFactory<Entry>` Host reads, and one whose drain reads on
     `d.ConnectionString = postgres.Drain` sets `DrainRole = "drain"`; one whose Hosts run no drain sets `DrainRole =
     null`. Where Levee.Events is referenced, options that install modules and say neither fail the build (LEVEE211):
     an initializer, or a `with` on options the build sees made (a `new`, or a field or property of the project's own
     initialized with one); options made from options it can't see, and a Host given neither, don't start, naming
     `LeveePostgresOptions.Plan` ([What the database holds](testing.md#what-the-database-holds)).
   - **An organization's invitation has its own delivery where a partition's is declared.** Levee.Invitations serves the
     staff's invite to an organization (`levee.invitations.invite`), and an organization's invitation is delivered by
     `DeliverToParents` alone, never a partition's `Deliver`. A composition declaring `Deliver` alone fails the build
     (LEVEE212) where the build sees its whole `o.Invitations(i => ...)`, and doesn't start where it doesn't: declare
     the organization's email beside it, `.DeliverToParents(invite => new <YourSendOrganizationInvitation>(invite.Id,
     invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy))`, an operation of its own declared
     as the partition's is.
   - **An operation or access word beginning `levee.` is Levee's** (LEVEE261): an app's operation named `levee.…` or
     `levee_…`, or declared with a word `levee.…`, fails the build. Rename it for the app's own area, minding its old
     name's clients (`dotnet levee diff`). No key or client is issued a `levee.` word either (`access.reserved`, and
     `LeveeOwner.AdoptClientAsync` throws).
   - **Two operations sharing an MCP tool's name fail the build** (LEVEE103): `a.b_c` and `a_b.c` are one tool, refused
     now in every composition root, Contracts project and web, not only where the app served MCP, and a catalog made at
     run time is refused at start, naming each. Rename the newer one.
   - **A module's operations are the platform's staff's** ([A module's operations](modules.md#a-modules-operations)):
     refused `access.staff_only` to anyone but staff before the access policy is asked, then granted as a module grants
     (`request.ModuleGranted`). Keep the scaffold's `_ when request.ModuleGranted => null` arm; refuse one of them in an
     arm above it, and open one to other callers with `o.BeyondStaff<TOperation>()`, which the policy then decides.
   - **A module's sender is granted its deliveries by its module:** the policy's arms granting
     `{ Subject: InvitationSender.Subject, Kind: SubjectKind.System }` and `WebhookSender`'s grant nothing more, so take
     them out (refuse a delivery in an arm above `ModuleGranted`'s to veto it). A delivery's handler that sends another
     of the app's operations as the sender (`context.Principal`) is refused it (`access.not_granted`). It sends it as the
     platform where the app composes, never by making the principal itself (LEVEE021): the handler takes an interface of
     the app's, which a Composition class implements by sending through the `Dispatcher` as `new
     SystemPrincipal("<your-sender>")`, made there and handed to nothing, and the policy grants that subject the operation
     ([the shape](operations.md#a-record-that-outlives-its-operations-rollback)).
   - **A user's consent is mapped by one call** (LEVEE253,
     [a user's consent](connections.md#a-users-consent)). `LeveeConsent.Begin` and the callback-only
     `MapLeveeConsent(callback, finish[, caller])` are gone:
     `app.MapLeveeConsent<YourFormPage>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new
     ConnectDrive(connection, tenant), "/connections/drive/callback", callback => new ConsentDrive(callback))` in a web,
     a Host's with `LeveeIdentitySession.Scheme, LeveeSignIn.Principal` after it. The begin's
     `MapPost(...).DisableAntiforgery()` route and the form page's own `MapGet` are deleted; the form's page is a
     `LeveePage<ConsentFormState>` rendering `<PostForm To="@State.Connect">` (or, where `State.Connect` is null, a link to
     `State.Continue`), Levee's plain form where a Host names none. A second form on the same callback is
     `.Form<YourOtherFormPage>(path, begin)`. A Host that passed a delegate (`Func<HttpContext, Principal?>`) names its
     cookie's scheme and maps its `ClaimsPrincipal`. A callback that isn't one literal path of its own (a template, under
     a group whose prefix has a parameter, or mapped by two consents) refuses the start. So does a refusal with no page to
     answer it: a web names its page where it composes, `o.Pages.ConsentRefused<YourConsentRefusedPage>()` (as since
     0.17), and a Host registers antiforgery, `services.AddAntiforgery()`, or names its pages,
     `services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>())`.
   - **A Host that adds an external sign-in scheme declares external logins** (LEVEE280, where the build sees the scheme
     added with a display name, the one the sign-in page offers it by; the start refuses one added out of its sight): `builder.AddLeveeHost(host => host.Identity(o =>
     o.SignIn.ExternalLogins(), auth => auth.AddGoogle(…)))`, or the scheme taken out
     ([External logins the app supplies](sign-in.md#external-logins-the-app-supplies)).
   - **`IMemberships`, `IApiKeys` and `IRegisteredClients` gained members** (`ParentsAsync`; `IssueAsync`, `RevokeAsync`
     and `ListAsync` at a `CredentialTarget`), each defaulting to a throw with its Fix, so an app's own implementation
     compiles; implement them where they're called.
   - **A founding is held to its caller's words:** `IMemberships.FoundParentAsync` fails `access.beyond_issuer` where the
     caller's credential (a back office's client, an API key) doesn't hold every word the top role
     grants, or is bound to a scope key. A back office that founds organizations is issued the top role's words, or founds
     as staff signed in.
   - **A published catalog records the modules' new operations.** Where a Host publishes `catalog.json` and composes a
     module that now serves `levee.*` operations (staff's administration, below), `dotnet levee check` stays red, naming
     them as added, until `dotnet levee catalog <Host project> --write` records the build's catalog; commit it with the
     upgrade, then run the final `dotnet levee check`.

   What an app takes up when it chooses, in this release or a later deploy:
   - **A provider's key split out of its settings** (LEVEE270, [Vendor calls](providers.md#its-settings)), so Development
     stops asking for a key it never sends. Before:
     `[Settings("AcmeMail")] internal sealed partial record AcmeMailSettings(Uri Url, [property: Secret] string Key);`
     with `.AddHttpMessageHandler<AcmeMailAuth>()`. After: `[Settings("AcmeMail")] internal sealed record
     AcmeMailSettings(Uri Url);` beside `[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi))] internal sealed partial record
     AcmeMailKey([property: Secret] string Key);`, registered
     `services.AddLeveeProvider<AcmeMailApi, AcmeMailSettings>(s => s.Url).AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key
     => key.Key))` (`Header`, `Headers`, `Basic` or `Query` where the vendor reads it there), the handler deleted. The key
     keeps its configuration key (`AcmeMail:Key`): a deployment sets nothing new. A client-credentials client kept as a key
     is `AddLeveeClientCredentials<AcmeSettings, AcmeClient>(s => s.TokenUrl, c => c.ClientId, c => c.Secret)`.
   - **Staff's administration:** the organizations', members', invitations' and credentials' operations come with
     Levee.Organizations, Levee.Invitations and Levee.ApiAccess, the inbound, webhooks and drains operations with their
     modules, and the jobs' and the audit's with a reference to `Levee.Admin` from the project that declares the app's
     context ([admin](admin.md)). A destructive change is approved call by call (`IApprovals`, Levee.Identity's for
     staff): granting or revoking a member's role, revoking an invitation, a key or a client, retrying or cancelling a
     job, and replaying a vendor's delivery, a webhook or a drain's rejected event. Founding an organization and inviting
     a member run as sent. Issuing a key or a client answers a receipt: the staff person takes its secret on the Host's
     credentials page, never through the call.
   - **Staff through any MCP client arrives in 0.18.1:** in 0.18.0 `t.Staff()` fails the build (LEVEE180; suppressed,
     the Host's start still refuses it), and a mapping's `.LeveeStaffAccess(...)` refuses the Host's start, each told to
     take it out; staff work through their own sign-in at the Host, where the administration, the
     Approvals page and the Credentials page are theirs
     ([Staff through any MCP client](sign-in.md#staff-through-any-mcp-client)).
   - **A subscription resumed where its reader was** (`IResumableSubscriptionHandler`,
     [Resuming a stream](subscriptions.md#resuming-a-stream)): its positions are sealed under Data Protection, so the
     Hosts share a key ring ([one key ring](#every-replica)). A Host with none logs a warning with its `Fix:` as it
     starts and reads those streams whole. One whose ring is its own seals and opens them, but a reader resuming on
     another replica is sent the stream whole, as a reset: the first time a Host is sent a position sealed under a key
     its ring doesn't hold (neither the key it seals with nor one its key manager keeps from before a rotation), it logs a
     warning with its `Fix:`. Rings that give every key one id, as an ephemeral provider's do, can't be told apart, so a
     Host on one is never warned. Upgrade every web
     replica before the Hosts serve a resumable subscription to it: a 0.17 web sends a feed's opening items again on a
     reconnect.
   - **An organization's members writing its own rows at its level**, in place of a write handed to the platform as them
     (an `IPlatformRenames`-style port, `SystemPrincipal(member)`, a role read under a lock of the app's own): an
     `IParentScopedOperation` input naming the organization, `[Operation("organizations.rename", "<your-access>", Level =
     ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]`, its handler loading and changing
     the row itself, the member's role there granting it and the database holding the membership (LEVEE124,
     [An organization's own rows](security.md#an-organizations-own-rows)). Each table it writes is opened with
     `migrationBuilder.EnableScopeParentWrites("<table>", "OrganizationId")` in place of `EnableScopeParentIsolation` (on
     the projects' table, its organization column: a member renames a project there and never makes, moves or removes
     one), and the platform twins (`*_for_member`) and the port are deleted. It ships in a deploy of its own, step 7.
4. **The release's migration:** one, whose model change may be none (`dotnet ef migrations add Levee018`):
   `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's). It
   moves each policy one of Levee's installers wrote (0.15.0 to 0.17.2) to
   the read-once form, adds the membership directory's functions, replaces the job-end functions so an end Oxbow decided
   waits on a staff retry, and lets an organization's members read its audit at its level. The policies' move is the
   catalog's, no row rewritten, but altering a policy holds its table `ACCESS EXCLUSIVE` until the migration commits:
   each table with a policy of Levee's waits for the transactions reading it and holds back the ones after it, so run it
   where a pause of the app's reads is fine, with a `lock_timeout` where a long reader could hold it. It's one transaction,
   so a failure leaves every policy as it was; applied as a script, `psql -1 -v ON_ERROR_STOP=1`, never statement by
   statement ([Postgres](postgres.md#setup-as-the-owner)). A policy of the app's own under Levee's name is left as it is,
   unless it's exactly what an installer of Levee's wrote (its name, table, command, roles and predicates): that one is
   moved too, admitting what it did ([the decision](decisions/the-scope-policy-read-once-a-statement.md)).
   A `Levee018` recorded without the call passes 0.18.0 unnoticed: the Tool migrates and the Host starts, its policies
   still read per row. From 0.18.1 the Tool's `LeveeSchema.Grants` refuses that schema on the deploy, before any Host
   rolls, and a Host refuses to start on it; a migration already applied isn't run again, so add a new one whose `Up` is
   `migrationBuilder.UpgradeLeveeSchema()` (with Levee's schema named, as above).
5. **The Tool, as the owner, before any 0.18 Host starts,** as every deploy runs it
   ([the Tool, whole](postgres.md#the-tool-whole)): the migrations, Oxbow's schema, the roles, then
   `LeveeSchema.Modules(LeveeComposition.Modules)`, which brings up each module the app composes: Levee.Identity to 2 (a
   destructive call's approvals), Levee.Invitations to 3 and Levee.ApiAccess to 3 (the directory's pending invitations,
   credentials the platform names and their receipts), Levee.Inbound to 3, Levee.Webhooks to 3 and Levee.Events to 2
   (staff's functions); then Levee's grants, Oxbow's (the queue's staff functions: until they're run, the queue's admin
   operations are refused with the fix, `dotnet levee db grants <app-role> --jobs-role <jobs-role>` printing them for a
   script) and the drains' (`LeveeSchema.Drains`); then sign-in's store. The runtime role now reaches staff's admin
   functions, each refusing any transaction but the platform's that Levee's admin operations mark.
6. **Then the Hosts,** as [the release](#the-release) rolls them, the queue's workers first. A 0.17.2 Host runs beside
   them on the moved database, and the 0.17.2 image stays the rollback.
7. **A table opened to an organization's members, a deploy of its own:** once every Host, worker and image the app could
   roll back to runs 0.18, the migration that opens it (`EnableScopeParentWrites`) and the operation that writes there.
   An earlier Host's write at an organization's level writes none of its rows, and an earlier Host proving that table (an
   inbound connection, a sealed row) refuses it. Tables left under `EnableScopeParentIsolation` keep their policies, and
   an earlier Host proves them as before.

What changes at run time with nothing the app wrote:

- **Each policy reads Levee's calls once a statement:** a statement over many of one tenant's rows takes about a third of
  the time, one the policy alone narrows about a quarter. A row refused by row-level security is `scope.violation` whatever
  language the server speaks (`lc_messages`).
- **A child's policies are compared with its root's as Postgres stores them:** a policy of the app's that reads a column's
  type (`tenant > 0`, `pg_typeof(tenant)`) over a child's scope column of another type than its root's (a `bigint` under an
  `integer`) now refuses the start, naming the policy and the types. Fix: in a migration, drop the child's policies, move
  its column to the root's type and make them again, or write the policy to read each column's text. A child replayed
  from SQL a 0.17 CLI printed, under a root 0.18 installed, is refused at the start until a later `UpgradeLeveeSchema()`
  moves it.
- **An app's own policy admitting by `levee_parent()`** now admits a member's tracked save at an organization's level,
  which Levee refused before it reached the database: check what it admits. Once the migration runs, an organization's
  members read the audit of writes made at its level, those from before the upgrade included (its membership and
  invitation changes, their inputs redacted as kept).
- **A consent's form is at its page's own address:** its begin is a `POST` to the form's path, and a consent with no
  `returnUrl` comes back to the form's page, no longer the mount's root. A begin whose vendor redirect URI isn't the
  callback the call maps answers `NotBegun` 500 (logged `ConsentCallbackElsewhere`). The callback's path, its cookie and
  attempts are unchanged, so a consent begun before the deploy finishes after it. The query name `levee-consent-step` is
  Levee's on a consent's form page.
- **`Identity:Issuer` is the issuer where `o.Issuer` isn't set:** a Host whose configuration sets it and whose code didn't
  read it now issues its tokens under it; a web's provider address and every client's keep working where it's the Host's
  own public address.
- **A provider Development answers itself is never connected** (a stand-in, `Off`, `Drop`, a delivery captured): no
  client-credentials exchange is made and its transport refuses every send. Where a send may reach the vendor (any
  environment but Development, `--real`, `--record`, `Sandbox`, `Local`, `Real`, and a test faking the vendor's wire with
  `AddLeveeVendorWire`, whose configuration now sets the key), a `KeyOf` key is asked for as the Host starts.
- **A job enqueued from 0.18 keeps what it runs (`levee:operation`) and, with a discard, the attempts it waits for
  (`levee:attempts`) in its metadata,** so staff see it by name; one queued earlier is shown by its envelope, and a sealed
  one Oxbow ended isn't run again.

### From 0.17.1 to 0.17.2

The release's migration, `migrationBuilder.UpgradeLeveeSchema()` in a new migration of the app's, keys the idempotency
keys and once markers by their whole key's SHA-256, so a key of any length fits, its subject, operation, key, scope and
holder together ([the decision](decisions/a-ledger-key-of-any-length.md)). As 0.17.1's did, it adds a column to each,
fills it by an update and rebuilds each key, holding both tables, reads too, until the migration commits, for as long as
their rows take: meanwhile a call that reaches either waits for the commit, failing past its command timeout. After it,
0.17.0 and 0.17.1 Hosts work against the upgraded schema as before, so the Hosts roll as any release's do.

From 0.17.0, upgrade straight to 0.17.2 by the same migration: it rebuilds 0.17.0's keys as 0.17.2's at once, so the key
at the limit that refuses 0.17.1's upgrade ([From 0.17.0 to 0.17.1](#from-0170-to-0171)) is kept and answered as before.

Run the Tool first, as for any release: a 0.17.2 Host starts on a schema not yet upgraded and serves as its release does,
so a key past that release's limit (on 0.17.0's, a long holder's, sent with an idempotency key or marking an effect once)
still fails its write there, Postgres's `54000`, until the migration has run. Nothing at start refuses the old schema.

In Development, Levee.Web names each cookie for its checkout, so a browser signed into a web there under 0.17.1 signs in
again, and a guest it held starts afresh; outside Development every name is as it was
([the decision](decisions/a-webs-cookies-per-checkout-in-development.md)).

### From 0.17.0 to 0.17.1

The release's migration, `migrationBuilder.UpgradeLeveeSchema()` in a new migration of the app's, keys the idempotency
keys and once markers by a holder's key in place of the holder whole, so a holder of any length fits
([the decision](decisions/a-holder-of-any-length-in-the-ledgers.md)). It adds a column to each, fills it by an update and
rebuilds each key, holding both tables until the migration commits, for as long as their rows take: meanwhile a call
that reaches either (one sent with an idempotency key, or marking an effect once) waits for the commit, failing past
its command timeout. After it, 0.17.0 Hosts work against the upgraded schema as before, so the Hosts roll as any
release's do, but for one key: at Postgres's 2,704-byte index entry, its holder 32 bytes or more and compressed below
32 in it, whose SHA-256 takes a few bytes more. 0.17.0 took it; after the upgrade its claim is refused (Postgres's
`54000`, the entry's size named), from either release, and one 0.17.0 kept refuses the upgrade, as one transaction,
changing nothing, until that row is gone: swept once its lifetime ends, or deleted by the owner, which lets that key's call, or
that marker's effect, run again. Run the migration again then, or upgrade straight to 0.17.2, which keeps it
([From 0.17.1 to 0.17.2](#from-0171-to-0172)).

Run the Tool first, as for any release: a 0.17.1 Host starts on a schema not yet upgraded and serves as 0.17.0 does, so
a holder past the old limit still fails its write there until the migration has run. Nothing at start refuses the old
schema: a patch's Host runs on its minor's.

An app scaffolded before 0.17.1 keeps what it has: nothing of the scaffold is rewritten. To take what a new one ships, pin
`dotnet-ef` beside `levee.cli`, add the design-time factory and a first migration calling `AddLeveeSchema()`
([Migrations](postgres.md#migrations)), and give its Tool the roles and grants of
[the Tool, whole](postgres.md#the-tool-whole).

### From 0.16 to 0.17

0.17.0 moves features out of Levee's core into modules of Levee's own, each a package the app references where it uses
the feature ([A module of Levee's own](modules.md#a-module-of-levees-own), which lists each with its schema's version),
and upgrades Levee's schema, which its migration brings up whether or not a Host would start without it. A 0.17 Host
composing a module doesn't start until the database holds it at its package's version or later, its functions granted,
naming the fix; what else the upgrade adds is asked for where it's used (a held call's idempotency key on a schema without
the holder is refused). Every table, row and queued job is kept; a module's install takes over what 0.16's core made. The release's notes (its **Upgrading**, in
[the changelog](https://github.com/rkingon/Levee/blob/main/CHANGELOG.md)) say what each feature asks; in order:

1. **The packages, where the app uses the feature.** Each module from the Adapter project that declares the app's context
   (LEVEE210 names it), its Host side from each Host that serves it (LEVEE196 holds what the Host calls of it, LEVEE198
   its module composed):
   - sign-in: `Levee.Identity` there, and `Levee.Identity.Host` in place of `Levee.Identity` in the Host that signs people
     in and in the Tool, for `AddLeveeIdentity`, `MapLeveeIdentity` and `LeveeIdentitySetup`, which LEVEE235 names where
     the compiler can't (CS1061, CS0103) ([its decision](decisions/levee-identity-as-a-module.md));
   - API keys, registered clients or credential leads: `Levee.ApiAccess`, and `Levee.ApiAccess.Host` in a Host calling
     `AddLeveeApiKeys()` ([its decision](decisions/api-access-as-a-module.md));
   - a vendor's deliveries (`AddLeveeInbound`): `Levee.Inbound`, and `Levee.Inbound.Host` in a Host calling
     `MapLeveeWebhook<TSource>` ([its decision](decisions/a-vendors-deliveries-as-a-module.md));
   - `IInvitations` or an accepting write (`Joins = Join.Invited`): `Levee.Invitations`, its delivery moved to
     `o.Invitations(i => i.Deliver(...))` ([its decision](decisions/invitations-a-module-of-levees-own.md));
   - product events' drains: `Levee.Events`, each drain moved to `o.Events(e => e.Drain(...))`
     ([its decision](decisions/product-events-drains-as-a-module.md)).

   `Levee.Webhooks` and `Levee.Plans` are new, referenced the same way once the app uses them. A web's sign-in pages
   (`LeveePage<TState>`, `<PostForm>`) come from `Levee.Pages` through `Levee.Web`, unchanged.
2. **The build.** Beside the references, it refuses a hand-written consent's authorization request, PKCE verifier or
   callback (LEVEE250 to LEVEE252: [a user's consent](connections.md#a-users-consent)), and an input naming its holder on
   an operation a client calls (LEVEE215).
3. **What the build can't see.** An operation declaring `Effects.External` alone that changes the app's data through a
   Levee port (an endpoint's subscription, a key, a membership, a job it enqueues) is refused as it calls it: it declares
   `Effects.Write` ([its decision](decisions/a-change-held-to-a-declared-write.md)). Levee's dev sign-in page is
   `/dev/sign-in` (`o.Paths.DevSignIn`), and nothing of 0.17's answers under `/_levee/`
   ([its decision](decisions/every-route-0-17-maps-at-the-apps-path.md)). A webhook's route is left to routing: one
   mapped where the operations' `POST {name}` takes the same requests (`/ops/{connection}`) is answered ambiguous at its
   first delivery, so map it apart ([one check for every route](decisions/one-check-for-every-route-levee-maps.md)). A
   web that maps a consent's callback (`MapLeveeConsent`) doesn't start until it names the page a refusal answers with
   (`o.Pages.ConsentRefused<...>()`), and its begin's route is marked `.DisableAntiforgery()`, the begin checking the
   form's token itself, so an expired form reaches that page ([its decision](decisions/a-consents-refusal-is-the-apps-page.md)).
4. **The release's migration:** one, whose model change may be none (`dotnet ef migrations add Levee017`):
   `migrationBuilder.UpgradeLeveeSchema()`, which records the modules and carries the holder.
5. **The Tool, as the owner, every step of every deploy, in this order:** the app's migrations; Oxbow's schema, with jobs;
   the roles; the modules the app composes, `LeveeSchema.Modules(LeveeComposition.Modules)`, which a Tool from before
   0.17 adds; the credential leads, with API access (`LeveeSchema.CredentialLeads`); then Levee's grants, Oxbow's after
   them with jobs (`LeveeJobsSchema.Grants`), and a drain's (`LeveeSchema.DrainGrants`) with drains, its role made with
   the others; then sign-in's store, with Levee.Identity.Host ([the Tool, whole](postgres.md#the-tool-whole)). Nothing reads the Tool for the modules' call;
   the database is what's checked. A Host doesn't start until each module it composes is installed at its package's
   version and granted, and `dotnet levee dev`, once the Tool ran, refuses a module the app composes that isn't installed
   at that version. So a Tool without the call is refused where the modules aren't installed yet (except a module
   another step installs, as `LeveeSchema.CredentialLeads` does API access), and passes unnoticed where an earlier run
   installed them, until a release raises a module's version. A drain's role from 0.16 holds the same grants, so
   it's granted again as it was; a Host whose drain's role lacks them doesn't start, naming the step. A pipeline test's
   database installs the same: `Modules = LeveeComposition.Modules` on `LeveePostgresOptions`, which makes and grants the
   drains' role with the events module, and `CredentialLeads` where the app declares them.
6. **Then the Hosts, the queue's workers first:** a worker from before reads no holder, so every process that works the
   queue runs 0.17 before a producer enqueues a held job. A Host from before runs beside the new ones, with two limits:
   a tenant's webhook endpoints are subscribed only once every process that writes runs 0.17, since an earlier writer
   names no event to the audit and its writes record no delivery; and `dotnet levee dev` and the Host it runs move
   together.
7. **An existing inbound root held by holder, a deploy of its own:** once every Host runs 0.17, the migration that holds
   it (`EnableScopeHolderIsolation`), then every Host restarted, each proving its roots as it starts
   ([a vendor's delivery bound to a held root](decisions/a-vendors-delivery-bound-to-a-held-root.md)).

### From 0.15 to 0.16

0.16.0 changes no table, Levee's or Oxbow's: no migration of its own. What it asks of an app is its build's, and of
`dotnet levee dev`. In order:

1. **The tool and the packages, to 0.16.0:** `dotnet tool update levee.cli --version 0.16.0`, and every `Levee*`
   `PackageVersion` in `Directory.Packages.props` to 0.16.0. An app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or
   `Oxbow.DataProtection` pins 1.2.0, which `Levee.Oxbow` and `Levee.Testing` take.
2. **Each provider says what it uses in development, or the build stops:**
   [LEVEE205](rules.md#levee205-a-provider-declares-what-it-uses-in-dev) names every `[Provider]` of a project that ships
   with neither a stand-in nor a `Dev =`, which every provider written for 0.15 is. A test project's provider (a
   `UnitTest`, `PipelineTest`, `BrowserTest` or `TestSupport` project's) needs neither. For each, one of:
   - a stand-in beside it, the default: `[StandIn(typeof(<YourApi>))] internal sealed class <YourApi>StandIn :
     I<YourApi>StandIn`, the interface Levee generates from its actions, a member answering each that isn't a delivery
     ([in development](providers.md#in-development));
   - `[Provider("<your-provider>", Dev = DevUses.Sandbox)]` (the vendor's test environment), `Local` (an emulator), `Off`
     (every action failing as the vendor down), `Drop` (only where every action answers nothing,
     [LEVEE206](rules.md#levee206-drop-is-for-a-provider-that-answers-nothing)) or `Real` with its `Because`
     ([LEVEE207](rules.md#levee207-development-reaching-the-real-vendor-says-why));
   - for a provider that sends mail, texts, pushes or a tenant's webhooks, each action marked
     `[Delivers(DeliveryChannel.Email)]` (`Sms`, `Push`, `Webhook`) with its capture registered where the provider is
     (`services.AddLeveeDelivery<TClient, TBody>(nameof(TClient.Action), body => new DevDelivery([...]) { ... })`, a
     third type argument, the vendor's record, for an action that reads one): a provider whose every action is a
     delivery needs no stand-in (a stand-in `generate adapter` wrote for it goes, since its interface no longer has the
     member), and what it sends lands in `dotnet levee dev`'s inbox, a sign-in code among it ([the inbox](dev.md#inbox)).

   A provider whose sends are authorized by a user's OAuth grant takes `Sandbox`, `Local` or `Real`, an endpoint its
   grant reaches: Development refuses a stand-in, `Off` or `Drop` for it as the Host starts, before its token is had
   ([in development](providers.md#in-development)).
3. **The pipeline tests:** a pipeline test's Host runs as Development, so a provider whose wire the test doesn't fake
   (`AddLeveeVendorWire`) is now answered as it declares: its stand-in, `Off`'s outage, `Drop`'s nothing, or the endpoint a
   `Sandbox`, `Local` or `Real` provider's Development settings name. A faked wire is the test's alone, as before. An
   external sign-in scheme still needs what its handler asks for there (`Google:ClientId` and `Google:ClientSecret` for
   `.AddGoogle(...)` in a Host that registers it, else every request is 500), since only `dotnet levee dev` stands a
   provider in for it
   ([what a fixture sets](testing.md#you-write)).
4. **The Tool and the Hosts**, as [Upgrading](#upgrading) runs them, the Hosts rolled as any release's: no data moves.

What keeps working: every table and row, a queued job, a credential issued; a web's sessions in its provider's store,
so a browser signed in under 0.15 stays signed in, its cookies the same; each route and setting the app has, but, under
`dotnet levee dev`, a sign-in page the app placed where the dev picker maps its own (below).

Then `dotnet levee dev` runs the app as before, and with it the checkout's collector ([Developing locally](dev.md)):
`dotnet levee dev trace`, `inbox`, `jobs` and `ui` read what the Hosts did. Under it, a Host's external schemes (Google, a
tenant's single sign-on) sign in through Levee's dev provider, nothing registered with the real one: a scheme added at
start needs no client id or secret (unless an options factory of the app's own checks them first), and one the app
supplies names its client id as it always has ([sign in](dev.md#sign-in)). The picker answers at `/dev/sign-in`: where
the Host refuses dev's start naming a route the provider answers beneath it (its Login page at `/dev/sign-in/login`),
`AddLeveeIdentity`'s `o.Paths.DevSignIn` moves the picker. A scheme added at start that is neither OAuth 2.0 nor OpenID
Connect refuses dev's start until `Identity:Dev:Real` in the Host's `appsettings.Development.json` names it, its own
settings then used. A mail port whose Development settings chose an adapter of the app's own to show a sign-in code (an
outbox) can choose the vendor's adapter instead, and the code read with `dotnet levee dev inbox --code --to <address>`:
its deliveries are captured where its provider is answered by its stand-in or dropped, and sent to the vendor under
`DevUses.Sandbox`, `Local` or `Real`, `--real`, or a `--record` run with nothing recorded for the request
([In development](sign-in.md#in-development)).

### From 0.14 to 0.15

0.15.0 upgrades Levee's schema, and a 0.15 Host doesn't start on one that isn't, naming the fix. Its build first: each
isolation installer in the app's migrations (`EnableScopeIsolation`, `EnableScopePartitionIsolation`,
`EnableScopePartitionReadOnly`, `EnableScopeParentIsolation`) drops its column type (`"uuid"`), and a child whose scope
column is under a nondeterministic collation moves to a deterministic one. Its migration is one, whose model change may be
none (`dotnet ef migrations add Levee015`): `migrationBuilder.UpgradeLeveeSchema()`, which moves each policy an earlier
installer wrote on the app's tables to the key compared exactly ([Postgres](postgres.md#setup-as-the-owner)). A policy
under Levee's name written by hand, or changed since, is named at start, and the installer again in a migration takes its
place; one keyed by a column of no key's type (a `numeric`) is named with the migration that moves the column first:
Levee's policy dropped if it's there, the column moved to `bigint` where every owner is a whole number in its range (else
`text`, one spelling per owner), then the installer; for a parent's rows, its mapping's column and every table that reads
it move before any installer runs, and `EnableScopeParents` follows once. That installer, and a mapping's, come out of the migration that made the column (LEVEE189 names the call), so a
new database replaying every migration (a pipeline test's, a new developer's) installs nothing on the old type before
the later one moves it; the upgraded database ran them long ago and is unchanged by the edit. A key
is compared as its column spells it, so a Guid sent upper case or in braces, or an integer as `01`, reaches none of its
rows: `Guid.ToString()`, an integer's digits, text as stored.

This release doesn't roll beside the one before it. A 0.14 process proves a table's isolation again as it works (a sealed
row handed to a step, an inbound root, an OAuth grant), and its proof refuses the policy the upgrade writes, so it fails
from the moment the Tool commits. In order:

1. **Drain and stop every 0.14 process** on the database: each Host and each queue worker, its in-flight work finished
   (the orchestrator scaled to zero, or the old deployment deleted). A guest's merge 0.14 decided and didn't finish is
   finished there first, since 0.15 moves a guest's work only at the end of its web's sign-in and finishes nothing 0.14
   decided (`select subject, member, decided_at from identity.levee_guests where member is not null and promoted_at is null
   and deleted_at is null` returns none). Its sweep finishes each within the dispatcher's key lifetime; one it logged at
   Error as too old to send is an operator's to settle under 0.14. The Tool checks it before anything is migrated, its
   first step, so a refusal leaves every schema as 0.14 has it and 0.14 can be started again to finish them; sign-in's
   migration refuses the same, naming each guest:

<!-- snippet: tool-check-upgrade -->
```csharp
// Before anything is migrated: an upgrade this Levee release can't finish is refused while every schema is still the
// running release's, so that release can go on running.
await LeveeIdentitySetup.CheckUpgradeAsync(owner, ct);
```
<!-- end-snippet -->

2. **The Tool, as the owner:** the migrations, `UpgradeLeveeSchema()` among them and, after it, the app's credential
   leads, then the grants (and sign-in's store), as [Upgrading](#upgrading) runs it. If it fails past a commit, the 0.14
   processes stay stopped: fix and run it again. 0.14 issued registered clients under `lvs_` and API keys under `lvk_`,
   which the upgrade lists nowhere: the leads keep each retired behind the app's own,
   `RegisteredClients = new("acme_", "lvs_")` and `ApiKeys = new("acmek_", "lvk_")`, in the app's one declaration,
   `o.CredentialLeads(...)`, which the Tool writes after migrating (where the app's migrations write them instead, a migration of
   their own, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))`) ([its prefix](sign-in.md#your-credentials-prefix)). Where the
   Tool writes them, the pipeline fixture writes the same as the Tool does, which a 0.14 fixture doesn't: its
   `LeveePostgres.StartAsync` gets `Sql = LeveeSchema.CredentialLeads(AcmeCredentials.Leads)` in its `LeveePostgresOptions`,
   or every pipeline test fails at the Host's start ("The Host declares the credential leads …"). A client 0.14 made keeps working, and a key
   it issued authenticates as it was presented. A 0.15 Host doesn't start on a database holding a client or a live key
   under a lead it doesn't list, naming each and this write, and the owner's write that drops one is refused.
3. **Then start 0.15:** its Hosts and workers, each checked as it starts, then every replica of each web: a 0.15 web keeps
   its sessions in its provider's store (Levee.Identity's `identity.levee_web_sessions`, which the migrations add). A web's
   0.14 sessions aren't carried: each is no one's (its cookie deleted at its first request), and the browser signs in again
   through the provider; a code 0.14 sent, or a password registration it began, starts over. A web over another provider
   registers its own store first (`IWebSessionStore`, [Webs](web.md#in-production)). Each web that signs in names
   the pages its sign-in answers with, in `AddLeveeWeb(o => ...)` (`o.Pages.SignOut<...>()`, `SignInFailed`,
   `SessionUnavailable`, and `DevelopmentSignIn` beside Development's sign-in), each rendered in the web's layout (below),
   or it doesn't start; it answers at
   `/sign-in`, `/sign-out`, `/sign-in/continue`, `/guest` and `/live/recheck` unless `o.Paths` moves one, and
   `/_levee/...` answers nothing from 0.15, so a link or test naming it names the web's own path. A provider's client
   registered with a web's redirect URIs keeps them (`/signin-oidc`, `/signout-callback-oidc` are
   the OpenID Connect handler's, not Levee's) ([Webs](web.md#a-page-levees-sign-in-answers-with)). A guest's link and a native app's
   handoff proof 0.14 issued end with the upgrade, which drops them: a guest is carried only by its web's sign-in now
   ([Sign-in](sign-in.md#guests)).

A 0.14 web's document is its `App.razor` (the `<html>`, its head and `<Routes />` in its body), and a page its sign-in
answers with renders inside the web's layout component (`<Shell>`, as `levee new` and `generate web` write it), which a
0.14 web doesn't have, so the pages don't compile (RZ10012, `Shell` not found). The document moves into
`Components/Shell.razor`: `@ChildContent` where `<Routes />` was, a `[Parameter] public RenderFragment? ChildContent`,
its `<base href>` the request's path base, and a parameter for whatever else its pages pass it (the docs' layout takes
`Plain`, leaving its forms out of a page of links alone: [the layout](web.md#you-write)). `App.razor` then renders the
routed pages inside it:

<!-- snippet: web-app -->
```razor
<Shell><Routes /></Shell>
```
<!-- end-snippet -->

### From 0.12.1 to 0.12.2

No migration of its own: the Tool's grants, run as every deploy does, keep Levee's scope functions from PUBLIC, and so
does `UpgradeLeveeSchema()` wherever a migration runs it. The runtime role holds its own grant of them, so a 0.12.1
Host runs beside the new ones. A login of the database's own that read an isolated table is refused once the grants run
([why](decisions/a-login-not-levees-reads-no-isolated-row.md)).

### From 0.12.0 to 0.12.1

0.12.1 changes no table: no migration of its own. Move the tool and the packages, run the Tool as every deploy does,
then roll the Hosts; a 0.12.0 Host runs beside them.

### From 0.11.0 to 0.12

0.12.0 upgrades Levee's schema, and a 0.12 Host doesn't start on one that isn't, naming the fix. Its migration is one,
whose model change may be none (`dotnet ef migrations add Levee012`): Levee's schema upgraded, then the aggregates held
again: an app mapping an `OAuthGrant` needs it before its Host starts, and any other app may run it too:

<!-- snippet: hold-aggregates -->
```csharp
// From the context's model: each root's table and each child table get Levee's triggers. Called again in the migration
// that adds an aggregate, a child table or renames one of their columns, since the Host doesn't start until it is.
migrationBuilder.UpgradeLeveeSchema();
migrationBuilder.HoldAggregates<AppDbContext>();
```
<!-- end-snippet -->

The Tool runs it as the owner, then the grants and sign-in's store (`identity.levee_ended_sessions`), before a Host
starts on 0.12.

## Every replica

- **One key ring.** A sealed credential, a job's sealed input and the web's cookies are sealed under the app's Data
  Protection key ring: every replica that seals or opens one shares it, persisted, under one application name, its keys
  protected at rest as the hosting allows ([the key ring](connections.md#the-key-ring)). A ring each replica made for
  itself opens nothing another sealed (a Host warns `ResumeSealedElsewhere` once a stream's reader sends back a position,
  its `Last-Event-ID`, sealed under a key it doesn't hold). A web takes a session record no key it holds opens as retired,
  which holds only under one ring: under rings of their own, a first-party sign-in on a replica that reads the browser's
  credential but not its session's record can write over that session (one being signed out excepted), and a sign-out of
  a guest the browser holds by its claim alone, on a replica that opens the claim but not the guest's record, answers done
  while a replica that opens the record can give the guest back. With Levee.Identity, a sign-in code's key is sealed
  under it too, so every replica names the same application name, `services.AddDataProtection().SetApplicationName("<your-app>")`
  beside the shared ring: a Host under another name (or a ring of its own) can't open a code another Host sent and answers
  the right one as wrong, a first-party check `invalid_code` ("The code wasn't confirmed"), counted among the challenge's
  tries, never the account's lockout; the provider's Code page that the code didn't sign in. Each such try at a code it
  can't open logs a Warning naming the fix. A browser whose code's page another Host's ring sealed shows the code's
  sign-in ended before any code is tried, and logs nothing.
- **A proxy in front of a web passes its session.** A web signed in with `AddLeveeSignIn` keeps the session's tokens in
  its session store and the browser a small credential cookie ([Webs](web.md#in-production)). A web upgraded from 0.14
  still receives 0.14's whole cookie, about 10 KB in chunks of 4 KB (`<name>C1`, `<name>C2`, ...), until its first request
  deletes it, past a proxy's default 8 KB: nginx answers it `400 Request Header Or Cookie Too Large`, and the request
  never reaches the web to delete it. Keep the limit raised after the upgrade for at least a session's lifetime
  (`SessionLifetime`, 14 days); 0.14 wrote its cookie for as long as the browser runs, so one left open longer still sends
  it, and once the limit is lowered that browser recovers by clearing the site's cookies. In nginx:

  ```nginx
  large_client_header_buffers 4 16k;  # a request's Cookie header
  proxy_buffer_size 16k;              # a response's Set-Cookie headers
  proxy_buffers 8 16k;
  ```

  A load balancer or ingress in front sets its own header limit the same way.
- **A proxy in front of a web passes `levee_reserved`.** A guest start from a browser whose session isn't live is
  answered with a `307` back to the address it posted to, `levee_reserved=1` added to its query, and the browser sends the
  form again there ([Webs](web.md#in-production)). The marker is what holds that try: a proxy that drops it can send a
  browser whose reservation's cookie didn't come back round until the browser gives up, and lets a try that presents
  neither the reservation nor the session it was reserved from begin a guest afresh.
- **One public address, with Levee.Identity.** A token names the address it was issued at as its issuer, its mount
  included, and a Host takes only its own issuer's: replicas behind one address share it, and two reached at different
  addresses (two development ports) each refuse the other's tokens, unless each names the one issuer (`o.Issuer` in
  `host.Identity(o => …)`).
- **The queue worked anywhere.** A process that works a queue runs Levee's periodic jobs too (processes' keys and
  expired idempotency keys swept, jobs' ends settled), on whichever replica takes them, so none is a singleton of its own.

## Behind a pooler

A pooler in transaction mode (PgBouncer's `pool_mode = transaction`, Supavisor's transaction port) hands a backend to
another client between transactions. An operation is one transaction, with its scope set local to it, so the app's
operations go through it. What holds a session doesn't: a `LISTEN` goes with the backend, and a session lock is left
held on a backend another client is handed. So the app's login goes through the pooler, and what holds a session
reaches Postgres itself:

```sh
Postgres__Host=db.internal                          # Postgres itself: every login not said otherwise
Postgres__Logins__app__Host=pgbouncer.internal      # the operations, through the pooler
Postgres__Logins__app__Port=6432
Postgres__Logins__app__PoolMode=Transaction
Postgres__Logins__listen__Username=app              # the signal listener: the app's role, at Postgres itself
Postgres__Logins__listen__Password=...
```

<!-- snippet: behind-a-pooler -->
```csharp
public static IServiceCollection AddPostgresBehindAPooler(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
{
    // The operations through the pooler: Postgres:Logins:app:Host, :Port and :PoolMode=Transaction.
    services.AddSingleton(_ => LeveeDataSource.Create(configuration, environment, "app"));
    services.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
    // The signals listened for at Postgres itself: Postgres:Logins:listen, the app's role on the server's own Host and Port.
    services.AddLeveePostgres<AppDbContext>(listen: _ => LeveeDataSource.Create(configuration, environment, "listen"));
    return services;
}
```
<!-- end-snippet -->

- **The operations' login:** `PoolMode=Transaction` declares the pooler, so Levee knows it; its two pools leave
  Npgsql's reset on close (`DISCARD ALL`) to the pooler, whose backends they'd otherwise reset outside any transaction.
- **The signal listener:** `listen:` hands it a data source of its own, the same database, reached directly. Signals
  are still sent in each operation's transaction, through the pooler, so one that rolls back is never heard. Its own
  login in the settings is held to its own ceiling, judged for TLS on its own and probed for readiness as
  `<Context>'s signal listener`.
- **The jobs, the drains and sign-in reach Postgres itself:** Oxbow listens on the jobs login for new jobs
  (`o.PollOnly = true` keeps it behind the pooler, polling instead), a drain's run holds it by a session lock across the
  transactions it commits, and sign-in's sweep and a consent's turn hold one on the identity login. Leave each at
  `Postgres:Host`, or give it a Host and Port of its own that reach Postgres.

A Host refuses to start where it would hold a session on a declared transaction pool: its signals listened for on it
(where it declares a subscription), Oxbow working a queue on it without `PollOnly`, a drain on it where its queue is
worked, sign-in on it. So is a login that may take a declared pool's route (its host, port, database and user) without
declaring it, a host list's login wherever any host of its list does. A pooler nothing declares can't be told from Postgres, nor one reached through a data source
`LeveeDataSource.Create` didn't make: say so in `PoolMode`.

## A Host's health

Every Host maps its orchestrator's probes, beside what it serves:

<!-- snippet: host-health -->
```csharp
// The orchestrator's probes, which carry no credential: /health/live while the process answers, /health/ready while every
// role the Host connects as reaches the database, and every check the app adds passes. Each answers its status alone.
app.MapLeveeHealth().AllowAnonymous();
```
<!-- end-snippet -->

- **`/health/live`** runs no check: it answers while the process does. A database that's down never restarts every
  replica.
- **`/health/ready`** runs every check ASP.NET Core's health checks hold, Levee's and the app's own, as each probe comes:
  a replica refused while a role's connection is gone is ready again once it's back, with no restart. Levee.EntityFrameworkCore,
  Levee.Oxbow and Levee.Identity.Host register their checks themselves:
  - **Each role the Host connects as** (the app's, sign-in's, the jobs role, a drain's): a statement run as that login,
    its connection judged as an operation's is (verified TLS, its login's ceiling).
  - **The queue, in a process that works it:** each of Oxbow's worker grants, and Levee's worker policy naming the jobs
    role, as it holds them now; then each of this process's producers as
    [Oxbow reports it](https://github.com/rkingon/Oxbow/blob/main/docs/observability.md#status), Unhealthy until it's
    fetching (as the Host starts), once the Host starts stopping, and once it faults, whatever another replica keeps of
    the queue's rows. Then the queue's leader: Degraded while Oxbow finds no node holding its lease past a handoff.
  - **Sign-in, with Levee.Identity.Host:** its store's tables as the identity role reaches them; and its sweep, whose last turn
    here failed, or which has ended no turn in 20 minutes.
- **Unhealthy (503)** is what this replica serves not working now: a role that doesn't reach the database, a queue its
  producers can't work, a store no one signs in through. **Degraded (200)** is upkeep every replica shares stalling (the
  queue's leader, sign-in's sweep): every replica is a candidate for it, so taking one out of rotation fixes nothing.
  The orchestrator routes on the first; an operator alerts on the second.
- **The answer is its status alone** (`Healthy`, `Degraded`, `Unhealthy`), never cached, naming no check, role or row.
  What failed, and why, is in the Host's log: ASP.NET Core's health checks log each check that isn't healthy, by name,
  with its reason. A check of Levee's that doesn't answer in 5 seconds is Unhealthy; an app's own check sets its own
  timeout (`AddCheck`'s `timeout`).
- **Its start is its own.** The [startup checks](reference/startup-checks.md) refuse a Host once, as it starts;
  readiness asks again at every probe, so it says what's true now, a failure the Host started without included.

An app's own check, one for what Levee doesn't reach (a vendor's API, a cache), is ASP.NET Core's:
`builder.Services.AddHealthChecks().AddCheck<YourCheck>("your-vendor")` puts it in `/health/ready`. It reads nothing of
a tenant's: outside every operation, the app's context refuses all but its probe.

The orchestrator's probes, for example on Kubernetes:

```yaml
livenessProbe:
  httpGet: { path: /health/live, port: 8080 }
readinessProbe:
  httpGet: { path: /health/ready, port: 8080 }
  timeoutSeconds: 6
```

Kept off the public address, the probes are served on a port of their own that the ingress doesn't route (Kestrel
listening on it, `RequireHost("*:8081")` on what `MapLeveeHealth` answers). `RequireHost` alone matches only the request's
`Host` header, which a caller sets.

**Held:** Levee's checks register themselves with their packages, each role's reach judged as an operation's connection
is, the queue's producers as Oxbow reports them, each Unhealthy past 5 seconds; the answer names no check, role or row.
Nothing refuses a hand-mapped `MapHealthChecks` or an app's check that reads a tenant's rows, except the app's context,
which refuses every query but its probe outside an operation. **You decide:** where the probes answer and who reaches
them, and the app's own checks, for what Levee doesn't reach.

## Behind a proxy, in a sub-folder

A Host or a web can be mounted under a path of a site (`https://example.com/auth`, `https://example.com/app`) by a proxy
that takes the mount off the path and says what it was in `X-Forwarded-Prefix`. Each app trusts that proxy, and only it,
to name the visitor, the scheme, the host and the mount, first in its pipeline
([the decision](decisions/every-route-at-the-apps-path-under-its-mount.md)):

<!-- snippet: behind-a-proxy -->
```csharp
// First in the pipeline: the proxy alone names the visitor, the scheme, the host and the mount (the prefix it took off the
// path), and every redirect, cookie, form and URL Levee writes is beneath that mount from then on.
public static WebApplication BehindTheProxy(this WebApplication app, IPAddress proxy, string host)
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
            | ForwardedHeaders.XForwardedPrefix,
    };
    forwarded.KnownProxies.Add(proxy);
    forwarded.AllowedHosts.Add(host);
    app.UseForwardedHeaders(forwarded);
    return app;
}
```
<!-- end-snippet -->

From then on every redirect, cookie path, form action, fragment and stream URL, built asset, discovery document and
token issuer is beneath the mount, and a return address outside it (the site's root, the other app's mount, a `..` that
leaves it) goes to the mount's root instead. Every path Levee maps is the app's to move, its default kept unless it does;
each is refused as the Host composes when it isn't a path of its own (a template, a query, a trailing `/`, `..`) or when
it would answer another's requests, and as it starts when an endpoint of the app's own is mapped at the same literal path on
a method both take (a `GET /health/live` of its own beside `MapLeveeHealth()`, a route at OpenIddict's `/connect/token`), its
message naming the override (a route of the app's with a parameter, or held to a host, is left to routing); a call
that maps them in a host that composes no Levee operations (`AddLeveeOperations`) is refused as it maps:

<!-- snippet: host-paths -->
```csharp
// Where the Host answers its operations and its probes, where the app composes its operations.
public static void HostPaths(LeveeOptions o)
{
    o.Paths.Operations = "/api";   // /ops unless moved; a client's LeveeClientOptions.Prefix names the same
    o.Paths.Live = "/healthz";     // /health/live unless moved
    o.Paths.Ready = "/readyz";     // /health/ready unless moved
}
```
<!-- end-snippet -->

<!-- snippet: identity-paths -->
```csharp
// The provider's address under its mount, and any of its paths moved from OpenIddict's and Identity's own.
public static void IdentityPaths(LeveeIdentityOptions o)
{
    o.Issuer = new Uri("https://example.com/auth"); // tokens name it, and every URL discovery tells is beneath it
    o.Paths.Token = "/oauth/token";                 // /connect/token unless moved, and each other endpoint the same
    o.Paths.Account = "/account";                   // every sign-in page beneath it, /Identity/Account unless moved
    o.Paths.Pages.Login = "/sign-in";               // a page moved on its own
}
```
<!-- end-snippet -->

- **A web's own links and redirects are the app's:** its layout writes the mount into the page,
  `<base href="@($"{Http?.Request.PathBase}/")" />` as the scaffold's does, and a link or form relative to it (`href="settings"`,
  `action="try"`) stays beneath it, where one from the root (`/settings`) leaves; a redirect of its own is
  `Results.LocalRedirect("~/notes")`, and a return it hands Levee carries the mount (`$"{http.Request.PathBase}/no-tenant"`).
- **A web finds the provider's own endpoints in its discovery** (`levee_guest_merge_endpoint`, `levee_web_session_endpoint`
  and their siblings), so a web's `Identity:Authority` is the provider's address, mount included
  (`https://example.com/auth/`), and nothing else is configured when the provider moves a path.
- **A client is pointed at the platform's address, mount included** (`http.BaseAddress = new Uri("https://example.com/api/")`):
  `LeveeClient` sends beneath it, at its `Prefix`, and `LeveeDeviceSignIn` asks the provider's discovery there for its
  endpoints, sending nothing to a document that names another issuer.
- **The documents a client finds the provider by** are where their specifications put them. OpenID Connect's is beneath
  the issuer, so the mount: `/auth/.well-known/openid-configuration`. OAuth's authorization server metadata (RFC 8414) and
  a protected resource's (RFC 9728) are at the site's root, the issuer's or the resource's path after the well-known one:
  `/.well-known/oauth-authorization-server/auth`, `/.well-known/oauth-protected-resource/auth/mcp`, which a resource's
  `401` names. The proxy forwards those to the Host as they are, the mount left in; the Host answers them with `o.Issuer`
  set (the first needs it: without one, the Host learns its mount only from a request, so the proxy rewrites it to
  `/auth/.well-known/oauth-authorization-server` instead). In nginx, where a location's own `proxy_set_header` drops
  every one it would inherit, so each location sets them all, and a prefix a client sent is never passed on:

  ```nginx
  # forwarded.conf
  proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
  proxy_set_header X-Forwarded-Proto $scheme;
  proxy_set_header X-Forwarded-Host $http_host;

  location /auth/ { include forwarded.conf; proxy_set_header X-Forwarded-Prefix /auth; proxy_pass http://identity/; }
  location /app/  { include forwarded.conf; proxy_set_header X-Forwarded-Prefix /app;  proxy_pass http://web/; }
  location ~ ^/\.well-known/oauth-(authorization-server|protected-resource)/auth(/|$) {
    include forwarded.conf; proxy_set_header X-Forwarded-Prefix ""; proxy_pass http://identity;
  }
  ```
- **A proxy may take the mount off or leave it in.** Taken off and named (`X-Forwarded-Prefix`), as above; left in the
  path, the app takes it off itself, `app.UsePathBase("/app")` then `app.UseRouting()`, first after the forwarded headers.
  Either way a web's built assets answer beneath the mount (`/app/dist/...`) before any page, sign-in or middleware of
  the app's reads them. Development runs each app at the root of its own address (`levee dev` gives each one), never
  under a mount.

## A start check of the app's own

A Host composed so that a part of the app can't work (a module without what it needs, a drain without its client) refuses
to start the way Levee's own checks refuse, so the rollout stops on it, not the first request that finds it. The check is
an `IStartCheck`, answering a `StartProblem` for each problem: what's wrong, then what to write, which the start says as
`<what's wrong> Fix: <what to write>`, both required, so no refusal goes out without its fix.

<!-- snippet: start-check -->
```csharp
// The S3 drain's client is the Composition's to register: a Host composed without it would start, look healthy, and fail at
// its first drain.
internal sealed class S3DrainAtStart(IServiceProviderIsService composed) : IStartCheck
{
    public Task<IReadOnlyList<StartProblem>> ProblemsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StartProblem>>(composed.IsService(typeof(IAmazonS3)) ? [] :
        [
            new StartProblem("The workflows drain sends to S3 (Events:S3:Bucket is set), and no IAmazonS3 is composed, so its first drain would fail.",
                "services.AddEventStorage(configuration) in the Composition, beside its drains."),
        ]);
}
```
<!-- end-snippet -->

One in an Application or Adapter project (a module's) is composed with the project, by its generated registration,
as its handlers and adapters are. Anywhere else it's registered where the part composes
(`services.AddScoped<IStartCheck, S3DrainAtStart>()`), as the Composition registers this one only where the drain is.
Either way it's taken by constructor. The start-check runner `AddLeveePostgres` installs runs it once, before any hosted service starts, after
Levee's checks that gate the rest (the connection's verified TLS) and beside its others (the role's reach among them,
so a check that reads the database can't count on the role having passed), every problem in one refusal. The app's checks share one DI scope, each made once. A Tool runs none, as it runs none of Levee's, nor does a Host
that's built but never started (a test resolving the dispatcher).

**Held:** a module's check its registration can't name, which would never run, fails the build
([LEVEE197](rules.md#levee197-a-grant-or-start-check-its-registration-can-name)); a `StartProblem` without what's wrong
or its fix throws as it's made, and every problem refuses the start in one refusal, before any hosted service runs.
**You decide:** what the part can't work without, and the fix each problem names.

## Stand-ins in staging

A staging environment (any name but Development and Production) may answer some providers with their stand-ins and
reach the real staging API of others: each provider's `Levee:Providers:<name>:Uses` in that environment's configuration,
`StandIn`, `Real`, `Off` or `Drop`, with an optional `Scenario`
([outside Development, by configuration](providers.md#outside-development-by-configuration)). A stood-in provider's
registration needs nothing set there, and a credential configured for one refuses the start:

<!-- snippet: mail-key -->
```csharp
// Its key on each send that reaches Acme Mail, none in Development, which captures every one.
services.AddLeveeProvider<AcmeMailApi>(http => http.BaseAddress = new Uri(configuration["AcmeMail:Url"] ?? "https://mail.acme.example/"),
        options => configuration.GetSection("AcmeMail:Calls").Bind(options))
    .AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key));
```
<!-- end-snippet -->

A provider left `Real` is configured as in Production, with its staging credentials. Production itself refuses any
provider configured other than `Real`, so a setting copied into it stops the rollout rather than standing in a vendor.

Beyond its providers, a staging Host needs what any Host outside Development does: its connection
[verified TLS to Postgres](postgres.md#tls-to-postgres), [the Tool run](#the-release) before it rolls, and where it
serves sign-in its [signing and encryption certificates](sign-in.md#certificates) (`Identity:Signing`,
`Identity:Encryption`). A stood-in delivery is logged by its provider and action alone, never its body or recipient, so a
sign-in code is read from a stand-in that answers a fixed one, not from the log
([outside Development, by configuration](providers.md#outside-development-by-configuration)).

## What holds it

- [LEVEE037](rules.md#levee037-a-secret-setting-is-never-committed): a `[Secret]` setting in any appsettings file is
  refused, so a secret never reaches an image as a file the build copied.
- The Host's start: no `Postgres:Host` or login, a connection that isn't verified TLS outside Development, a role
  row-level security doesn't bind, or a sealed credential without a key ring that seals and opens refuses to start,
  naming the fix ([startup checks](reference/startup-checks.md)); so does an app's own `IStartCheck`, in the same voice.
  Behind a pooler in transaction mode, a session held on it (a signal listener, Oxbow's LISTEN, a drain's or sign-in's
  lock) refuses to start too ([behind a pooler](#behind-a-pooler)).
- The Host's composition: a path Levee maps (`o.Paths` on `AddLeveeOperations` and in `host.Identity(o => …)`) that isn't one of
  the Host's own, or that would answer another's requests, is refused, naming the override
  ([startup checks](reference/startup-checks.md)).
- The providers' configured ways: one a staging Host can't answer by, a credential of a provider Levee answers itself, or
  any but `Real` in Production refuses the start ([stand-ins in staging](#stand-ins-in-staging)).
- The Tool's own exit code, which the release's task reads.
- Each Host's readiness, asked at every probe: a role that doesn't reach the database, a queue its producers can't work
  or sign-in's store out of reach answers 503, and the rollout waits ([a Host's health](#a-hosts-health)).

## Your choice

The base image, the registry, the orchestrator and how the release task runs; where the key ring is kept and what
protects its keys; where the settings and secrets come from. Where the probes answer (`o.Paths.Live`, `o.Paths.Ready`)
and who reaches them (`.AllowAnonymous()` for an orchestrator, `.RequireAuthorization()`, a port of their own); the
app's own checks. Whether the operations go through a pooler, and which logins it fronts (`PoolMode`).

## Not here

- [A generated image](decisions/a-generated-image.md): the app writes its own, as above.
- [A session cookie under a proxy's default header limit](decisions/a-session-cookie-under-a-proxys-header-limit.md):
  held; raise the proxy's limit, as above.
- [`check` scanning what's published](decisions/check-scans-published-output.md): LEVEE037 already refuses a secret
  setting in any appsettings file, and what else an image copies is the image's.
