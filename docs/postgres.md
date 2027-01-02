# Postgres & RLS

## Levee decides

Every operation is one Postgres transaction, read-only unless the operation declares a write, and held by row-level
security to the operation's scope (one tenant's rows, none, or a platform operation's every tenant); a write's audit
record commits in it, and a read is observed, never audited. Isolation is the database's, not a filter each query must
remember: the runtime role owns nothing and reaches only tables a policy holds (and, with jobs, enqueuing on Oxbow's queue, which a role of its own works), so a query
that forgets its tenant still sees only its operation's scope. The owner migrates and grants; a drain reads every scope's
audit as a role of its own ([The drains' role](#the-drains-role)).

## You write

A migration, run by the owner, that makes Levee's schema and gives each table its policy, `AddLeveeSchema` and
`EnableScopeIsolation` from `using Levee.EntityFrameworkCore;`:

<!-- snippet: postgres-migration -->
```csharp
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.AddLeveeSchema(); // Levee's functions and its audit, made where they're missing
    migrationBuilder.CreateTable("notes", table => new
    {
        Id = table.Column<Guid>(type: "uuid"),
        Tenant = table.Column<string>(type: "text"),
        Text = table.Column<string>(type: "text"),
        CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone"),
    }, constraints: table => table.PrimaryKey("PK_notes", x => x.Id));
    migrationBuilder.EnableScopeIsolation("notes", "Tenant"); // a tenant's operations see and write only its rows
}
```
<!-- end-snippet -->

A context the unit of work holds: Levee's conventions (every root's version) and its audit's mapping.

<!-- snippet: postgres-context -->
```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public const string OperatorsTable = "operators";

    public DbSet<Note> Notes => Set<Note>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable("notes");
            e.HasKey(n => n.Id);
            e.HasFeed(); // read in pages past a cursor (A feed, below)
        });
        modelBuilder.MapTeams();
        modelBuilder.MapCampaigns();
        modelBuilder.MapCustomers();
        modelBuilder.MapAgreements();
        modelBuilder.MapConnections();
        modelBuilder.MapSentMessages();
        modelBuilder.MapWebhookAccounts();
        modelBuilder.MapWebhooks();
        modelBuilder.MapDrive();
        modelBuilder.MapAgentDrive();
        modelBuilder.MapSignOn();
        modelBuilder.MapSignOnDomains();
        modelBuilder.MapModules(); // every module's model this project references (Onboarding's)
        modelBuilder.Entity<Subscription>(e => e.ToTable("subscriptions"));
        modelBuilder.Entity<Reminder>(e => e.ToTable("reminders"));
        modelBuilder.Entity<RestoreAttempt>(e => e.ToTable("restore_attempts"));
        modelBuilder.Entity<OperatorAccount>(e =>
        {
            e.ToTable(OperatorsTable);
            e.HasIndex(o => o.Subject).IsUnique();
        });
    }
}
```
<!-- end-snippet -->

Registered where the app composes, by its options, over one data source connecting as the runtime role, made from the app's
Postgres settings by `LeveeDataSource.Create` ([TLS to Postgres](#tls-to-postgres)), with `AddLeveePostgres<AppDbContext>()`
making it the unit of work ([Operations](operations.md#you-write)). With jobs, Oxbow works its queue on a second data
source, the jobs role's (`LeveeDataSource.Create(..., "jobs")`), given to `AddLeveeOxbow` ([Jobs](jobs.md#the-jobs-role)):

<!-- snippet: postgres-registration -->
```csharp
// The runtime role, never the owner: Postgres:Logins:app, on the server Postgres:Host names, over verified TLS outside Development.
services.AddSingleton(_ => LeveeDataSource.Create(configuration, environment, "app"));
services.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
```
<!-- end-snippet -->

Every query and write is the context's, inside the operation; SQL of the app's own is the context's too
(`db.Database.SqlQuery`, `ExecuteSql`). A connection of the app's own is outside the operation, and fails the build
(LEVEE018):

<!-- snippet: levee018-wrong -->
```csharp
public async Task<long> CountAsync(CancellationToken ct)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync(ct);
    await using var command = new NpgsqlCommand("select count(*) from notes", connection);
    return (long)(await command.ExecuteScalarAsync(ct))!;
}
```
<!-- end-snippet -->

## Setup, as the owner

The owner (the role that owns the schema; never the app's) makes the app's roles (or a managed database's master does:
[a master that isn't the owner](#a-master-that-isnt-the-owner)), runs Levee's schema, each table's policy, then the
runtime role's grants (and, with jobs, the jobs role's). The tool prints each, for a migration or a script:

```sh
dotnet levee db roles app_role --jobs-role jobs_role   # the app's logins, made or held to what the grants accept: LeveeSchema.Roles
dotnet levee db schema [--jobs] [--schema S]        # Levee's functions and audit; Oxbow's tables with --jobs, held to who enqueues, its job table named for processes' keys
dotnet levee db isolate notes Tenant                # one scope's rows: EnableScopeIsolation
dotnet levee db isolate connections Tenant --partition   # every scope of one partition's rows: EnableScopePartitionIsolation
dotnet levee db isolate plans Tenant --partition --read-only   # read by the partition, written by the platform alone: EnableScopePartitionReadOnly
dotnet levee db share plans                         # every scope reads, only platform operations write: ShareAcrossScopes
dotnet levee db platform staff_secrets              # only platform operations read and write: EnablePlatformOnly
dotnet levee db isolate org_members OrganizationId --parent   # a parent's rows, read by its partitions: EnableScopeParentIsolation
dotnet levee db isolate org_profiles OrganizationId --parent --members-write   # written by its members at its level too: EnableScopeParentWrites
dotnet levee db parents projects Id OrganizationId  # where each partition's parent is: EnableScopeParents
dotnet levee db child team_members team_id teams id tenant_id   # a child table held to its root's scope: HoldChildToRoot
dotnet levee db grants app_role [--jobs-role jobs_role]   # what the runtime role needs; with jobs, enqueuing, and the jobs role's
```

- **Names.** A table and column are named as the model maps them, case kept, and Levee quotes each: EF's defaults are
  `EnableScopeIsolation("Invoices", "TenantId")`. A name of anything but letters, digits and underscores is refused.
- **A key compared exactly.** Every isolation (one scope's, a partition's, a partition's read-only rows, a parent's)
  compares the key with the owner column's own text, byte for byte: a key is a string, and cast to the column's type or
  compared under its collation, two spellings of one value (`01` and `1`, a uuid upper case or in braces, text a
  case-insensitive collation takes as one) would reach the same rows. So a uuid's key is the Guid as `ToString()` spells
  it, an integer's has no leading zeros or plus sign, and text is matched as it's stored; any other spelling reads and writes
  nothing. The column is a key's type, text or varchar, a uuid, or a smallint, integer or bigint, whose text is one
  spelling of each value; the installer refuses another (a timestamp, a numeric, citext), and takes no type: the third
  argument is `schema`, named, which LEVEE189 holds. Founding a partition judges its rows by the same key.
- **Read once a statement.** Each of Levee's calls in an isolation's policy (the platform's, the scope's key, the parent's,
  the holder's) is in a scalar subquery Postgres evaluates once a statement, not again for each row the policy filters, so
  a statement over many of one tenant's rows costs what its index finds. An installation from before 0.18 is moved by
  `UpgradeLeveeSchema`: each policy exactly as one of Levee's installers wrote it, a policy of the app's own under Levee's
  name left as it is ([the decision](decisions/the-scope-policy-read-once-a-statement.md)).
- **A schema of Levee's own.** `LeveeSchema.Create(schema)` and `Grants(role, schema)` put Levee's objects in a schema other
  than `public` (Oxbow's tables stay in `public`), each qualified by it, so they hold whatever a role's `search_path` is.
  For `Isolation`, `Shared` and their migration helpers, `schema` names where Levee's functions are, not the table: pass
  the table qualified (`EnableScopeIsolation("billing.invoices", "tenant_id", schema: "billing")`). `db isolate` and
  `db share` qualify it for you.
- **A scope's partition.** A key may have two parts, `partition:subscope` (a tenant and its mode, `acme:live`), made by
  `WorkScope.Partitioned(partition, subscope)` and read back as `context.Scope.Partition` and `Subscope`, never
  parsed by hand. A table isolated by partition (`EnableScopePartitionIsolation`, `PartitionIsolation`) is shared by
  every subscope of the partition its column names: an operation in `acme:live` and one in `acme:test` read and write
  the same rows, and `globex:live` reaches none. Its policy is Levee's, so the grants and the Host's start hold it as
  they hold any other; a table isolated by the exact scope beside it keeps each subscope apart. The partition is what's
  before the key's first `:`, the whole key when it has none. What the platform decides for a partition (its plan, its
  limits, a project's own row) is `EnableScopePartitionReadOnly`: every subscope of the partition reads it, no other
  partition does, and only a platform operation writes it; run on a table under another of Levee's isolations it takes
  their place ([what a partition's write is answered](#read-by-a-partition-written-by-the-platform)).
- **A parent above the partition.** Where partitions belong to something above them (projects to an organization), one
  table of the app's names each partition's parent, a row per partition: `EnableScopeParents("projects", "Id",
  "OrganizationId")`, once, after that table's own policy. Levee keeps a mapping in step with it, statement by
  statement, so moving a project is an update of its row. A parent's own tables (its members, its vendor connections)
  are under `EnableScopeParentIsolation(table, "OrganizationId")`: every partition of that parent reads them, in
  each of its subscopes, no other partition does, and only a platform operation writes them, as a shared table is
  written. A query with no filter of its own reads the right organization's rows: the policy is the filter. Each
  transaction's parent is pinned as its unit of work opens, so its admission and its handler read one parent's rows even
  if a move commits between them; a kept read is kept under the parent it read as. The table that names the parents is
  under a policy only the platform writes, so no partition chooses its own parent: `EnableScopePartitionReadOnly` (each
  project reads its own row), `EnableScopeParentIsolation` or `ShareAcrossScopes`. A schema has one such table, and a
  parent's table has its column's type. Run on a table that was shared, `EnableScopeParentIsolation` takes its policy's place.
  A parent's table its members change at its level (its profile, its settings) is under
  `EnableScopeParentWrites(table, "OrganizationId")` instead: read the same, and written by a member's write at the
  parent's level, only its own parent's rows, as well as by the platform; on the table naming the parents, by its parent
  column, a member changes a partition's other columns and never makes, moves or removes one
  ([Security](security.md#an-organizations-own-rows)). [Why](decisions/a-parent-above-the-partition.md).
- **Work a parent hands its partitions.** A caller held to a parent (an organization's webhook, an
  `IParentScopedPrincipal`) runs a partition's operation only where the partition's parent is its own as the unit of work
  pins it, and a write holds the partition's mapping row for share until it commits, so a move waits for it. A read at the
  parent's level (`Level = ScopeLevel.Parent`) is pinned to the caller's parent with no partition: read-only, it sees the
  parent's tables and the shared ones, no partition's and no billed send. Keys claimed across the parent's partitions
  (`IPartitionClaims`) are Levee's, reached only through its functions; a partition's routes go with it as it moves
  ([Security](security.md#work-handed-from-a-parent-to-one-of-its-partitions)). A parent has members of its own, each
  reaching every partition under it: a member's operation at a parent's level names the parent and is pinned to their
  membership there ([Security](security.md#membership-at-a-parents-level)).
- **Child rows.** A table of an aggregate's parts is isolated as its root is and held to it by a key over the root's id
  and scope (`HoldChildToRoot`), so a root that loads loads every child it has; a root whose scope is its own key holds
  its children by their key to it, isolated on that column, with no copy of the scope. [Aggregates](aggregates.md) has the
  mapping and what a save does.
- **Append-only.** `MakeAppendOnly(table)` refuses every update and delete on a table of the app's own, whoever asks, but
  Levee's removal of a row past the period a table's kept for after its partition ends
  ([Rows when a partition ends](#rows-when-a-partition-ends)).
- **Made again.** `LeveeSchema.Create` (`AddLeveeSchema`, `db schema`) and `LeveeJobsSchema.Create` (`db schema --jobs`)
  are safe to run where their objects are already there: what's there is kept, never dropped or rewritten, and what's
  missing is made, so run twice they leave what running once did. Oxbow's migrations run only past the version Oxbow
  records. So the app's first migration applies over a database `dotnet levee dev` made Levee's schema in before it had
  one, and a Tool runs `LeveeJobsSchema.Create` every deploy. Over an installation from an earlier release, `Create` does
  what `Upgrade` does; it never refuses one.
- **As a script.** A deploy that applies SQL rather than running the migrations prints them with
  `dotnet ef migrations script --idempotent`, which runs each migration's SQL inside PL/pgSQL, guarded by the history.
  Everything Levee writes into a migration runs there too, so the script applies over a fresh database or an earlier
  deploy's, and again.
- **Upgrading.** An installation from an earlier release runs `migrationBuilder.UpgradeLeveeSchema()`
  (`LeveeSchema.Upgrade(schema)`), safe to run again, then Levee's grants once more. The app's credential leads, which
  the upgrade leaves as the owner wrote them, are written after it from the app's one declaration: by the Tool, or, where
  the app's migrations write them instead, a migration of their own, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))`
  ([its prefix](sign-in.md#your-credentials-prefix)); a client or a key made under a lead the database doesn't list
  (0.14.0's `lvs_` and `lvk_`, after its upgrade) starts no Host until that write keeps it. The upgrade names Oxbow's job table (`public.oxbow_job`) for processes' keys where it's
  there; one configured otherwise (another schema or prefix) is named by `LeveeSchema.ProcessJobTable(jobs)`. Until an
  installation from before 0.10.0 is upgraded, a Host that registers a billed vendor action doesn't start, its
  message naming this fix, and a read of `IBilledSends` fails. Until one from before 0.0.1-alpha.6.6 is upgraded (with `LeveeJobsSchema.Upgrade` too where it
  has jobs) and the grants run again after it, neither does a Host whose catalog reads at a parent's level, nor one whose jobs' operations
  declare a discard ([Jobs & processes](jobs.md#a-job-that-ends-unfinished)); and a caller held to a parent is refused at
  its first operation. Oxbow's tables are brought to the version Levee calls (4, from 0.27.0) by `LeveeJobsSchema.Create()`,
  which the Tool runs every deploy before the modules and the grants; where the app's own migrations install them, a
  migration of the app's runs it. Until it's applied, the grants, the inbound module's install and a Host's start refuse,
  each naming that fix ([From 0.26 to 0.27](deploying.md#from-026-to-027)).
- **Upgrading to keys compared exactly (0.15.0).** The upgrade moves each isolation policy an earlier installer of
  Levee's wrote on the app's tables to the key compared exactly, maps each partition's parent again where the mapping
  kept another spelling than the table naming it, and moves every kept read on where anything changed. It moves a policy
  only where everything about it is what the installer wrote, an integer's key cast to any of the integers included; a
  policy under Levee's name written by hand, or changed since, is left as it is, and the Host's start names it: the
  installer again in a migration takes its place (each one drops Levee's own policies on the table first). One keyed by a
  column of no key's type is left too, and named with the migration that moves the column: its policy dropped (Postgres
  alters no column a policy reads), the column altered to a key's type that keeps each owner one value in one spelling
  (`bigint` where every value is a whole number in its range, `text` in one spelling per owner otherwise; a parent's with
  the parent mapping's column, then `EnableScopeParents` again), then the installer. Until the owner upgrades, a Host doesn't start, and one reaching a policy
  that compares its key through a cast or its column's collation, or a partition's or parent's write policy without its
  read, doesn't either. The old release's processes are stopped before the upgrade runs
  ([From 0.14 to 0.15](deploying.md#from-014-to-015)).
- **Generated code.** A scaffolded app's `.editorconfig` marks `Migrations/` generated, so a migration builds as
  `dotnet ef migrations add` writes it; Levee's rules still hold it.

A Tool runs the same definitions the tool prints, from the packages, never a copy of what `db` once printed embedded as
SQL, which a Levee upgrade wouldn't refresh: Levee's schema by `LeveeSchema.Create` and `Upgrade` (in a migration,
`AddLeveeSchema` and `UpgradeLeveeSchema`), Oxbow's side by `LeveeJobsSchema.Create` and `Upgrade` (`Levee.Oxbow`, after
Levee's), the app's roles by `LeveeSchema.Roles`, and on every deploy the grants, Levee's first, since they reset the app's role, then the queue's, in one
transaction ([the Tool, whole](#the-tool-whole) has where `connection` and each role's name come from). After its
migrations, Oxbow's side, made the first time and brought up to the release after:

<!-- snippet: tool-jobs-schema -->
```csharp
// Oxbow's tables, Levee's guard on them, the job table named for processes' keys, every deploy: installed the first
// time, and after that Oxbow's migrations past the version installed, with Levee's guard brought up to this release.
await using (var jobsSchema = new NpgsqlCommand(LeveeJobsSchema.Create(), connection))
{
    await jobsSchema.ExecuteNonQueryAsync(ct);
}
```
<!-- end-snippet -->

Then the app's roles, before their grants:

<!-- snippet: tool-roles -->
```csharp
// The app's logins, made the first time and held every deploy to what the grants accept: no superuser, no bypassing
// row-level security, no making roles or databases. Their passwords are the Tool's to set from its secrets.
await using (var roles = new NpgsqlCommand(LeveeSchema.Roles([app, jobs, identity, .. drains]), connection))
{
    await roles.ExecuteNonQueryAsync(ct);
}
```
<!-- end-snippet -->

<!-- snippet: tool-grants -->
```csharp
// The modules of Levee's own the app composes, installed the first time and brought up to their package's release after,
// then Levee's grants, which reset the app's role to its allow-list with each module's functions, Oxbow's, which follow
// them, and the drains' role's, which refuse the roles those name: in one transaction, so all hold or none. Each is the
// Levee release's own definition, refreshed by upgrading the package, never a copy of what the tool once printed.
await using (var grant = await connection.BeginTransactionAsync(ct))
{
    await using var grants = new NpgsqlCommand($"""
        {LeveeSchema.Modules(LeveeComposition.Modules)}
        {LeveeSchema.Grants(app)}
        {LeveeJobsSchema.Grants(app, jobs)}
        {LeveeSchema.Drains(drains)}
        """, connection, grant);
    await grants.ExecuteNonQueryAsync(ct);
    await grant.CommitAsync(ct);
}
```
<!-- end-snippet -->

The modules of Levee's own the app composes are installed in the grants' transaction, before them, so each role is granted
the functions its modules declare ([A module of Levee's own](modules.md#a-module-of-levees-own)).

An app that signs people in with Levee.Identity names sign-in's role among them (`LeveeSchema.Roles(app, jobs, identity)`),
and after Levee's grants sets up the store: its tables, migrated as the Levee release ships them, and that role's grants,
the `identity` schema and nothing of the app's ([Sign-in](sign-in.md#you-write)).

`Levee.Testing` runs the same setup for an app's own tests ([Testing](testing.md)).

### A tenant the platform seeds

A tenant the platform seeds gets its first member from the Tool too, in the owner's own transaction:
`LeveeOwner.GrantMembershipAsync(transaction, partition, subject, ["owner"], ct)`, which keeps a membership already there,
so a rerun never demotes anyone. As a verb of the Tool's, `dotnet levee dev tool -- first-member acme ada` in development,
into a tenant with no member yet:

<!-- snippet: tool-first-member -->
```csharp
// A tenant the platform seeds, its first member, before anyone is there to grant one through an operation: the owner's
// own transaction. A membership already there is kept, so a rerun never demotes anyone; a tenant with a member already,
// or under a parent whose members it inherits, gets no owner here, judged under the partition's turn the grant takes:
// every later member is an operation's.
if (args is ["first-member", var tenant, var member])
{
    await using var seed = await connection.BeginTransactionAsync(ct);
    if (await LeveeOwner.GrantMembershipAsync(seed, tenant, member, ["owner"], ct))
    {
        await using var held = new NpgsqlCommand("""
            select (select count(*) from public.levee_membership where partition = $1) > 1
              or exists (select 1 from public.levee_scope_parent where partition = $1)
            """, connection, seed) { Parameters = { new() { Value = tenant } } };
        if ((bool)(await held.ExecuteScalarAsync(ct))!)
        {
            throw new InvalidOperationException($"{tenant} has a member already, or its parent's: its next is granted through an operation.");
        }
    }
    await seed.CommitAsync(ct);
}
```
<!-- end-snippet -->

A person founds a tenant of their own with a founding write
([Security](security.md#a-tenant-founded-by-a-person)). An app adopting Levee imports each organization's members the same
way, `LeveeOwner.GrantParentMembershipAsync(transaction, organization, subject, roles, ct)`, its owner among them: a member
already there keeps their role, and every kept read is dropped as it commits.

**Held:** `LeveeOwner` anywhere but a Tool fails the build
([LEVEE018](rules.md#levee018-data-is-reached-only-through-the-operations-unit-of-work)); a grant takes the partition's
turn as an operation's change does, keeps a membership already there, and refuses a scope key in a partition's place;
the runtime role reaches memberships only through Levee's functions, each held to its own partition
([the runtime role](#the-runtime-role)). Nothing of Levee's refuses a seed into a tenant with members: the docs' verb
throws for one. **You decide:** which tenants the platform seeds, the verb and its arguments, and the top role it grants.

### Read by a partition, written by the platform

A table under `EnableScopePartitionReadOnly(table, column)` (`db isolate <table> <column> --partition --read-only`) holds
what the platform decides for a partition: every subscope of the partition its column names reads its rows, no other
partition reads them, and only a platform operation (`Platform = true`) writes them:

<!-- snippet: partition-read-only-migration -->
```csharp
migrationBuilder.EnableScopePartitionReadOnly("plans", "Tenant"); // each partition reads its plan; only the platform sets it
```
<!-- end-snippet -->

A partition's own write operation that writes one is answered as Postgres answers it, with no refusal of Levee's own (a
read's write is refused `effects.undeclared`, as any is):

- **An insert** is refused `scope.violation`, as a row inserted outside the scope is.
- **An update or delete EF tracked** (the row loaded, changed or removed, then saved) finds no row it may write, so it's
  refused `store.stale`, as a row changed first is: read again and it's refused the same way, so don't retry it.
- **A set-based or raw update or delete** (`ExecuteUpdate`, `ExecuteDelete`, `ExecuteSql`) changes no row and answers 0,
  with no error.

So a partition's change to what it reads is a platform operation of the app's, which the access policy grants to whoever
may make it ([why the answers stay Postgres's](decisions/a-read-only-partitions-write-answered-as-it-is.md)).

**Held:** Postgres's policy, whatever code writes: no other partition reads a row, and no write but a platform
operation's lands. The policy compares the key exactly, and the Host doesn't start on one an earlier release installed
until the owner upgrades ([Keys inexact](reference/startup-checks.md#keys-inexact)); a schema given by place, as a column
type was before 0.15.0, fails the build ([LEVEE189](rules.md#levee189-an-isolations-schema-is-named)). Nothing refuses a
handler checking the partition instead: only the policy holds it. **You decide:** which tables the platform decides for a
partition, the column naming it, and who may send the platform operation that writes one.

### A parent's rows, read by its partitions

Where partitions belong to something above them ([a parent above the partition](#setup-as-the-owner)), the table naming
each partition's parent takes a policy only the platform writes, then `EnableScopeParents`, and each of the parent's own
tables is read by every partition under it. An operation's scope stays its partition's: the policy reads the parent the
unit of work pinned, never a key naming both, nor a handler's filter.

<!-- snippet: scope-parents-migration -->
```csharp
// The projects' table names each project's organization, under a policy only the platform writes; then each of an
// organization's own tables is read by every project under it.
migrationBuilder.EnableScopePartitionReadOnly("projects", "Id");
migrationBuilder.EnableScopeParents("projects", "Id", "OrganizationId");
migrationBuilder.EnableScopeParentIsolation("organization_members", "OrganizationId");
```
<!-- end-snippet -->

**Held:** the table naming the parents held otherwise than Levee holds it, and a table the role reaches with no policy,
stop the Host ([Parents unheld](reference/startup-checks.md#parents-unheld),
[Unprotected](reference/startup-checks.md#unprotected)), and so does a parent's policy from before 0.15.0, until the owner
upgrades ([Keys inexact](reference/startup-checks.md#keys-inexact)); Postgres's policies hold a parent's rows to its
partitions' reads and the platform's writes, and the runtime role learns no parent but its own
([the runtime role](#the-runtime-role)). **You decide:** what a parent is, the table naming each partition's and its
columns, which tables are a parent's, and the platform operation that moves a partition.

### A holder inside a scope

Inside a project, its agents (a source, a destination, a connection) each hold rows and credentials of their own, which
the project's other agents never reach. Each is a holder: an opaque key inside the scope (`agent:{id}`), never part of
the scope's key, so the project's quotas, kept reads and partition rows stay the project's. The holder's table takes its
scope's isolation first, then the holder's on the column naming each row's holder; a row with none is the project's,
seen by every operation in it.

<!-- snippet: holder-migration -->
```csharp
// Each agent's connections in its project: the project's scope first, then the holder inside it. A row with no holder is the project's.
migrationBuilder.EnableScopeIsolation("agent_connections", "Project");
migrationBuilder.EnableScopeHolderIsolation("agent_connections", "Holder");
```
<!-- end-snippet -->

The holder comes from the caller, as its scope can: an `IHeldPrincipal`, an `IScopedPrincipal` too, made where the app
authenticates the agent's credential, or from a key Levee issued for it ([A key issued for a resource](sign-in.md#a-key-issued-for-a-resource)).
It runs only in its own scope's key, or in no one's.

<!-- snippet: held-principal -->
```csharp
// An app's agent, as the Host authenticates its credential: its project is its scope and the agent its holder there, so every
// table held by holder shows it its own rows and the project's unheld ones, never a sibling agent's.
internal sealed record AgentCaller(string Project, Guid Agent) : Principal($"agent/{Agent}"), IScopedPrincipal, IHeldPrincipal
{
    string IScopedPrincipal.ScopeKey => Project;

    string IHeldPrincipal.Holder => $"agent:{Agent}";
}
```
<!-- end-snippet -->

The unit of work sets the holder beside the scope as its transaction opens, and the holder's policy reads it:

- **A held row** is read and written only by an operation holding the same holder, compared exactly as every key is, or
  by one reaching every holder.
- **An operation with no holder** (a member's, the platform's) sees no held row: closed by default.
- **Every holder's rows**, what an admin listing or rotating each agent's connections reads, is declared on the operation,
  `[Operation(..., Holders = Holders.Any)]`; the catalog shows it, `dotnet levee diff` reports a change to it as
  breaking, and a caller holding a holder is refused it, `scope.holder`.
- **The platform's own work for one holder** names it in its input (`IHeldOperation.HolderKey`), sent by a
  `SystemPrincipal` or a job it enqueued alone: any other caller naming one is refused `scope.holder`, and the operation is
  internal ([LEVEE215](rules.md#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations)). A null or empty
  `HolderKey` names no holder, whoever sends it: an operation that names one only where it has one (an agent in one
  environment, none in another) runs as its caller holds elsewhere, and the policy sees no holder. A blank one is refused.

The policy is restrictive: it narrows what the scope's isolation admits and never widens it. A holder may write its own
rows and the project's unheld ones, so it may also clear its own row's holder or take an unheld row as its own: neither
reaches anything it couldn't read or change already. A module's table declares it on its mapping,
`e.HasScopeHolderIsolation(c => c.Holder)` (a string or a Guid, nullable), installed by `EnableDeclaredIsolation`. The
owner's work across scopes (`LeveeOwner.AcrossScopesAsync`) reaches every holder's rows. An aggregate whose root is held
keeps its holder not null, its parts' key to it covering the holder.

The holder goes wherever the scope goes ([the decision](decisions/a-holder-carried-wherever-the-scope-goes.md)):

- **A `[Cached]` read** is kept under its holder (or every holder) beside its scope, a shared one too, so each agent's
  answer is its own; a read whose nested read holds otherwise keeps nothing.
- **An idempotency key** is claimed under its holder and its reach: one agent's answer is never replayed to another
  sending the same key. A key claimed before holders holds none, and replays to its caller as before. Its parts
  together fit at any length, its holder's too: the ledger holds the whole key by its SHA-256 and compares it whole
  ([the decision](decisions/a-ledger-key-of-any-length.md)), as a once marker's does. A Host still takes an `Idempotency-Key` of 1 to
  255 characters, none a control character (`LeveeClient` sends only visible ASCII).
- **The audit, a billed send's record, a once marker and a usage report** carry the holder and whether the call reached every holder; the
  app's role reads a held call's record as it reads that call's rows: its holder's own and the project's plain ones, every
  holder's to an operation reaching them. A drain's role reads them all, and each product event carries its
  call's `holder` ([Product events](events.md#two-sources)).
- **A job** carries its enqueuer's holder (`JobPrincipal.Holder`), a process the holder it was started in; each runs
  holding exactly that, its target and a process's steps compared by holder as by scope, and the queue's guard holds
  its row to the transaction's holder ([Jobs](jobs.md#an-operation-as-a-job)).
- **A sealed credential, an endpoint's path and an OAuth grant's tokens** on a held row are sealed under that row's holder:
  only a call holding it opens one. An operation reaching every holder lists, rotates and disconnects them, and opens none;
  an unheld row's keep the purposes they had before holders. A row given a holder in an operation has what it kept sealed
  again under that holder in the same save; an OAuth grant is disconnected first and consented to again as the holder.
  A long step's handover reads a held row as its process's holder.
- **A vendor's delivery** to a held row runs as its holder: kept, deduped, polled and held over a socket per holder, its keys
  opened only as that holder ([An agent's own connection](inbound.md#an-agents-own-connection)).
- **A change signal** a held call raises still names no row: `levee_signals` is one channel every listener of the
  database hears, so a key only its holder may see never travels on it.

**Held:** Postgres's restrictive policy, whatever code reads or writes; the dispatcher refuses a held caller outside its
own scope's key, at a parent's level, across every scope or reaching every holder, and an input's holder from anyone but
the platform, `scope.holder`, before anything opens; a held table whose holder policy isn't Levee's, or that isn't over
exactly one scope's or partition's isolation, or that its mapping declares held without the policy, stops the Host
([Holder unheld](reference/startup-checks.md#holder-unheld)); sharing a held table fails its migration; setting the
holder by hand fails the build ([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)), and so does an
input's holder on an operation a client can call
([LEVEE215](rules.md#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations)); a held table keeping a
sealed credential, an endpoint or a grant its mapping doesn't declare held stops the Host; opening a held row's credential
from another holder's call, or one reaching every holder, is refused before anything is sent
([run-time checks](reference/run-time-checks.md#connections)); a job restored holding other than it
was enqueued holding doesn't run. A policy installed by hand and later dropped is noticed only where the mapping declares it. **You decide:** what a holder is and its key's
spelling, which tables are held and the column naming each row's, which operations reach every holder, and who may
call them.

### Rows when a partition ends

A partition ended ([A partition ended](security.md#a-partition-ended)) leaves no row of the app's behind that no migration
spoke for: each table `levee_scope()` holds to a partition says, once, in a migration (the one that makes it, or one of
its own for a table made before), what its rows of an ended partition become:

<!-- snippet: partition-ending-migration -->
```csharp
// What an ended account's rows become, each the owner's to declare: kept for a reason and a period, or removed.
migrationBuilder.KeepAfterEnding("agreements", "What a person agreed to is kept seven years for the regulator.", KeptFor.Days(2555));
migrationBuilder.RemoveAtEnding("notes"); // every mode's and holder's rows, which the handler doesn't reach
```
<!-- end-snippet -->

- **`KeepAfterEnding(table, reason, period)`** keeps them, every subscope's and holder's: the reason as a person reads it,
  the period after the ending (`KeptFor.Days(n)`, or `KeptFor.Ever`, said so). Both are recorded
  (`levee_partition_disposition`).
- **`RemoveAtEnding(table)`** has Levee remove them as the ending write finishes, after its handler's last save: what the
  handler can't reach (another subscope's, another holder's, a table only the platform writes). Levee removes a row only
  from a table so declared, only once no row of another table references it, children before their parents whatever was
  declared first; a row still referenced (another partition's, or an undeclared table's) fails the ending instead of
  cascading.
- **Neither:** the handler removes them itself, or the ending fails, rolled back, its log naming the table. Nothing checks
  a table before an ending meets a row of it there, so a test ends a partition that has written to every table it uses.

A kept row is kept for what its reason needs, and read after by the platform's operations alone: from the ending's commit
every unit of work in the partition is refused, its person's included. So it holds what the reason needs of them and no
more (a phone on the agreement they made, not their notes), each personal column marked
([Data about a person](security.md#data-about-a-person)), and it's copied there before the ending, while the account still
answers ([An account ended by its person](security.md#an-account-ended-by-its-person)).

Each refuses, as the migration runs, a table no scope holds a partition's row in, one of Levee's own, a kept table with
no reason, and any declaration before `UpgradeLeveeSchema()` has brought Levee's schema to 0.37. Declared again, a table's rows become what it now says. A table renamed, or dropped and made again, loses its
declaration, so an ending refuses its rows until it's declared again.

A table's own declaration decides its rows, whatever its parent's says. An ordinary table's removal reaches none of the
tables inheriting from it: each held to a scope goes as it's declared, and one held to none (no policy of its own, so no
declaration can speak for it) fails the ending while it holds a row of the partition, whatever its parent is declared:
isolate it (`EnableScopeIsolation`), then declare it. A partitioned table is removed
through its root, its partitions with it, unless one of them is held to a scope of its own: then the root's rows of the
partition, whichever partitions hold them, fail the ending, and none goes through it.

A policy of the app's own on such a table has to admit the ending's reads. The ending removes a table's rows, looks for any
left, and looks for rows referencing them, as the platform (`levee_platform()` true) under each table's own row security,
which Levee's isolation forces. A restrictive policy of the app's that hides a row from the platform hides it from all
three: the row isn't removed, isn't found left, and the ending commits with it still there. A foreign key pointing into a
table whose own forced policy hides the rows it points at goes unseen the same way. So such a policy passes the platform:
`create policy <your_policy> on <your_table> as restrictive using ((select levee_platform()) or <your_condition>)`.

A table kept for `KeptFor.Days(n)` loses an ended partition's rows once n days have passed since the ending (days of UTC, from
the tombstone's `ended_at`): Levee's periodic job removes them (`levee_process_keys`, wherever a process works a queue), and
`LeveeSchema.SweepExpiredKeys()` does, run by the owner on a schedule of its own, where none does. Only an ended partition's
rows go, only from a table whose declaration still holds, and only where no row of another table references them; a table
kept `KeptFor.Ever` keeps them for good. A table the sweep can't clear (a row another table references, a trigger that refuses
or passes over the delete) is a warning in the log, with why and the fix, and the other tables are cleared; every sweep tries
it again. A row written into an ended partition after its rows were swept is the app's own to remove.

Levee removes past a period only from an ordinary table held to a scope by one column: a kept table with a period that's
partitioned, a partition, inherits from another or is inherited from, is isolated by more than one column, or carries a
policy of the app's own (which could hide a row from the sweep) is refused as it's declared (`KeptFor.Ever` is allowed),
and one that becomes so later is passed over, with a warning.

A table both append-only and kept for a period (`MakeAppendOnly` and `KeepAfterEnding` with a period, in either order) still
refuses every update and delete, the runtime role's and any function of the owner's alike, but the delete of a row past its
period by a role of the installation's own, `levee_expiry_` and 16 hex digits of its database and schema, which logs in to
nothing and which only Levee's sweep acts as. The owner's migration makes that role as it declares the table, so only then
does the owner need the right to make roles; one without it is refused that declaration alone, its hint naming what a role
that makes roles runs (`create role … nologin; grant … to <owner> with inherit true, set true;`). An aggregate's child table,
whose removal writes its root, can't be both. The audit's own tables stay append-only with no exception.

**Held:** Levee deletes only from a table its owner declared, and every table held to a scope holds none of an ended
partition's rows but those declared kept, or the ending's write doesn't commit; a kept table's row goes only once its period
has passed since the ending, and an append-only one's only by Levee's expiry role, refused to anyone else by its trigger.
**You decide:** which tables keep their rows, why, for how long and what of a person they hold, and which are removed.

### The Tool, whole

The docs' Tool is every step above, in its order, compiled with the rest; on Levee.Identity it opens
`using Levee.Identity;` too, for `LeveeIdentitySetup`. Its host and the owner's login:

<!-- snippet: tool-owner -->
```csharp
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is. Its content root is beside its build, where its appsettings files
// are copied, so they're read wherever it runs from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
```
<!-- end-snippet -->

then what it reads, handed to the owner's work:

<!-- snippet: tool-settings -->
```csharp
// The roles it makes and grants, by the names the Hosts connect as (Postgres:Logins:<login>:Username, dev's defaults where
// none is set), and the clients it registers at the identity provider, each its id and secret from the Tool's settings.
var app = builder.Configuration["Postgres:Logins:app:Username"] ?? "app";
var jobs = builder.Configuration["Postgres:Logins:jobs:Username"] ?? "jobs";
var identity = builder.Configuration["Postgres:Logins:identity:Username"] ?? "identity";
// The drains' roles the app's registration declares, read by calling it as a Host does: a login merely in the settings grants
// nothing, and one it names is granted as the role its settings give it.
var registered = new ServiceCollection();
registered.AddExamples(builder.Configuration, builder.Environment);
string[] drains = [.. LeveeOwnerPlan.Of(registered).DrainLogins.Select(login => builder.Configuration[$"Postgres:Logins:{login}:Username"]
    ?? throw new InvalidOperationException($"The app declares a drain with the login {login}, which the settings don't name (Postgres:Logins:{login}:Username). Fix: give it its role's name there, as the Hosts are given it."))];
// A web's redirects are its URL's: dev gives the Tool Levee:Webs:Site once it knows it, so a later run registers it, and a
// deploy sets the same key.
var web = builder.Configuration["Identity:Web:ClientId"] is { Length: > 0 } id && builder.Configuration["Levee:Webs:Site"] is { Length: > 0 } site
    ? new WebClient(id, builder.Configuration["Identity:Web:Secret"]!, new Uri($"{site.TrimEnd('/')}/signin-oidc"), new Uri($"{site.TrimEnd('/')}/signout-callback-oidc"))
    : null;
var platform = builder.Configuration["Identity:Platform:ClientId"] is { Length: > 0 } platformId
    ? new PlatformClient(platformId, builder.Configuration["Identity:Platform:Secret"]!)
    : null;
// A release task runs to its end, or fails the rollout with its exception.
await OwnerWork.RunAsync(owner, app, jobs, identity, drains, web, platform, args, CancellationToken.None);
```
<!-- end-snippet -->

What it reads: the server and the owner's login as every process reads its own (`Postgres:Host`, `Postgres:Database`,
`Postgres:Logins:owner:Username` and `Password`, [TLS to Postgres](#tls-to-postgres)); the roles' names as the Hosts
connect as them (`Postgres:Logins:app:Username`, `jobs`, `identity`, and `drain` where the Hosts drain); a web's URL (`Levee:Webs:<Web>`); and each client's
id and secret (`Identity:Web:ClientId` and `Secret`, `Identity:Platform:ClientId` and `Secret`). `dotnet levee dev` sets
the server, the logins and the webs' URLs, and runs the Tool from its directory, so its own
`appsettings.Development.json` gives it the clients ([Sign-in](sign-in.md#clients)); a deploy sets every one from its
secret store (`Postgres__Logins__owner__Password`, `Identity__Web__Secret`).

`OwnerWork.RunAsync` checks first that the upgrade is one this release can finish (`LeveeIdentitySetup.CheckUpgradeAsync`),
then runs the app's migrations, then every step after on one connection of the owner's: Oxbow's side,
the roles and the grants above, sign-in's store and its clients ([Sign-in](sign-in.md#you-write)), and a verb the run is
given (`first-member`, [above](#a-tenant-the-platform-seeds); `first-operator`, [Outside an operation](#outside-an-operation); `backfill-claims`,
[Security](security.md#switching-routing-to-claims); `adopt-clients`,
[Sign-in](sign-in.md#adopting-an-existing-installation)). Whole, with the access words its back office is registered for:

<!-- snippet: tool-owner-work -->
```csharp
// The back office's access words: its own operations' (platform-admin), and every word the top role grants (owner's:
// owner, member). A client grants and invites no role beyond its words (access.beyond_issuer), so without them it
// couldn't make an organization's first owner. The access policy still lets it send only what it grants the back office.
public static IReadOnlyCollection<string> PlatformAccess { get; } = ["platform-admin", "owner", "member"];

/// <param name="owner">The schema owner's data source: the Tool runs as the owner, never the app's role.</param>
/// <param name="app">The app's runtime role.</param>
/// <param name="jobs">The role that works the queue.</param>
/// <param name="identity">Sign-in's store's role.</param>
/// <param name="drains">The drains' roles, each reading every scope's audit: the logins the Hosts' options declare for them, none where they declare no drain.</param>
/// <param name="web">
/// The web the identity provider signs people in for, registered as its client, its funnel starting guests server-to-server;
/// null where none is set.
/// </param>
/// <param name="platform">The platform's own back office, registered as its client; null where none is set.</param>
public static async Task RunAsync(NpgsqlDataSource owner, string app, string jobs, string identity, IReadOnlyList<string> drains, WebClient? web,
    PlatformClient? platform, string[] args, CancellationToken ct)
{
    // A verb short of an argument would run every deploy step, then nothing of its own: refused before any runs.
    if (args is ["first-operator" or "first-member" or "persona" or "backfill-claims" or "adopt-clients", ..]
        and not (["first-operator", _] or ["first-member", _, _] or ["persona", _, _] or ["backfill-claims"] or ["adopt-clients", _]))
    {
        throw new ArgumentException($"'{string.Join(' ', args)}' isn't a verb of the Tool's: first-operator <subject>, first-member <tenant> <subject>, "
            + "persona <address> <tenant>, backfill-claims, adopt-clients <file>.", nameof(args));
    }
    // Before anything is migrated: an upgrade this Levee release can't finish is refused while every schema is still the
    // running release's, so that release can go on running.
    await LeveeIdentitySetup.CheckUpgradeAsync(owner, ct);

    // The app's migrations, as the owner, then every step after on one connection of the owner's.
    using (LeveeOwner.Run())
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
        await db.Database.MigrateAsync(ct);
    }
    await using var connection = await owner.OpenConnectionAsync(ct);

    // A searched table its migration left filling (one too large to fill in a migration's one transaction), filled a batch
    // at a time, each committed, so the running release's writes go on between them; then the words a contended delete left
    // dropped: nothing where every search is ready and clean.
    await using (var fill = new NpgsqlCommand(LeveeSchema.FillSearch(), connection))
    {
        fill.CommandTimeout = 0;
        await fill.ExecuteNonQueryAsync(ct);
    }

    // Oxbow's tables, Levee's guard on them, the job table named for processes' keys, every deploy: installed the first
    // time, and after that Oxbow's migrations past the version installed, with Levee's guard brought up to this release.
    await using (var jobsSchema = new NpgsqlCommand(LeveeJobsSchema.Create(), connection))
    {
        await jobsSchema.ExecuteNonQueryAsync(ct);
    }

    // The app's logins, made the first time and held every deploy to what the grants accept: no superuser, no bypassing
    // row-level security, no making roles or databases. Their passwords are the Tool's to set from its secrets.
    await using (var roles = new NpgsqlCommand(LeveeSchema.Roles([app, jobs, identity, .. drains]), connection))
    {
        await roles.ExecuteNonQueryAsync(ct);
    }

    // The modules of Levee's own the app composes, installed the first time and brought up to their package's release after,
    // then Levee's grants, which reset the app's role to its allow-list with each module's functions, Oxbow's, which follow
    // them, and the drains' role's, which refuse the roles those name: in one transaction, so all hold or none. Each is the
    // Levee release's own definition, refreshed by upgrading the package, never a copy of what the tool once printed.
    await using (var grant = await connection.BeginTransactionAsync(ct))
    {
        await using var grants = new NpgsqlCommand($"""
            {LeveeSchema.Modules(LeveeComposition.Modules)}
            {LeveeSchema.Grants(app)}
            {LeveeJobsSchema.Grants(app, jobs)}
            {LeveeSchema.Drains(drains)}
            """, connection, grant);
        await grants.ExecuteNonQueryAsync(ct);
        await grant.CommitAsync(ct);
    }

    // Sign-in's store, every deploy, after Levee's grants: Identity's and OpenIddict's tables as this Levee release ships them,
    // the identity role's grants (that schema, and nothing of the app's), the web the provider signs people in for (its
    // funnel's /try starts a guest, and its /start signs people in from its own pages), and the platform's back office,
    // limited to the access words it's registered for (PlatformAccess).
    await LeveeIdentitySetup.MigrateAsync(owner, ct);
    await using (var identityGrants = new NpgsqlCommand(LeveeIdentitySetup.Grants(identity), connection))
    {
        await identityGrants.ExecuteNonQueryAsync(ct);
    }
    if (web is not null)
    {
        await LeveeIdentitySetup.WebClientAsync(owner, web.ClientId, web.Secret, web.Redirect, web.SignedOut, guests: true, firstParty: true, ct);
    }
    if (platform is not null)
    {
        await LeveeIdentitySetup.PlatformClientAsync(owner, platform.ClientId, platform.Secret, PlatformAccess, ct);
    }

    // The first operator, before any exists to add one through the platform: the owner's own write, in its own transaction.
    // Row-level security binds the owner too (Levee forces it), and only the platform writes the operators every scope
    // reads, so the transaction is held across scopes first. Only into an empty table, two runs at once taking turns:
    // every later operator is added through an operation, by an operator.
    if (args is ["first-operator", var subject])
    {
        await using var seed = await connection.BeginTransactionAsync(ct);
        await LeveeOwner.AcrossScopesAsync(seed, ct);
        await using (var turn = new NpgsqlCommand($"lock table {AppDbContext.OperatorsTable} in share row exclusive mode", connection, seed))
        {
            await turn.ExecuteNonQueryAsync(ct);
        }
        await using var insert = new NpgsqlCommand($"""
            insert into {AppDbContext.OperatorsTable} ("Id", "Subject", "AddedAt")
              select gen_random_uuid(), $1, now() where not exists (select 1 from {AppDbContext.OperatorsTable})
            """, connection, seed) { Parameters = { new() { Value = subject } } };
        await insert.ExecuteNonQueryAsync(ct);
        await seed.CommitAsync(ct);
    }

    // A tenant the platform seeds, its first member, before anyone is there to grant one through an operation: the owner's
    // own transaction. A membership already there is kept, so a rerun never demotes anyone; a tenant with a member already,
    // or under a parent whose members it inherits, gets no owner here, judged under the partition's turn the grant takes:
    // every later member is an operation's.
    if (args is ["first-member", var tenant, var member])
    {
        await using var seed = await connection.BeginTransactionAsync(ct);
        if (await LeveeOwner.GrantMembershipAsync(seed, tenant, member, ["owner"], ct))
        {
            await using var held = new NpgsqlCommand("""
                select (select count(*) from public.levee_membership where partition = $1) > 1
                  or exists (select 1 from public.levee_scope_parent where partition = $1)
                """, connection, seed) { Parameters = { new() { Value = tenant } } };
            if ((bool)(await held.ExecuteScalarAsync(ct))!)
            {
                throw new InvalidOperationException($"{tenant} has a member already, or its parent's: its next is granted through an operation.");
            }
        }
        await seed.CommitAsync(ct);
    }

    // A persona a stage's people and tests sign in as: the person holding the address confirmed, made where no one does, the same
    // subject every run however the address is written. They sign in by a code to it, so the Host declares that code method
    // (SmsCodes for a phone number, EmailCodes for an email); a member of the tenant they'll use, granted as any seed is.
    if (args is ["persona", { } address, { } workspace])
    {
        var persona = await LeveeIdentitySetup.PersonAsync(owner, address, ct);
        await using var seed = await connection.BeginTransactionAsync(ct);
        await LeveeOwner.GrantMembershipAsync(seed, workspace, persona, ["member"], ct);
        await seed.CommitAsync(ct);
    }

    // Before routing reads the claims: every text written before they were, its delivery's claim and its conversation's
    // route, once live writes already claim both. A claim made live since is kept, so a conversation begun during the
    // backfill stays where it began.
    if (args is ["backfill-claims"])
    {
        await using var backfill = await connection.BeginTransactionAsync(ct);
        await LeveeOwner.AcrossScopesAsync(backfill, ct);
        await using var texts = new NpgsqlCommand("select project, connection, event_id, line, phone from inbound_texts order by id", connection, backfill);
        List<(string Project, string Connection, string EventId, string Line, string Phone)> written = [];
        await using (var read = await texts.ExecuteReaderAsync(ct))
        {
            while (await read.ReadAsync(ct))
            {
                written.Add((read.GetString(0), read.GetString(1), read.GetString(2), read.GetString(3), read.GetString(4)));
            }
        }
        foreach (var text in written)
        {
            await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Dedup, $"event:{text.Connection}:{text.EventId}", text.Project, ct);
            await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, $"conversation:{text.Line}:{text.Phone}", text.Project, ct);
        }
        await backfill.CommitAsync(ct);
    }

    // Moving from another provider: each tenant's server keeps the client id and secret it already sends. Its secret's SHA-256
    // is all Levee keeps, so a rerun keeps each as it is, and a client its tenant revoked since stays revoked.
    if (args is ["adopt-clients", var exported])
    {
        await using var adopt = await connection.BeginTransactionAsync(ct);
        foreach (var line in await File.ReadAllLinesAsync(exported, ct))
        {
            // <row id>,<tenant's scope key>,<client id>,<hex SHA-256 of its secret>
            var (id, scope, clientId, hash) = line.Split(',') is [var i, var s, var c, var h] ? (Guid.Parse(i), s, c, Convert.FromHexString(h))
                : throw new FormatException($"Not a client: {line}");
            await LeveeOwner.AdoptClientAsync(adopt, scope, id, clientId, hash, ["member"], ct);
        }
        await adopt.CommitAsync(ct);
    }
}
```
<!-- end-snippet -->

### A master that isn't the owner

On a managed database (RDS and the like) the role that makes roles is the master the hosting made: no superuser, owning
the database it was given but not `public` once the app's owner does, while the owner, which runs the migrations and the
grants, makes no roles. There the master runs `LeveeSchema.Roles`, and the owner everything after it. Postgres takes a
privilege back only as the role that granted it, and refuses a revoke outright from a role holding nothing on the object,
so `Roles` revokes each of PUBLIC's grants of `create` and `usage` on `public` and `temporary` on the database as the role
that made it: the owner's as `public`'s owner (or the database's), a grant the master made as the master. The role
running it is that role, inherits its privileges, or sets role to it for that revoke alone and back. A master that made
the owner may grant itself the owner to set role to, without holding the owner's privileges outside it:

```sql
grant app_owner to master_role with inherit false, set true;
```

What PUBLIC still holds after is refused, naming who granted it and that grant; where PUBLIC holds nothing there (a
rerun, or an owner that revoked it itself) there's nothing to revoke, and making roles is all it needs. A role that owns
`public` or the database, or the one running `Roles`, is never one of the app's: `Roles` refuses to name it.

## In development

`dotnet levee dev` runs the setup above for a Host it starts in Development naming no server of its own, by the steps `Levee.Testing` runs for a test, so development, the pipeline test and production's owner set a
database up one way:

- **The container:** Postgres in Docker, the checkout's own: `levee-acme-billing-dev-<checkout>`, the hash of the app
  root's real path, so two worktrees of one app run side by side, each on its own data, and the same checkout always
  finds its own. Its data is in a volume of that name, published on `127.0.0.1` alone, on a port from 5433 up remembered
  in the checkout's `.levee/dev-ports.json` beside the webs' (one another checkout's Postgres took first moves it on).
  It's kept running between runs; `dotnet levee dev down` stops it, its data kept, and `dotnet levee dev --reset-database`
  removes it and its volume first, so it starts empty.
- **The image is the app's.** `postgres:17-alpine`, as `Levee.Testing` runs, unless the Hosts name another as the MSBuild
  property `LeveeDevPostgresImage`, read as each Host evaluates it, so the app's `Directory.Build.props` names it once:

  ```xml
  <LeveeDevPostgresImage>pgvector/pgvector:pg17</LeveeDevPostgresImage>
  ```

  Hosts that name different ones refuse the run. The volume records the image that wrote it, and one another image
  wrote is refused rather than opened, with `--reset-database` as the fix. Its data is at `PGDATA`, the volume's mount,
  for an image of any version; a Postgres 18 image also mounts an empty volume of its own at `/var/lib/postgresql`, which
  dev removes with the container (one removed by hand without `--volumes` leaves it, unmarked: `docker inspect` the
  container first to find it). The app's pipeline and browser test projects read the same property, so `LeveePostgres` runs it too
  ([testing](testing.md#your-choice)).
- **Whose it is.** The container and its volume carry labels: dev's, the app's, the checkout's path and this machine's
  (an id made once per user). One of their name without this checkout's labels is refused, never used or removed.
  `dotnet levee dev prune` removes the app's containers and volumes whose checkout is gone (its directory confirmed not
  there; one that can't be read is kept), made on this machine, each read whole by its labels, never by its name; every
  checkout that's still there keeps its own, stopped or running. The app-wide `levee-acme-billing-dev` dev made before a
  checkout had its own is never used or removed: a checkout on an earlier Levee still uses it, so dev names it with how
  to retire it ([the decision](decisions/dev-makes-a-database-per-checkout.md)).
- **As its owner, every run:** the app's role and, with jobs, the jobs role, as `LeveeSchema.Roles` makes them (no superuser,
  no bypassing row-level security, owning nothing), PUBLIC's defaults revoked; Levee's schema made, or brought up to date (`Upgrade`) once it's there;
  Oxbow's tables installed, or migrated to the release's version; then the app's migrations, by its Tool
  (`Postgres__Logins__owner__Username` and `__Password` set, with the server's) or, without one, by `dotnet ef database update` with the owner's connection, only those
  not yet applied; the app's credential leads written ([its prefix](sign-in.md#your-credentials-prefix)), where neither its migrations
  nor its Tool write them, from its composition's one declaration (a migration's is never read); then the job table named and the roles granted (`db grants <app role> --jobs-role <jobs role>`). A step that's done is done again
  harmlessly, so a rerun brings the database up to the code. What the app's migrations or its Tool make (`AddLeveeSchema()`, `LeveeSchema.Create`,
  `LeveeJobsSchema.Create`, Oxbow's migrations) dev leaves to them.
- **The roles are the ones the Hosts name.** Dev reads each Host's `Postgres:Logins:app:Username` and
  `Postgres:Logins:jobs:Username` wherever it reads a Host's settings (its appsettings, user secrets, launch profile or
  the environment), across every Host it would give its database, not only those a run starts: the database has one of
  each, and a Host that names none takes it. With none named, they're `app` and `jobs`. Two Hosts that name different
  ones refuse the run, as does a name Postgres reads as something else or reserves (`public`, `user`, `pg_…`, `select`), the container's
  owner, or one role for both. A kept database already granted to other roles is refused too, since granting these as
  well would leave those reaching it: `--reset-database` starts it empty, made for the roles the Hosts name.
- **The Tool is the owner, and given the same keys.** It runs with the owner's login (the container's owner, `postgres`,
  password `levee`) and the Hosts' (`Postgres__Logins__app__Username`, `Postgres__Logins__jobs__Username` and their
  passwords), so a Tool that makes or grants the roles names the ones the Hosts connect as, as the docs' own reads them.
  It runs in Development from its own directory, so its own settings are read as a Host's are: what it alone needs in
  development (the web client it registers for sign-in, [Clients](sign-in.md#clients)) is
  `src/<App>.Tool/appsettings.Development.json`. Each line it writes is shown, prefixed with its name, and a Tool that
  fails stops the run. `dotnet levee dev tool -- <args>` runs it the same way, with what follows `--`, for a verb of its
  own (registering a client, a seed), against the database dev made, which it refuses until dev has set it up. Where
  every Host names a server of its own, the Tool is yours to run against it ([Clients](sign-in.md#clients)).
  A Tool whose own sources call `LeveeSchema.Grants` is the one that grants:
  dev's grant steps aside, and once the Tool has run the database must be granted to the roles the Hosts name, Oxbow's
  grants (`LeveeJobsSchema.Grants`, after Levee's, which reset the role) included, or the run is refused.
- **A seed is the Tool's.** Dev runs the Tool every run with no verb, so a Tool's run without one is its owner setup:
  migrating, then, in Development alone (`builder.Environment.IsDevelopment()`), seeding what a developer starts from,
  each safe to run again. Dev has no seed step of its own ([its decision](decisions/a-seed-is-the-tools.md)); a
  production deploy runs the same Tool, which seeds nothing there.
- **The first migration after dev.** A scaffold from before 0.17.1 has no migration, so its first `dev` makes Levee's
  schema and Oxbow's tables itself (one since ships its first, which makes Levee's schema). The app's first migration still calls `AddLeveeSchema()` (and, if it installs Oxbow's tables,
  `LeveeJobsSchema.Create()`), as it must for production: the next `dev` applies it over what's there, which it keeps
  ([made again](#setup-as-the-owner)), with no `--reset-database`. Oxbow's own migrations from version 0
  (`OxbowSchema.GetMigrations(0)`) aren't safe to run again; `LeveeJobsSchema.Create()` is what a migration runs.
- **Each Host** is given the server (`Postgres__Host`, `Postgres__Port`, `Postgres__Database`, and `Postgres__SslMode`
  `Disable`, since the container speaks no TLS) and the logins `app` and, with jobs, `jobs` as the roles above
  (`Postgres__Logins__app__Username` and `__Password`), never the owner; a Host signing people in, `identity`; and, in an
  app whose Hosts compose Levee's events module (`Levee.Events`, read from their evaluated references), each Host and the
  Tool `drain`, made and granted only as the Tool grants it, as [the drains' role](#the-drains-role) is in production:
  which drains the app declares is read by running its registration, which dev never does, so dev grants none and takes
  none back, and says which roles the Tool's run left granted as drains. A Host declaring a drain its Tool didn't grant
  doesn't start, naming the Tool's step. Once the Tool ran, a kept database is refused where a role still reads the audit as a
  drain other than the one the Hosts name, unless the Tool's `LeveeSchema.Drains` recorded it as a drain the app declares,
  which that takes back itself once no drain names it: read after the Tool, so a database an earlier release granted another
  drain's role is the Tool's first `LeveeSchema.Drains` run to reconcile, never a reset. A Host
  naming a server of its own (its appsettings, user secrets, launch profile or the environment) keeps its database: a
  `Postgres:Host`, or a login's own `Host` or `Port` under `Postgres:Logins`, which the login is reached at over the server's,
  and `--no-database` provisions nothing. A login its appsettings.json names that dev doesn't make (a separate context's) is
  named for the developer to set. Docker missing or not running fails the run with the fix.
- **One database for the Hosts it runs.** A Host is in Development only when every environment value set for it says
  so, so values that disagree provision nothing. A run that would give some Hosts this database while others name a
  server of their own (read for the environment each runs in) is refused: give them the same settings in the
  project directory, where `dotnet watch` reads them (a file linked only into `bin/` isn't), or run `--no-database`
  ([the decision](decisions/dev-refuses-hosts-it-would-split-across-databases.md)). A migration that fails on a role
  that doesn't exist is told which roles dev makes and the settings that name them.
- **Isolation is the app's.** Which rows are a tenant's isn't something Levee can know, so dev never isolates or shares a
  table: the migration that creates it does (`EnableScopeIsolation`, `ShareAcrossScopes`). A table no policy holds is
  listed once dev has migrated, each with `dotnet levee db isolate <table> <scope column>` and `dotnet levee db share
  <table>`, and until it has one the app's role can't reach it.

The password of each role is `levee`, and the database answers only on the machine: it's a development database, never
one to deploy. Anywhere else the owner runs the setup above with roles and secrets of its own, and a Host started without
its settings refuses to start, naming each one missing (`Postgres:Host`, `Postgres:Logins:app:Username`) and pointing at
dev in Development and the `db` commands elsewhere ([startup checks](reference/startup-checks.md#postgres-tls)).

## TLS to Postgres

Outside Development every connection to the database is verified TLS, `SSL Mode=VerifyFull`: the server's certificate
is checked against a CA, and against the host name the process asked for. Each process makes a data source for each
login it connects as, with `LeveeDataSource.Create`, from settings a deployment sets in its environment or secret store:

```sh
Postgres__Host=billing.cluster-abc123.us-east-1.rds.amazonaws.com
Postgres__Database=billing
Postgres__RootCertificate=/etc/ssl/rds/global-bundle.pem   # the CA's path, where the OS's trust store doesn't hold it
Postgres__Logins__app__Username=billing_app                 # each login's own, from the secret store
Postgres__Logins__app__Password=...
Postgres__Logins__jobs__Username=billing_jobs
Postgres__Logins__jobs__Password=...
```

A Host's, where the app composes, are the runtime role's ([You write](#you-write)) and, with jobs, the jobs role's:

<!-- snippet: postgres-registration -->
```csharp
// The runtime role, never the owner: Postgres:Logins:app, on the server Postgres:Host names, over verified TLS outside Development.
services.AddSingleton(_ => LeveeDataSource.Create(configuration, environment, "app"));
services.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
```
<!-- end-snippet -->

A Tool's is the owner's, from its own host:

<!-- snippet: tool-owner -->
```csharp
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is. Its content root is beside its build, where its appsettings files
// are copied, so they're read wherever it runs from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
```
<!-- end-snippet -->

- **What each mode is, in Npgsql 10.** `Prefer`, what a connection string that says nothing gets, encrypts if the server
  offers TLS, falls back to plaintext if it doesn't, and never checks the certificate. `Require` insists on encryption
  and checks nothing either. `VerifyCA` checks the certificate's chain but not its name, so wherever one CA signs many
  servers (RDS's bundle signs every instance in the region) any of them passes for this one. `VerifyFull` checks both,
  and is the only mode Levee accepts outside Development.
- **RDS** signs its instances' certificates with its own CA, which no OS trusts: the global bundle
  (`https://truststore.pki.rds.amazonaws.com/global/global-bundle.pem`) goes in the image, and `Postgres:RootCertificate`
  is its path. A server whose certificate chains to a public CA (Azure Database for PostgreSQL's, Neon's) names no root:
  VerifyFull checks it against the OS's trust store.
- **Development** connects with Prefer, unless `Postgres:SslMode` names another mode; `dotnet levee dev` sets `Disable`,
  since its container speaks no TLS. Only Development: the environment is the host's (`builder.Environment`), never
  read from the process, so a test's host and its data sources agree.
- **What's refused, and where.** A Host's start, outside Development, holds every data source Levee is handed (the app's
  context, a separate context, Oxbow's, each drain's) to VerifyFull with a root certificate that can be read, and
  refuses with one message naming each that isn't, before any of its checks connects. A context whose connection the
  start didn't reach (one chosen per call) is held the same way before its first operation connects. A server
  certificate the root doesn't sign is refused by the start's first connection on the app's context and Oxbow's, naming
  what it was checked against; on a separate context or a drain, by its own first connection. A Tool has no start, so its data
  source is refused as it's made. `LeveeOwner.AcrossScopesAsync` refuses an owner's transaction that isn't verified and
  that `LeveeDataSource` didn't make. A data source from a connection string doesn't build (LEVEE040).
- **What a connection string can't carry** (a root certificate callback, a client certificate, a periodic password
  provider, a type mapping, `EnableDynamicJson`) goes in `o => o.Builder = b => ...`, after the settings. A mode it
  weakens is refused as the settings' would be; a callback that does its own verification (an SSL options callback's
  validation or target host) is the app's to get right, since Levee judges the mode, not the code. The connection Levee writes beside an operation's (a billed send's
  record) is a pool of its own built the same way.
- **Verified elsewhere.** Where something else verifies the server (a proxy beside the process that holds TLS itself,
  Cloud SQL's Auth Proxy), the data source says so, `o => o.VerifiedElsewhere = "<why>"`: the Host starts, and says it
  connects unverified, with the reason, every time it starts. The reason is that data source's alone, never another's
  made with the same settings. A Unix socket's host (`/var/run/postgresql`) has no
  network to verify, and passes.
- **Tests** connect as production does: `LeveePostgres` serves verified TLS from a CA of its own, and
  `LeveePostgres.Settings` are the settings above for each of its logins ([Testing](testing.md)).

**Held:** a data source from a connection string fails the build
([LEVEE040](rules.md#levee040-the-database-is-reached-through-leveedatasource)); a login's settings unset, and outside
Development a data source that isn't VerifyFull with a root it can read, a server the root doesn't sign, or
`VerifiedElsewhere` with no reason, stop a Host as it starts ([startup checks](reference/startup-checks.md#postgres-tls)),
as do two data sources of one login with a ceiling ([A login's connections](#a-logins-connections)); a Tool's is refused
as it's made. **You decide:** each login's names, secrets and ceiling, where the server's CA is
(`Postgres:RootCertificate`), and what verifies the server where TLS doesn't (`VerifiedElsewhere`, with why).

## A login's connections

Npgsql keeps a pool per data source, of up to 100 connections, and Levee makes two for a login (the operations', and the
one it writes beside an operation from), so a process can open more than a database's budget allows, and every replica
more again. `Postgres:Logins:<login>:MaxConnections` holds the process to a number of the login's connections
([the decision](decisions/a-logins-connections-held-to-a-ceiling-per-process.md)):

```sh
Postgres__Logins__app__MaxConnections=12        # the app's operations 11, and one kept beside them
Postgres__Logins__identity__MaxConnections=4    # with third-party clients: the sweep's, a consent's two, one kept beside
```

- **Split between the login's two pools:** one connection is kept for Levee's writes beside an operation (a billed
  send's record, a read's quota count, an OAuth grant's), which an operation holding its own still reaches; the operations' pool has the rest.
  Applied after `o.Builder`, so a pool size the app's callback sets is held to it too. Unset, nothing is changed.
- **The least is 3:** one kept beside, and two for work that holds one connection while it takes another: a Host's
  signal listener holds one for as long as it listens, beside the operations'. Each operation running at once needs its
  own, so a ceiling is sized for what runs at once, plus one.
- **The identity login's least is 4 with third-party clients or guests:** sign-in's work that holds a connection while it
  takes another (a web's refresh in its session's turn, the sweep's run, a consent's turn, a way in removed under its
  account's lock) is admitted before it takes the first, at most one fewer at once than sign-in's pool, so one is always left
  for what each takes next: past that they wait for each other, never all on the pool until Npgsql's timeout. A Host whose
  identity login has a ceiling and pools fewer than three for sign-in with either is refused as it starts. Without them 3
  serves: one at a time is admitted, and webs' refreshes at once take turns. Size it for the refreshes and consents that run
  at once, plus two.
- **Held in a Host's process, across what it holds of the login:** its contexts, a separate context (sign-in's store), Oxbow's,
  each drain's, its signal listener and a data source chosen per call. Two data sources of one login there would each be
  held to the ceiling alone, so the Host's start refuses them, naming each, and an operation, a separate context or
  the listener given a second one is refused before it connects, every watch answered the refusal: make the login's data source once and hand that one to each (two drains on one login:
  `var drain = LeveeDataSource.Create(...)`, then `o.DataSource = _ => drain` for both). A login is its settings' key,
  whatever its case. A connection is the data source's that made it, whatever its settings: one `SetDbConnection` puts in
  a context's place is judged (its TLS, a `VerifiedElsewhere`) as its own source, never its provider's, and held to the
  ceiling where `LeveeDataSource.Create` made that source; one from a connection string or a pool of the app's own is
  judged by its settings alone, outside the ceiling.
- **Refused as it's made:** a value that isn't a whole number from 3; `Pooling=false`, since every connection opened is
  then a new one; an operations' pool the builder holds under two; and a host list in `Postgres:Host`, which Npgsql gives a pool per host. Where the twin built for writes
  beside an operation is turned unpooled by the callback, it's refused as it's first built.
- **A signal listener of its own** (`AddLeveePostgres<TContext>(listen: ...)`, [behind a pooler](deploying.md#behind-a-pooler)):
  a login of its own in the settings (`Postgres:Logins:listen`, the app's role), held to its own ceiling. Made for the
  app's login again, it's a second data source of the login, refused at start as any is. Its pool is two at least: the
  LISTEN holds one for as long as the Host runs, and readiness probes it with another.
- **Outside it:** a drain given `o.ConnectionString`, and a context given a connection string, whose connection beside
  an operation is a clone; a Tool's data sources, which no start holds, and a second Host built in the same process
  (a test's). Postgres's own `max_connections`, and a role's `connection limit`, are the server's across every process.

## Migrations

A migration is EF Core's, written by `dotnet ef` from the context in the Adapters project and run as the owner. The
scaffold sets all of it up: its Adapters project references `Microsoft.EntityFrameworkCore.Design`
(`PrivateAssets="all"`: the tool's, never the app's), its version pinned in `Directory.Packages.props` to the EF Core
Levee is built on, since an unpinned one resolves a release `net10.0` can't run; `dotnet-ef` is pinned at the same
version beside `levee.cli` in the app's tool manifest; and its first migration, `Migrations/00000000000000_Initial`, is
`AddLeveeSchema()` alone, with the snapshot of the scaffold's model `dotnet ef` diffs the next one from. An app
scaffolded before 0.17.1 has none of the three: it pins the tool once,

```sh
dotnet tool install dotnet-ef --version "10.*"   # .config/dotnet-tools.json, restored with dotnet tool restore
```

then adds the factory below, and its first migration calls `AddLeveeSchema()` too.

`dotnet ef` makes the context without starting the Host (whose composition needs the runtime role's connection), from a
design-time factory beside it:

<!-- snippet: postgres-design-time -->
```csharp
// For dotnet ef, and for HoldAggregates, which reads the model it makes: with no database, so nothing connects here.
internal sealed class DesignTimeAppDbContext : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost").Options);
}
```
<!-- end-snippet -->

A provider plugin (pgvector's `UseVector`) is configured wherever the provider is, since EF needs it in each: the
context's registration (`UseNpgsql(source, o => o.UseVector())`, its data source mapping the type too,
`LeveeDataSource.Create(..., o => o.Builder = b => b.UseVector())`), the design-time factory
(`UseNpgsql("Host=localhost", o => o.UseVector())`), and the owner's context that migrates, in the Tool and in a test's
`Migrate`. Nothing of Levee's: `HoldAggregates` builds the model from the design-time factory in the context's assembly,
calling it with no arguments. The image carries the extension: `<LeveeDevPostgresImage>` for dev
([in development](#in-development)), and `LeveePostgresOptions.Image` for a test.

Then each change to the model is a migration, with the policy of each table it adds written into it
(`EnableScopeIsolation`, as [above](#you-write)):

```sh
dotnet ef migrations add Notes --project src/Acme.Billing.Adapters --startup-project src/Acme.Billing.Adapters
```

It's applied as the owner, never the runtime role, which can't create what it only uses: the app's Tool project
(`dotnet levee new --tool`, `Postgres__Logins__owner__Username=... dotnet run --project src/Acme.Billing.Tool`, with the
server's settings and the owner's password, which runs `MigrateAsync`, then makes the Hosts' roles and grants them as
[the Tool, whole](#the-tool-whole) does; in development, `dotnet levee dev` or
`dotnet levee dev tool`, [in development](#in-development)), or `dotnet ef database update --connection "<the owner's>"` by hand, then the runtime role's grants
again (`dotnet levee db grants`) for the tables it added. `Levee.Testing` applies them the same way for a test.

## A module's tables

A module of the app's own (billing, onboarding, a tenant's settings, as four projects of its own composed by the app)
keeps its records in the app's database and the app's one context: its writes are the operation's transaction, held by
row-level security and audited as the app's are. It declares its part of the model in its Adapters, a method marked
`[ModuleModel]`, each table's isolation on its mapping (`HasScopeIsolation`, the property its scope is in, a string or a
Guid):

<!-- snippet: module-model -->
```csharp
internal static class OnboardingModel
{
    [ModuleModel]
    internal static void Map(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Checklist>(e =>
        {
            e.ToTable("onboarding_checklists");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever(); // the id the module assigns: a row keeping a sealed credential refuses a key the store generates
            e.HasScopeIsolation(c => c.Tenant); // installed by the app's migration, held to at the Host's start
        });
}
```
<!-- end-snippet -->

Its repositories take `DbContext`: the module can't name the app's context, and `AddLeveePostgres<AppDbContext>()`
registers `DbContext` as the operation's own instance of it, nothing besides.

<!-- snippet: module-repository -->
```csharp
// The app's context, which the module can't name: DbContext is the operation's own instance of it.
internal sealed class EfChecklists(DbContext db) : IChecklists
{
    public void Add(Checklist checklist) => db.Set<Checklist>().Add(checklist);

    public Task<Checklist?> FindAsync(Guid id, CancellationToken ct) => db.Set<Checklist>().SingleOrDefaultAsync(c => c.Id == id, ct);
}
```
<!-- end-snippet -->

The app's context maps it. The Adapters project that declares the context references the module's Adapters (LEVEE002
admits that reference, and holds the app's code to naming nothing of them), and its `OnModelCreating` calls
`modelBuilder.MapModules()`, generated there, which applies every module the project references ([the context
above](#you-write)). So every model of the context has the module: the Host's, the Tool's owner context, `dotnet ef`'s as
it writes a migration, and `HoldAggregates<AppDbContext>()`'s, built by the same design-time factory. Then a migration is
written as any is, `dotnet ef migrations add Onboarding` (with `--context AppDbContext` where the project has a library's
store beside it), and the module's tables are in it; their isolation and holds are two lines in its `Up` (an app scaffolded
before 0.17.1 sets `dotnet ef` up first, as [Migrations](#migrations) says):

<!-- snippet: module-migration -->
```csharp
migrationBuilder.EnableDeclaredIsolation(TargetModel); // each table's isolation, as its mapping declared it when this was written
migrationBuilder.HoldAggregates<AppDbContext>(); // the module's aggregate held, as the app's are
```
<!-- end-snippet -->

`EnableDeclaredIsolation(TargetModel)` reads the model `dotnet ef` wrote beside the migration (its Designer), so a
migration replayed later installs what was declared when it was written: on each table declaring its scope, the scope's
policy on that column, in place of any isolation of Levee's it had (a policy of the app's own beside it fails the
migration), and cached reads move on. Its key is compared exactly, as every isolation's is: a string column whole,
whatever its length, and a Guid's as its own text, so its scope's key is the Guid as `ToString()` spells it. A migration
written by hand has no Designer, and is told to name each table instead (`EnableScopeIsolation`). The Host's start holds each declaring table to exactly that policy, on that
column; a child table of a declaring root declares its scope too, so its policy is its root's.

**Held:** the module's model declared in its Adapters, internal to them
([LEVEE185](rules.md#levee185-a-modules-model-is-its-adapters-to-declare)), mapped by the app's context and by the unit
of work the app composes ([LEVEE186](rules.md#levee186-a-modules-model-is-mapped-by-the-apps-context)), its Adapters
named by nothing of the app's ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); a declaring table not
under exactly the policy it declares, or a context that isn't scoped, stops the Host
([startup checks](reference/startup-checks.md#postgres)); a scope property that isn't a string or a Guid, and
`EnableDeclaredIsolation` in a migration with no Designer, are thrown
([run-time checks](reference/run-time-checks.md#postgres)). **You decide:** the module's tables and their names, each
one's scope property, and its repositories.

## The runtime role

The app connects as a role that is no superuser, owns nothing and doesn't bypass row-level security, granted only what
`LeveeSchema.Grants(role)` prints. `LeveeSchema.Roles(app, jobs)` (`dotnet levee db roles`) makes each such role where
it isn't, a login with no password, and holds one that is to what the grants accept (no superuser, `bypassrls`,
`createrole`, `createdb` or `replication`), refusing the owner itself; it also revokes what every role gets by default,
as the tested setup does: `create` and `usage` on schema `public` and `temporary` on the database, each as the role that granted it
([a master that isn't the owner](#a-master-that-isnt-the-owner)), so a login Levee's grants don't name can't use `public`
through PUBLIC. Run it before the grants, each deploy: dev and `Levee.Testing` run the
same definition, so a database the app's tests passed against and production's are made one way. Each role's
password, or the hosting's own way in (an IAM token, a managed identity), is the Tool's to set from its secrets: Levee
never holds one. Revoking PUBLIC's `connect` on the database, or a role's `search_path`, is the app's own hardening
beyond Levee's, after it.

The grants are an allow-list:

- **Exactly the tables row-level security holds**, each with a policy of this installation's (`Isolation`, `Shared` or `PlatformOnly`),
  in whatever schema they are. A table without one isn't granted: raw SQL that names it is denied by Postgres.
  `Grants` resets the role to that list and records the role, so a table a later migration isolates is granted as its
  policy is made. The reset revokes what was granted the role itself before, on any kind of object, in any schema:
  tables, columns, sequences, functions, schemas, the database, large objects, types, and the defaults that would grant
  it more. `connect` on the database stays, granted the role or PUBLIC, as do PUBLIC's other defaults that reach nothing
  of the app's: `temporary` on the database and `usage` on `public` (both of which `Roles` revokes), `execute` on an
  ordinary function, `usage` on a type or language. It fails, naming them, on what no revoke takes back: what the role owns, a grant another role made, a
  role it belongs to (a group, or a predefined one such as `pg_read_all_data`), `superuser`, `bypassrls`, `createrole`,
  `createdb` or `replication`, and what PUBLIC holds beyond the list (a table, sequence or large object, `create` in a
  schema or the database, a `security definer` function in a schema the role can use). It refuses, before it changes
  anything, a schema from 0.15.0 on that 0.18.0's upgrade didn't reach (`levee_policies_read_once()` missing), as a
  Host's start would, its Fix in the error's message, so the deploy that would roll a Host onto it stops at the Tool
  ([startup checks](reference/startup-checks.md)); the scaffold's Tool says that message as its one line and exits 1.
- **`levee_scope()` and `levee_platform()`**, which the policies call: PUBLIC's default execute on them is revoked, and
  the schema and its upgrade, and the grants, refuse while PUBLIC can still run either (another role's grant to it). A login of the database's other than Levee's, granted an isolated table (a
  reporting or CDC reader), is refused its rows, whatever scope it sets
  ([the decision](decisions/a-login-not-levees-reads-no-isolated-row.md)); a shared table's it reads. A role that owns a
  writer of Levee's apart from their owner is granted them too, before the upgrade or the grants run.
- **The audit:** `select`, and adding a record only through `levee_audit_write`, which runs with the owner's rights and
  stamps the transaction's own time. No `insert`, `update` or `delete` of its own, so the role can't change, remove or
  backdate a record.
- **Idempotency keys:** nothing of `levee_idempotency` itself, only `levee_idempotency_claim`,
  `levee_idempotency_complete` and `levee_idempotency_sweep_processes`, which read the transaction's own scope; the subject
  is the dispatcher's. A key is claimed, and its result replayed, only where and for whom it was sent.
  Levee's periodic job (`levee_process_keys`, every ten minutes, wherever a process works a queue) removes the expired
  ones, every scope's, once the owner has upgraded the schema, and a kept table's rows past their period
  ([Rows when a partition ends](#rows-when-a-partition-ends)); an app whose processes work no queue runs
  `LeveeSchema.SweepExpiredKeys()` as the owner, on a schedule of its own. A kept answer holds what was answered,
  `[Personal]` values included, until then ([held](decisions/a-keyed-answer-kept-as-answered.md)). A process's step's key
  has no lifetime: the same job removes it once its job's row is gone, reading the job table as the owner of Levee's
  functions, only one the owner named (`levee_process_job_table`, which the role can't write), and never where row-level
  security would hide a job from that owner.
- **Billed vendor sends:** `select` on `levee_billed_send`, held to the scope (an unscoped operation reads its own, kept
  apart from the platform's), and adding to it only through `levee_billed_send_begin` (stamped with the transaction's time) and
  `levee_billed_send_end` (an outcome set once, never changed), each held to the transaction's own scope
  ([Vendor calls](providers.md#a-send-the-vendor-bills-for)). Its policies are its own, not an app table's, so `Grants`
  grants its read by name; a Host with a billed action doesn't start while the role can't read it, or may write it.
- **Metered usage:** `select` on `levee_usage`, held to the scope as the billed sends are and to the holder as the audit
  is, and adding to it only through `levee_usage_record` (stamped with the transaction's time, held to its own scope, a
  report written again under its id only as itself) ([Vendor calls](providers.md#usage-an-adapter-meters)). Granted by
  `Grants` alone, after the holder's reads are on it, never by the upgrade; a Host declaring a recorded meter doesn't start
  while the role can't read it or run its writer, or may write it.
- **Kept reads' generations:** nothing of `levee_read_generation` itself, only `levee_read_generations()`, which answers
  its own transaction's partition's and the shared one, and the parent it reads as; the audit's trigger counts each
  write as it commits ([Caching](caching.md#when-its-dropped)).
- **Memberships:** nothing of `levee_membership` itself, only `levee_membership_pin()`, which the unit of work pins a
  member's transaction to its own row with, and `levee_membership_list()`, `levee_membership_mine()`,
  `levee_membership_grant(subject, role, top)` and `levee_membership_revoke(subject, top)`, each held to the transaction's
  own partition, or its own subject, and a write ([Security](security.md#a-subject-in-many-scopes)). `levee_scope()` answers
  no scope at all in a member's transaction its membership didn't pin, so every policy holds a member out of a partition
  it doesn't belong to. A parent's members likewise, only through `levee_parent_membership_pin(parent)` and
  `levee_membership_pin_inherited()`, which pin a member's transaction to its membership of the parent, or of the partition
  and its parent's, and the `levee_parent_membership_*` and `levee_parent_invitation_*` functions held to that pin.
- **Parents:** nothing of the mapping (`levee_scope_parent`) or of the table naming its source, only `levee_parent()`,
  which the parent policies read, `levee_scope_parent_pin()`, which the unit of work pins the transaction's own parent
  with, and two the Host's start asks of them; none takes a partition, so the role learns no parent but its own. For a
  caller held to a parent, `levee_scope_parent_hold(parent)`, which answers whether its own partition's parent is that
  one and pins it, and `levee_scope_parent_pin_level(parent)`, which pins a read-only transaction with no partition to it;
  nothing of the claims (`levee_partition_claim`), only `levee_partition_claim(kind, key)`, from a write the hold pinned,
  and `levee_partition_route(key)`, from a read at the parent's level.

Levee's grants run first, then the app's own (a table with a policy of the app's; a view), since `Grants` revokes what
came before. With jobs, the runtime role may only enqueue on Oxbow's queue: insert one of Levee's jobs, naming the caller
its unit of work runs as, and see only what its own transaction inserted; the jobs role works the queue and reaches
nothing else ([Jobs](jobs.md#the-jobs-role)). A grant of the app's own is the app's to answer for, so the Host's
start checks what the role can reach: everything the context maps, however it's mapped, and everything in any schema the role may use
that it may read or write, since schema-qualified SQL reaches past the search path. Each is judged by what it is in the
database, every view by what it reads, down to the tables:

- a table has forced row-level security and a policy;
- a view is `security_invoker`, or owned by a role that is neither a superuser nor bypasses row-level security, since a
  view reads with its owner's rights;
- a materialized view or a foreign table is refused: row-level security holds neither.

Oxbow's tables are Oxbow's once the app registers `AddLeveeOxbow(jobs)`, and the runtime role is held there to
enqueuing: holding more (any privilege on another of Oxbow's tables, a delete, an update of a column but `kind`, the
worker's policy) fails the Host's start with the grants as the fix. Installed without it, they're refused, and the
fix is to register Oxbow or drop its tables, never to isolate or share its queue.

The Host's start connects as the app's role, through the context's own connection, and runs the check before any hosted
service starts: a database that doesn't hold, or that start can't reach, fails the start with the fix, so the Host never
serves a request or works a queue against it. Levee doesn't wait or retry: a database that isn't up yet fails the
start, and the orchestrator's restart policy retries it with its backoff (Kubernetes' `restartPolicy: Always`, or
`OnFailure` for a Job; Compose's `restart: on-failure`), so a rollout never completes on a Host that didn't start. The
database is migrated before the Host starts (a test's fixture migrates, then starts it); a Tool, the owner's work, checks
nothing at its start. A database start didn't reach (a connection the context chooses per call, a server restarted
since) and a Host built but never started are checked by their first operation, which fails with the same fix, answered
`internal`, until the database holds. The check runs once per Host for each server (its address, port and start time),
database, role and search path, each its own, never joined into one name: a policy dropped, or a grant added, after it
ran isn't seen until the process restarts.

## The drains' role

Product events ([events.md](events.md)) are read from the audit by drains, which read every scope's records: what the
runtime role, held to one scope at a time, must never do. So a drain connects as a role of its own, made by the owner and
granted, after Levee's grants.

The role's name is the app's, the login its drains connect as (`d.Login = "drain"`, `Postgres:Logins:drain`), so making and
granting it is the Tool's, as sign-in's store's role is: made with the app's roles (`LeveeSchema.Roles(app, jobs, ..., drain)`),
granted after Levee's grants in the same transaction by `LeveeSchema.Drains(roles)`, the roles of the drains the app declares
(`LeveeOwnerPlan.Of(registered).DrainLogins`), which takes back from a role granted as a drain's before what that granted
once no drain names it ([the Tool, whole](#the-tool-whole)). A drain kept on a connection string or a data source of its
own is granted by hand, one role at a time:

```sh
dotnet levee db drain levee_drain    # LeveeSchema.DrainGrants("levee_drain")
``` A
module's install can't do it for the app: it can't name the role. A Host composing a drain asks, as the drain's role, for
what this grants it, and doesn't start without it, naming the step; a pipeline test's database makes and grants it with the
modules ([Testing](testing.md#what-the-database-holds)).

It reads `levee_audit` and `levee_audit_aggregate`, every scope's, through a policy of its own (`levee_drain_<role>`, for
select, to that role alone), and holds what each module of Levee's own installed here declares for a drain, as it
recorded it at its install (`levee_module_table`, `levee_module_function`). The events module's: its place in
`levee_event_cursor` (select, insert, update), what it rejected for good in `levee_event_rejected` (select, insert), and
what the owner asked of those again taken and settled through `levee_event_replay_take` and `levee_event_replay_settle`,
run as the owner, never reaching the owner's requests (`levee_event_replay`) itself
([Replaying what a drain rejected](events.md#replaying-what-a-drain-rejected)). `DrainGrants` resets the role to exactly
these, and the allow-list it then holds the role to, through any grant, is read from the same records: an update of a
rejection reached through PUBLIC, even a column's, refuses it. As `Grants` resets the runtime role, it refuses
by name what no revoke takes back. So a reused role is granted it as a fresh one is, and reaches nothing else: none of
the app's tables, no write to the audit. The grant refuses the runtime role and the jobs role. The runtime role's
allow-list is untouched: the drain's policy names only the drain's role, and the drains' tables are granted to it alone.

Each record written from alpha.5's upgrade carries the transaction that wrote it (`txid xid8 default
pg_current_xact_id()`, from the writer's own transaction). A drain reads in passes, in `(txid, id)` order, each up to a
snapshot it takes as it opens: what that snapshot holds committed and the last pass's didn't. A transaction running then,
one that took a lower id, is read by the next pass once it's committed, never skipped, and holds no drain back
([the cursor](events.md#the-cursor)). 0.11.0's upgrade adds the pass's columns to `levee_event_cursor`, and a trigger that
refuses a worker from before 0.11.0 the cursor's update while a pass is open; the drain's existing grant covers them.

From 0.17.0 the drains' tables are the events module's, kept as core made them, rows and all: the owner's deploy installs
the module over them (`LeveeSchema.Modules`) before the grants, and a drain left in the middle of a pass carries on where it
was. Until the module is installed, `DrainGrants` refuses a role that reaches them, before it changes anything, so a drain
still working keeps its cursor; a role that never reached them is granted as usual.

alpha.5's upgrade adds the audit's stamps (`result`, `subject_kind`, `entry`, `credential`, `trace_id`, `app_version`,
`events`, `http`), `txid`, and the drains' tables. `txid` is a column's definition alone, its default set after: no record
from before is rewritten, and those keep none ([events.md](events.md#where-a-drain-starts)).

alpha.6's upgrade adds `ui` (`jsonb`), the page and element a web says a write came from, by its definition alone: every
record from before keeps it null. Until it's run, alpha.6 audits through the writer the installation has, which keeps no
`ui`, and a drain reads every record's as null.

## Per operation

`AddLeveePostgres<TContext>()` makes each operation's unit of work the scoped context and one transaction on it:

1. `begin`; for an operation that declares only reads, at repeatable read and `set transaction read only`, so every
   statement it makes reads the one snapshot its first took: a root and its rows read in two statements agree, whatever
   commits between ([its decision](decisions/a-read-on-one-snapshot.md)). Read only, it takes no row lock, so it's never
   refused as a serialization failure. A write runs at read committed, holding what it checked until it commits, and so
   does a read filling a cache kept across scopes, which proves a sealed table's policy after locking the table; a
   member's or a parent's read the fill sends keeps its snapshot, its proof counting only under a lock a read it was sent
   under (the fill, or one between) held on that database since before it began.
2. `levee.scope` (the operation's scope key) and `levee.platform` (`on` for a platform operation), local to the
   transaction; then, for a member (`IMemberPrincipal`), its membership of the partition pinned (or refused
   `scope.member`); then, where parents are declared, the partition's parent pinned (for a caller held to a parent, held
   to its own, or refused `scope.parent`), or a parent-level read's parent. A call sent from inside another's handler
   or check waits on a lock at most 5s, or the session's own `lock_timeout` where that's shorter
   ([its decision](decisions/a-fill-and-a-migration-never-wait-on-each-other.md)): its sender holds what it locked while
   it waits on this call in-process, where Postgres sees no deadlock, so a migration's exclusive lock queued behind the
   sender, and this call's queued behind the migration, would wait as long as the sender, which is forever. Past it,
   the call is `store.contention`, transient; its sender's handler is answered that, and returning it ends the sender's
   transaction, so the migration takes its lock and a retry reads past it (sent again inside the same sender, it
   queues again). Postgres times each lock asked for, so each
   wait is bounded, not the call. A call nothing sent waits as its session does, and the quota count keeps its own 5s.
3. The admissions (`IAdmission`), each in the transaction, in registration order; one that refuses ends the operation.
4. With an idempotency key, for a write: the key claimed, or what its first request committed answered without running
   the handler again; an equal request in flight is waited for, so equal requests at once make one write. After the
   admissions, so a refused caller learns nothing of what a key did.
5. The handler. `IFlush` sends pending writes inside the transaction, so a later query sees them; each flush and the
   last save write every changed aggregate held to the version it was read at
   ([what a save does](aggregates.md#what-a-save-does)). A save of the context's own (`SaveChanges`, refused by
   LEVEE004), or a flush that failed, however caught, fails the operation: every later flush, and the commit, throws the
   same failure.
6. For a write, the audit record, through `levee_audit_write`, after the last save: who, which operation, its input
   (`[Secret]` and `[Personal]` values replaced, [Security](security.md#redaction)), and every aggregate its saves wrote,
   by table and key, with each child row's change. The caller's cancellation is heard up to here, rolling all back.
7. `commit`, never cancelled by the caller once sent, or a rollback on a failure before it. The commit is the
   connection's own, not EF's, so whether it committed is the store's answer alone; when that's lost (the connection
   drops mid-COMMIT), the caller gets `store.unavailable`, transient, and a retry under the same idempotency key answers
   what committed instead of writing again. Postgres answers COMMIT in a transaction it aborted (a statement failed and
   the handler caught it) with ROLLBACK and no error, so the commit asks first: nothing committed, the caller answered
   `internal`, the handler's bug. A statement that may fail and be recovered from runs inside a savepoint. What follows a
   commit is a job the operation enqueues, committed with it.

Postgres's refusals come back as Levee's errors:

| Postgres says | The caller gets |
|---|---|
| A write in a read-only transaction | `effects.undeclared` |
| A row inserted or moved outside the scope | `scope.violation` |
| An update or delete EF tracked finds no row (changed first, or out of scope) | `store.stale` |
| A unique key taken | `conflict` |
| Any other constraint or trigger | `store.constraint` |
| A value its column's type refuses | `store.invalid_value` |
| Serialization failure, deadlock, a lock waited on past its bound, unreachable database | `Unavailable`, transient: a job retries it |

A set-based `ExecuteUpdate` or `ExecuteDelete` runs as called, past the change tracker, answering how many rows it
changed (checked by a handler that needs one); it's rolled back and audited with the operation, but the record doesn't
name what it changed. Each aggregate's tables carry Levee's triggers (`migrationBuilder.HoldAggregates<AppDbContext>()`,
from the context's model, refused at start where missing): in a versioned operation a write of its root's row, however
made, is held to the version its caller saw, and a write of any other aggregate is refused; a raw write of a child row
moves its root's version, and a set-based one is refused as it's compiled ([bypasses](aggregates.md#bypasses)). The
settings those triggers read (`levee.aggregate`, `levee.expected`, `levee.saving`), like the scope's, are local to the
transaction: a guard against a mistake, not a boundary, since the app's own SQL could set them.

### History

Who changed a root, and when, is the audit every write records, read by `IAggregateHistory.OfAsync(id, ct)` in a handler,
with no history table of the app's:

<!-- snippet: aggregate-history -->
```csharp
internal sealed class TeamHistoryHandler(IAggregateHistory history) : IOperationHandler<TeamHistory, IReadOnlyList<TeamChange>>
{
    public async Task<Result<IReadOnlyList<TeamChange>>> HandleAsync(TeamHistory operation, OperationContext context, CancellationToken ct)
    {
        // The audit every write records, read in this operation's transaction: another tenant's team has no history here.
        var changes = await history.OfAsync(new TeamId(operation.Team), ct);
        return Result<IReadOnlyList<TeamChange>>.Success([.. changes.Select(c => new TeamChange(c.At, c.Subject, c.Operation))]);
    }
}
```
<!-- end-snippet -->

It's read in the operation's own transaction, so row-level security holds it to the operation's scope
([history](aggregates.md#history) has what each child's change keeps). It's kept for a root keyed by one `uuid`,
`smallint`, `integer` or `bigint` column, copied into the append-only audit (so a surrogate, never a person's data),
under the stored schema and table: a migration renaming a root's table leaves its history under the old name.

**Held:** a Domain type taking it fails the build
([LEVEE012](rules.md#levee012-the-core-and-a-web-do-no-io-of-their-own)); a read by an id that keys no root, or several,
or a root whose key the audit doesn't name, is thrown ([run-time checks](reference/run-time-checks.md#aggregates)); the
runtime role adds a record only through `levee_audit_write`, and changes, removes or backdates none
([the runtime role](#the-runtime-role)). **You decide:** which roots' history the app answers, and who may read it.

## Outside an operation

The app's context refuses every command that isn't in a transaction the unit of work began: a seeder, a context a Host
resolved, a hosted loop, `SaveChanges` in EF's own transaction. None of those is authorized, scoped or audited, so none
runs. EF's connection probe (`SELECT 1`, from `CanConnect` and a health check on the context) is let through: it reads
and changes nothing. A Tool's owner work (migrations, the role bootstrap) runs inside `LeveeOwner.Run()`, which the
build allows only in a Tool (LEVEE018).

Row-level security binds the owner too: Levee forces it on every table it isolates or shares, so a table's owner is held
to the scope its transaction sets, which is none. A Tool's bootstrap write (the first operator, seeded before any exists
to add one through the platform) holds its own transaction across scopes first, `LeveeOwner.AcrossScopesAsync`, a
Tool's alone (LEVEE018), never a `set local levee.platform` of the app's own; it ends with the transaction, and refuses
a transaction of any role but the owner of Levee's schema. The first is held to be the first, into an empty table:

<!-- snippet: tool-first-operator -->
```csharp
// The first operator, before any exists to add one through the platform: the owner's own write, in its own transaction.
// Row-level security binds the owner too (Levee forces it), and only the platform writes the operators every scope
// reads, so the transaction is held across scopes first. Only into an empty table, two runs at once taking turns:
// every later operator is added through an operation, by an operator.
if (args is ["first-operator", var subject])
{
    await using var seed = await connection.BeginTransactionAsync(ct);
    await LeveeOwner.AcrossScopesAsync(seed, ct);
    await using (var turn = new NpgsqlCommand($"lock table {AppDbContext.OperatorsTable} in share row exclusive mode", connection, seed))
    {
        await turn.ExecuteNonQueryAsync(ct);
    }
    await using var insert = new NpgsqlCommand($"""
        insert into {AppDbContext.OperatorsTable} ("Id", "Subject", "AddedAt")
          select gen_random_uuid(), $1, now() where not exists (select 1 from {AppDbContext.OperatorsTable})
        """, connection, seed) { Parameters = { new() { Value = subject } } };
    await insert.ExecuteNonQueryAsync(ct);
    await seed.CommitAsync(ct);
}
```
<!-- end-snippet -->

What the seeded row grants is the app's to say: the docs' Host takes an operator's credential for what they are, and an
admission (in Application, registered in Composition) for whether the platform still keeps them:

<!-- snippet: operator-admission -->
```csharp
// An operator's credential says what they are; the operators table, which the Tool seeds first and operations add to
// after, says whether they still are. Checked in the operation's transaction, before its handler runs, and once per
// listing: an operator it would refuse every call is shown none of them.
[Refuses("access.not_an_operator")]
internal sealed class OperatorAdmission(IOperatorAccounts operators) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        await RefusedAsync(context.Principal, ct)
            ? Error.Forbidden("access.not_an_operator", "This operator isn't one of the platform's.")
            : null;

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context,
        CancellationToken ct) =>
        await RefusedAsync(context.Principal, ct) ? [] : operations;

    private async Task<bool> RefusedAsync(Principal principal, CancellationToken ct) =>
        principal.Kind == SubjectKind.Operator && !await operators.HoldsAsync(principal.Subject, ct);
}
```
<!-- end-snippet -->

The guard is on the context `AddLeveePostgres` names, reached through its `DbContextOptions<TContext>`, so the host's
start refuses what would run without it: another context registered beside it, by its options, as itself or behind an
interface; the context registered twice; one configured in `OnConfiguring`; one on a provider of EF's services the app
built (`UseInternalServiceProvider`); an interceptor of EF's transactions, which would never see a commit; a save
interceptor registered after Levee's; and a retrying execution strategy (`EnableRetryOnFailure`), which can't run a
transaction its caller began. A transient failure answers `Unavailable` instead, which a client may repeat and a job
retries.

### A library's own store

One other kind of context runs: a separate bounded context's, for a library's own store that isn't the product's data,
used by the library outside every operation. Sign-in's are two, Levee.Identity's own ([Sign-in](sign-in.md)); a library
of the app's own is held the same way. It's marked with the library it serves and maps that library's entities alone, so two libraries are two
contexts ([Sign-in](sign-in.md#whats-composed) has sign-in's):

<!-- snippet: separate-context -->
```csharp
[SeparateContext("OpenIddict")]
public sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.HasDefaultSchema("identity").UseOpenIddict();
}
```
<!-- end-snippet -->

Each is registered one way, connecting as a role of its own, its data source registered once:

<!-- snippet: separate-context-registration -->
```csharp
public static IServiceCollection AddIdentityStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
    services
        .AddKeyedSingleton("identity", (_, _) => LeveeDataSource.Create(configuration, environment, "identity")) // a role of its own
        .AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")))
        .AddLeveeSeparateContext<UsersDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")));
```
<!-- end-snippet -->

The database keeps the two apart, as the owner provisions it: the store's role is granted only its library's schema,
and the app's role isn't granted that schema. Levee doesn't inspect the store's grants: the host's start refuses it
registered any other way (keyed, behind an interface, through a factory), connecting under the app's role's user name,
or mapping an entity of the app's. The build
refuses the app's own code holding it (LEVEE018), so only the library's registration names it; what the app needs of
identity comes through an operation or a port.

**Held:** the app's code holding the store fails the build
([LEVEE018](rules.md#levee018-data-is-reached-only-through-the-operations-unit-of-work)); a context not marked, one
registered otherwise or twice, one mapping an entity that isn't its library's, and one connecting as the app's role stop
the Host ([startup checks](reference/startup-checks.md#postgres)). Nothing of Levee's checks the store role's grants:
the owner's do. **You decide:** the library it serves, its schema, and the store's role, granted that schema alone.

## A feed

"Everything since I last asked" (a client's sync, an export, a partner's poll) is a feed: a table read in pages past a
cursor. `where id > last` or `where created_at > last` skips rows: a transaction that took a lower id or an earlier time,
then waited on a lock or a vendor, commits after a later one, and a reader has already passed it. A feed reads by the
transaction that inserted each row, then its key, and only below the oldest transaction still running, so a row that
commits late is read once it has, never skipped. No order of commit is promised. The bound is cluster-wide: a transaction
held open (a handler waiting on a vendor) holds every feed's next page back until it ends, which a drain's passes
([the cursor](events.md#the-cursor)) don't.

The entity is a feed in the model (`e.HasFeed()`, after its key, as [above](#you-write)), and EF's migration for it
holds it:

<!-- snippet: feed-migration -->
```csharp
migrationBuilder.AddColumn<ulong>(
    name: "levee_txid",
    table: "notes",
    type: "xid8",
    nullable: false,
    defaultValueSql: "pg_current_xact_id()");

migrationBuilder.CreateIndex(
    name: "IX_notes_levee_txid_Id",
    table: "notes",
    columns: new[] { "levee_txid", "Id" });

migrationBuilder.EnableFeed("notes", "Id"); // each insert's transaction its own, and kept with the key
```
<!-- end-snippet -->

Where `notes` is an aggregate's table, the migration that adds it ends as any such migration does, with
`migrationBuilder.HoldAggregates<AppDbContext>()` (after `UpgradeLeveeSchema()` on an installation from an earlier
release): a Host refuses to start while an aggregate's tables aren't held. The rows already there get the migration's
transaction. `EnableFeed` adds two triggers: each insert's `levee_txid` is set to
its own transaction, whatever the insert says, and an update of `levee_txid` or the key is refused, so no row is ever
placed behind a cursor already handed out. The key is one column of a uuid, an integer or text, or a typed id converted
to one.

A read is the entity's set, with its filters, paged by `AfterAsync`, behind a port:

<!-- snippet: feed-read -->
```csharp
internal sealed class EfNoteFeed(AppDbContext db) : INoteFeed
{
    // The set and its filters, paged, then mapped. Row-level security holds it to the tenant's notes.
    public async Task<FeedPage<NoteView>> AfterAsync(FeedCursor after, int take, CancellationToken ct)
    {
        var page = await db.Notes.AfterAsync(after, take, ct);
        return new FeedPage<NoteView>([.. page.Rows.Select(n => new NoteView(n.Id, n.Text, n.CreatedAt))], page.Next, page.Pending);
    }

    // Past every note committed in this read's snapshot, none of them read.
    public Task<FeedCursor> NowAsync(CancellationToken ct) => db.Notes.NowAsync(ct);
}
```
<!-- end-snippet -->

The cursor is a contract value, opaque text on the wire: the client keeps `Next` and sends it back. `Pending` says rows
the query keeps are committed past the page but held back behind an older transaction still running, so a reader at the
end asks again soon rather than on a fixed interval ([its decision](decisions/a-feeds-page-says-rows-are-still-to-come.md)).
It's read in the page's own statement, so of one snapshot with it; a row a running transaction writes is unseen until it
commits, so false says only that nothing committed is waiting. A `[Cached]` read whose page says rows are held back keeps
nothing, nor does any read it's part of ([Caching](caching.md#when-its-dropped)): what's held back shows once the older
transaction ends, and one that rolls back moves no generation.

<!-- snippet: feed-contract -->
```csharp
// A sync: the client keeps Next and sends it back as After, FeedCursor.Start ("") the first time.
[Operation("notes.since", "member", Summary = "The tenant's notes past a cursor, a page at a time.")]
public sealed record NotesSince(string Tenant, FeedCursor After) : IOperation<NotesPage>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Pending: rows are committed past Next but held back behind an older transaction still running, so ask again soon.
public sealed record NotesPage(IReadOnlyList<NoteView> Notes, FeedCursor Next, bool Pending);
```
<!-- end-snippet -->

A reader that wants only what comes next (a live view opening on a long feed) starts at `NowAsync`, rather than paging
every row before it ([its decision](decisions/a-feed-read-from-now.md)):

<!-- snippet: feed-now-contract -->
```csharp
// A live view that wants only what comes next: it starts at the cursor this answers, past every note committed now.
[Operation("notes.now", "member", Summary = "The cursor past the tenant's notes committed now.")]
public sealed record NotesNow(string Tenant) : IOperation<FeedCursor>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

`db.Notes.NowAsync(ct)` is the cursor after exactly what's committed in the reader's snapshot, the operation's own in a
read: a page past it hands every row committed after, a transaction running then included however long it runs, and none
committed before. It carries that snapshot's end and the transactions running below it until the reader has passed them,
each written as its distance from the next, so a cursor made while a dozen writes are in flight is a few dozen
characters longer, under 3 KB with 100 mid-write however far apart, and longer again on a server running more at once.

Both are new on the wire. A page contract's positional `bool Pending` is required, so the Hosts that answer pages go out
before the clients built against it; and a cursor at now has no key, or carries its snapshot, which 0.12.2's parser
refuses, so `NowAsync` answers a client only once every Host and typed client that parses the feed's cursors runs 0.13.0.

What's covered: every row present when a page is read is handed out once, past the cursor, in `(levee_txid, key)` order.
A deleted row isn't. A filter is the app's, and covers a row that matches it from its insert through every page read
after: one that comes to match later (a status that changes) can already be behind the cursor, and isn't read again. A
row that moves through states is a feed of its own changes (a row inserted per change), not a filter on its state.
`AfterAsync` refuses a query that isn't the entity's set with only `Where` on it (`AsNoTracking` and `TagWith` aside):
a join or `SelectMany` can repeat a row, a projection loses its key, and an order or a `Take` is the feed's.

**Held:** a feed's table without its triggers stops the Host ([Feed unheld](reference/startup-checks.md#feed-unheld)); a
page of an entity that isn't a feed, of a query that isn't its set filtered, or past another feed's cursor, an entity not
keyed by one column, and a cursor at now asked of a standby are thrown
([run-time checks](reference/run-time-checks.md#postgres)); Postgres sets each insert's transaction and refuses a change
to it or the key. Nothing refuses `where id > last` on a table that isn't a feed. **You decide:** which tables are feeds,
each read's filter and page size, and when a reader that's told `Pending` asks again.

## What holds it

- **The build:** only the dispatcher saves and commits, and SQL of the app's own is the context's (LEVEE004); nothing
  locates the context (LEVEE005); no connection, data source, context factory or `new` context of the app's own outside a
  Tool, and no separate context held (LEVEE018); no data source from a connection string, only `LeveeDataSource.Create`
  (LEVEE040); a module's model declared in its Adapters, internal to them (LEVEE185), mapped by the app's context and by
  the unit of work the app composes (LEVEE186), its Adapters named by nothing of the app's (LEVEE002); an isolation's
  schema given by name, never in the place a column's type had (LEVEE189). [The rules](rules.md) have each one's why and
  shape.
- **The Host's start:** outside Development, every data source over verified TLS ([TLS to Postgres](#tls-to-postgres));
  one data source of each login with a ceiling ([A login's connections](#a-logins-connections)); the contexts registered
  and how each is configured, and the role and every table and view it reaches
  ([startup checks](reference/startup-checks.md#postgres)), a feed's triggers among them, every isolation of Levee's
  comparing its key exactly (one from before 0.15.0, or a schema not upgraded, refused until the owner upgrades:
  [Keys inexact](reference/startup-checks.md#keys-inexact)), and each table a mapping declares one scope's held to that
  policy alone; an aggregate's mapping too ([Aggregates](reference/startup-checks.md#aggregates)).
- **At run time:** a command outside an operation, a name Levee can't write into SQL, a page of a query that isn't a
  feed's set filtered ([run-time checks](reference/run-time-checks.md#postgres)); what start didn't reach, by the first
  operation on it.
- **The database:** a write in a read-only transaction, a row outside the scope, a table with no policy, a change to
  an audit record, and a feed's row given another transaction or key are Postgres's refusals, whatever code asked. `tests/Levee.IntegrationTests` proves each as the
  runtime role, never the owner.

## Your choice

The schema is the app's: its tables, its migrations, which tables are one scope's (`EnableScopeIsolation`), which every
subscope of one partition shares (`EnableScopePartitionIsolation`) or only reads (`EnableScopePartitionReadOnly`), which every partition of one parent reads
(`EnableScopeParentIsolation`, the parents named by `EnableScopeParents`), which every scope reads
(`ShareAcrossScopes`) and which only platform operations reach (`EnablePlatformOnly`), the scope column's name and type. Where the server's CA is (`Postgres:RootCertificate`), what verifies the server where TLS doesn't
(`VerifiedElsewhere`, with why), a login's connections (`Postgres:Logins:<login>:MaxConnections`) and a shorter bound on a sent call's lock waits (the role's
`lock_timeout`) are the deployment's. Everything else (one transaction per operation, the role, the guard,
the audit, verified TLS outside Development) is Levee's, on purpose: each is what holds isolation, and none has a second
right shape.

## Not here

- [A seed step in `dotnet levee dev`](decisions/a-seed-is-the-tools.md): the Tool seeds, in Development, on the run dev
  already makes of it.
- [A store besides Postgres (Valkey)](decisions/what-valkey-may-hold-is-not-levees.md): a port and its adapter, the
  app's.
- [A transaction opened lazily](decisions/transaction-opened-lazily.md): held; [benchmarks](benchmarks.md) measure what
  one costs today.
- [A partition's write to a row it only reads, answered `scope.violation`](decisions/a-read-only-partitions-write-answered-as-it-is.md):
  held; the table's writes are a platform operation's ([its answers](#read-by-a-partition-written-by-the-platform)).
- [Quieting EF Core's error for a refusal Levee declares](decisions/ef-cores-command-error-on-a-declared-refusal.md): held;
  the app's logging settings, which quiet every failed command.
- [A role for a build-time tool](decisions/a-role-for-a-build-time-tool.md): the Tool; no role only for a
  program that references none of the app's Levee projects.
