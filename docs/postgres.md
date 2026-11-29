# Postgres

Levee's unit of work is a Postgres transaction per operation, held by row-level security to the operation's scope.

## Setup, as the owner

The owner (the role that owns the schema; never the app's) runs, once:

```sh
dotnet levee db schema [--jobs] [--schema S]   # Levee's functions and audit, and Oxbow's tables with --jobs
dotnet levee db isolate notes tenant_id --type uuid
dotnet levee db share plans                    # a table every scope reads, only platform operations write
dotnet levee db grants app_role [--jobs]       # what the runtime role needs
```

or the same from a migration: `migrationBuilder.AddLeveeSchema()`, `EnableScopeIsolation("notes", "tenant_id", "uuid")`,
`ShareAcrossScopes("plans")`. A table and column are named as the model maps them, case kept, and Levee quotes each:
EF's defaults are `EnableScopeIsolation("Invoices", "TenantId", "uuid")`. A name of anything but letters, digits and
underscores is refused.
A scaffolded app builds a migration as `dotnet ef migrations add` writes it: its `.editorconfig` marks `Migrations/`
generated code, which IDE0161, CA1861 and the other .NET rules that skip generated code skip; Levee's rules still hold it.

An aggregate's parts that need a table are child rows: an ordinary entity on a table of its own, held in one collection
of its root, its required key to the root deleted with it. A team's members are rows, so the database holds one
membership per email; the root shows them read-only (LEVEE007), a view over a private list EF fills through its field:

```csharp
modelBuilder.Entity<Team>(e =>
{
    e.HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired();
});
modelBuilder.Entity<Member>(e =>
{
    e.ToTable("team_members");
    e.HasIndex(m => new { m.TeamId, m.Email }).IsUnique();
});
```

`AddLeveeConventions()` auto-includes the collection, so a team always loads with its members, and leaves a child's Guid
id the app's (`context.NewId()`). Any change to a member (added, changed, removed) is a write of its team's row, one
real update per save (each flush is a save of its own). Before EF writes, the unit of work locks the team at the version it
read (`select ... where id = @id and xmin = @read for update`), so a concurrent change to a different member is
`store.stale` and a stale save writes none of its rows. After EF writes, the store says whether EF's own update wrote the
team's row (its physical version, `ctid`, moved since the lock); if not, the unit of work writes it
(`update teams set name = name where id = @id and ctid = @locked`: a column of the root's own, never an identity key). A
write that takes no row while the row hasn't moved (a trigger dropping it, as `suppress_redundant_updates_trigger` drops
a write that changes no value) fails the save rather than leave the version where it was. Nothing about it is predicted
from EF's metadata. `xmin` is the writing transaction's id, so two saves in one
operation leave the same version; a later transaction's write is what reads as a new one. Roots are taken in one order
within a save (table, then key as stored, text ordinally), so two saves never deadlock over them; across an operation's
flushes the roots an earlier one took stay taken, so two operations flushing the same aggregates in opposite orders can
deadlock, and Postgres's refusal of one is `store.contention`, which a client or job tries again. A root written or
deleted is checked against the table, under its lock, as loaded whole, by each child's key and version: every child row
has its own `xmin` as its concurrency token, as a root has, mapped by `AddLeveeConventions()`. A child tracked other
than as a query read it (attached, updated, given a state by hand), or one the table holds that the context never loaded
(a filtered or partial `Include`, a subset loaded by hand) while what it holds of the children was read at the root's
version it's held to, is a bug in how the aggregate was loaded, answered `internal` and not transient, with its fix, since
a fresh call would load it the same way. A child tracked that the table no longer holds, one at another version than this
operation read, or one the context never loaded while what it holds was read at another version of the root (the root
reloaded since, or its children read before it) is `store.stale`: the aggregate changed under the operation, and a fresh
call decides over it as it is. Each child is noted with the root's version as it was read, and each root with the version
it was taken at. What the audit says each child was is its row as the table held it under the lock, and what it is, its row read
back after EF wrote, each column as Postgres renders it (`to_jsonb`: an enum's label, an interval's own fields, an
array's nulls, a map's pairs, a number at its scale; a `json` column's text as it's kept, which `jsonb` would refuse or
rewrite), and a column is changed when that rendering is, so a generated key, a key EF passed on from its root, a store
default or a rounded value is what the table holds. Of a changed child only the columns EF writes and those the store
generates are read; a `[Secret]` or `[Personal]` column's value is never selected at all, and is kept by its marker. A
child's or a root's key may not be marked: the audit names a row by its key.
A root holding no children keeps the path every root had before: none of this runs for it.

What it costs, per save: one statement per root type locked, one per child type of those roots (each child's key and
version, and the columns of the ones the save changes or removes), one per root type whose children changed (the
conditional write of its root), and one per child type added to or changed (the read-back). Locked roots stay locked to
the commit, as any written row is. Measured locally on Postgres 17, a team's lock and the check of its members took
about 9 ms with 1,200 members, 49 ms with 12,000 and 57 ms with 24,000; loading an aggregate that size whole takes longer
than either. An aggregate of tens of thousands of rows is one whose version every change contends on: what grows that far
is usually an aggregate of its own, referring to the root by its id. A root holding children, and
its children, are keyed by a Guid, an `int`, a `long`, text, or a typed id over one; start refuses another key with its fix. Start refuses every other shape (a grandchild, a link
table, a child split, shared or read from a view, owned types, a JSON or optional complex type on a child, a child of two
roots, a child's own cascade key, a navigation from a child to anything but its root, a root with children keyed by more
than one column), each with its fix.

A child carries its root's scope, isolated as the root is and held to it by a key over the root's id and scope, so no
member of one tenant sits under another's team, and a team that loads loads every member:

```csharp
migrationBuilder.EnableScopeIsolation("team_members", "tenant_id", "uuid");
migrationBuilder.HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id");
```

Before the first operation, a child table without that key, or held by other policies than its root's, is refused.

A value with no constraint of its own (an address) is a complex type on the root's row, `ComplexProperty`, or
`ComplexCollection(...).ToJson()` for a list of them: a change to it is a change of the root's row, but nothing in it can
be unique, indexed or keyed.

Another aggregate is referred to by its id, never navigated to: a key with no navigation, restricted, so deleting the one
referred to never writes this one. The key is still a relationship EF knows, so a save that adds both inserts the one
referred to first:

```csharp
modelBuilder.Entity<Invitation>().HasOne<Team>().WithMany().HasForeignKey(i => i.TeamId).OnDelete(DeleteBehavior.Restrict);
```

A root's version is `xmin`, a system column `*` doesn't return, so a raw read of a root selects it too:
`FromSql($"select o.*, o.xmin from work_orders o where ... for update skip locked")`. Without it EF answers
`The required column 'xmin' was not present in the results of a 'FromSql' operation`, or, for a root with a JSON
column or child rows (EF reads it from a query over the raw one), Postgres answers `column ... xmin does not exist`. Raw
SQL that writes a child table runs past its root's version, as raw SQL against a root's table runs past a caller's.

An installation from an earlier release is brought up to date by `migrationBuilder.UpgradeLeveeSchema()`
(`LeveeSchema.Upgrade(schema)`), safe to run again, then Levee's grants once more: alpha.3 added idempotency keys, alpha.5
the aggregates each audit record names, its result and how it came in (`result`, `subject_kind`, `entry`, `credential`,
`trace_id`, `app_version`, `events`), the transaction that wrote it (`txid`), and the drains' tables. Not `dotnet levee db
schema`, which prints a fresh installation. Upgrading adds `txid` to every record already there, as the upgrade's own
transaction's: Postgres rewrites the table, once, so run it when a lock on the audit for that long is acceptable. An app
from before keeps auditing through the writer its installation has until it's upgraded.
`LeveeSchema.Create(schema)` and `Grants(role, schema)` put Levee's objects in a schema other than `public` (Oxbow's tables
stay in `public`), each qualified by it, so they hold whatever a role's `search_path` is. For `Isolation`, `Shared` and
their migration helpers, `schema` names where Levee's functions are, not the table: pass the table qualified
(`EnableScopeIsolation("billing.invoices", "tenant_id", schema: "billing")`), or the owner's `search_path` decides which
table gets the policy. `dotnet levee db isolate` and `share` qualify it for you.

`tests/Levee.IntegrationTests/PostgresFixture.cs` is the whole setup, run against Postgres 16 and 17 in CI.

## The runtime role

The app connects as a role that is not a superuser, owns nothing and doesn't bypass row-level security, granted only
what `LeveeSchema.Grants(role)` prints. Before the first operation Levee checks the role it connected as and fails on
one that row-level security doesn't bind (a container's default `postgres` user is a superuser). The owner also revokes what every role gets by default, as the tested setup does:
`revoke create on schema public from public` and `revoke temporary on database <db> from public`. The grants are an
allow-list, not a blanket:

- exactly the tables row-level security holds, each with a policy of this installation's (`Isolation` for one scope's
  rows, `Shared` for rows every scope reads and only platform operations write, each calling this schema's
  `levee_scope()` or `levee_platform()`), in whatever schema they are. A table without one isn't reachable at all: raw
  SQL that names it, mapped or not, qualified or not, is denied by Postgres. A second installation's tables, and its
  audit, are its own role's. `Grants` resets the role to that list (anything granted it before, in any schema, is
  revoked) and records the role, so a table a later migration isolates is granted as its policy is made, whichever runs
  first. It fails, naming them, on what it can't take back: a grant another role made, or a role the runtime role
  belongs to (a group, or a predefined one such as `pg_read_all_data`), which lends it what no grant shows;
- `levee_scope()` and `levee_platform()`, which the policies call;
- the audit: `select`, and adding a record only through `levee_audit_write`, which runs with the owner's rights and stamps
  the transaction's own time. No `insert`, `update` or `delete` of its own: the role can't change, remove or backdate a
  record;
- idempotency keys (`levee_idempotency`): nothing of the table, only `levee_idempotency_claim` and
  `levee_idempotency_complete`. They read the transaction's own scope, which only the unit of work sets; the subject is the
  dispatcher's, the authenticated caller it passes them. So a key is claimed, and its result replayed, only where and for
  whom it was sent. An installation from before alpha.3 adds them as the owner, with
  `migrationBuilder.UpgradeLeveeSchema()` (`LeveeSchema.Upgrade(schema)`), which grants the recorded role itself.
  `LeveeSchema.SweepExpiredKeys()` removes the keys past their lifetime, on a schedule of the owner's.

Run Levee's grants first, then anything the app grants itself (Oxbow's, `dotnet levee db grants <role> --jobs` prints
both in order; a table with a policy of the app's own; a view). A grant of the app's own is the app's to answer for, so
before the first operation Levee also checks what the role can reach that it didn't grant: everything the app's context
maps, however it's mapped (split across tables, as a view, found through the search path), and everything in any
schema the role may use that it may read or write, by table or column, since schema-qualified SQL reaches past the
search path. Each is judged by what it is in the database, and every view among it by what it reads, down to the tables:

- a table must have forced row-level security and a policy;
- a view must be `security_invoker` or owned by a role that is neither a superuser nor bypasses row-level security,
  since a view reads with its owner's rights;
- a materialized view or a foreign table is refused: row-level security can't hold either.

Oxbow's tables are left to it by name once the app registers `AddLeveeOxbow()`. Installed without it (`db schema --jobs`
run, Oxbow never registered), they're refused as unprotected like any table, but the fix is to register Oxbow, or drop
its tables if the app runs no jobs, never to isolate or share its queue; the message says so, telling them apart by the
names `db schema --jobs` installs, not by prefix.

What fails is found before the first operation, which fails with the fix. The check runs once per process for each
server (its address, port and start time), database, role and search path; a policy dropped, or a grant added, after the
app has checked isn't seen until it restarts.

## The drains' role

Product events ([events.md](events.md)) are read from the audit by drains, which read every scope's records: what the
runtime role, held to one scope at a time, must never do. So a drain connects as a role of its own, made by the owner and
granted, after Levee's grants:

```sh
dotnet levee db drain levee_drain    # LeveeSchema.DrainGrants("levee_drain")
```

It reads `levee_audit` and `levee_audit_aggregate`, every scope's, through a policy of its own (`levee_drain_<role>`, for
select, to that role alone), keeps its place in `levee_event_cursor` and what it rejected for good in
`levee_event_rejected`, and reaches nothing else: none of the app's tables, no write to the audit. The grant refuses the
runtime role itself. The runtime role's allow-list is untouched: the drain's policy names only the drain's role, and the
drains' tables are granted to it alone.

Each record carries the transaction that wrote it (`txid xid8 default pg_current_xact_id()`, from the writer's own
transaction). A drain reads past its cursor in `(txid, id)` order and only below `pg_snapshot_xmin(pg_current_snapshot())`,
the oldest transaction still running: one that took a lower id may still commit, and is read once it has, never skipped.
The price is that a long-running transaction holds every drain back ([events.md](events.md#lag)).

## Per operation

`AddLeveePostgres<TContext>()` makes each operation's unit of work the scoped context and one transaction on it:

1. `begin`; `set transaction read only` when the operation declares only reads.
2. `levee.scope` (the operation's scope key) and `levee.platform` (`on` for a platform operation), local to the transaction.
3. With an idempotency key, for a write: the key claimed, or what its first request committed answered without running
   the handler again. An equal request still in flight is waited for, so equal requests at once make one write.
4. The handler, with `IFlush` to make pending writes visible to a later query in the same transaction. An aggregate's
   version is its root's row's (`xmin`): each flush writes or locks every root it changes, its children's or its own,
   before anything else, held to the version it was read at. A versioned operation
   (`IVersionedOperation<TId>`) is held to the root it names: that root loaded, tracked or not, at any version but its caller's is refused
   as `store.stale` by the load itself, before the handler acts on it, and its writes are held to the version in their
   `where`; it changes that aggregate alone. It's held from after its admissions and its key's claim: a key's repeat
   answers what the first did, whose own write moved that version. However the root was seen, as a query read it,
   tracked or not, or as the change tracker held it (attached by hand from a projection, already tracked), its version
   is its caller's or the call is stale: seen by an admission, it's refused at the claim; seen after, as it's read, or by
   the next flush or the commit. A root that leaves the tracker is judged by the version it was last held at, as it's
   detached or, cleared with no event (`ChangeTracker.Clear`), at the next check. A version the code projects without
   reading or attaching the root isn't seen. Its `TId`
   is the type the root is keyed by, which keys no other root (start
   refuses one that keys none, or several: give the root a typed id in Kernel). A flush that fails fails
   the operation: every later flush, and the commit, throws the same failure, however the handler caught it. A save of
   the context's own (`SaveChanges`, which LEVEE004 refuses), a callback's inside the unit of work's own save included, is
   refused inside an operation and fails it the same way. What a save writes is fixed as EF begins writing it, after the
   context's `SavingChanges` callbacks and any save interceptor registered before Levee's (one after is refused at start):
   a callback that tracks a root or a child, or moves one's state, from then until the save ends fails the operation
   too, since what the save wrote could no longer be told; so does a flush inside the save. A child changed apart from
   its root (the root not tracked), or moved to another root, is refused before anything is written: moving one is
   removing it from one root and adding a new one to the other.
5. The audit record, for a write, through `levee_audit_write`, after the last save: it names every aggregate the
   operation's saves wrote (inserted, changed or deleted, a flush's included), by the relation its table resolves to in
   the operation's session and its key as stored, a row each in `levee_audit_aggregate`, and every child row it saved under
   its root's, by its own table and key, with what was done to it and each property it set, from what to what
   (`levee_audit_part`; a `[Secret]` or `[Personal]` property by its marker). A root keyed otherwise than by
   one uuid or integer column is audited unnamed, and a set-based `ExecuteUpdate` or `ExecuteDelete` runs past the unit of
   work, so it isn't named. The caller's cancellation is heard up to COMMIT: everything before it rolls back.
6. `commit`, never cancelled by the caller once sent; or a rollback, on any failure. The commit is the connection's own,
   not EF's around it, so whether it committed is the store's answer alone, never what an EF callback after it did; a
   context carrying an interceptor of EF's transactions (`IDbTransactionInterceptor`), in its options or in EF's own
   service provider, which would never see a commit, is refused at start, as is one on a provider of EF's services the app
   built (`UseInternalServiceProvider`), which Levee's own interceptors can't be added to. What follows a commit is a job the operation
   enqueues, which commits with it. Postgres answers COMMIT in a transaction it aborted (a statement failed, and the
   handler caught it and carried on) with ROLLBACK and no error, so a statement before COMMIT, in the same round trip, asks
   first: refused there, nothing committed, and the caller is answered `internal`, the handler's bug. A statement that may
   fail and be recovered from runs inside a savepoint.

An aggregate's history is read back from those records by `IAggregateHistory`, in the operation's own transaction, so
row-level security holds it to the operation's scope:

```csharp
internal sealed class OrderHistoryHandler(IAggregateHistory history) : IOperationHandler<OrderHistory, IReadOnlyList<OrderChangeView>>
{
    public async Task<Result<IReadOnlyList<OrderChangeView>>> HandleAsync(OrderHistory operation, OperationContext context, CancellationToken ct) =>
        (await history.OfAsync(new OrderId(operation.Id), ct)).Select(c => new OrderChangeView(c.At, c.Subject, c.Operation)).ToList();
}
```

The id's type names the root, as an `IVersionedOperation<TId>`'s does: one that keys no root, or more than one (two roots
keyed by `Guid`), is refused with the fix, a typed id in Kernel. History is kept for a root keyed by one `uuid`,
`smallint`, `integer` or `bigint` column, whose stored value compares exactly as text; reading a root keyed by text or a
composite key is refused the same way. The key is copied into the append-only audit, so it's a surrogate (an id Levee
mints, a sequence), never a person's data such as a phone number. Each change is a committed write, oldest first: a
refusal, a stale edit or a rollback leaves none. A read is one index lookup for the runtime role too: row-level security
applies the scope first, and the lookup is text equality, which it lets through. History is complete from when the
installation is upgraded and every process writing to it runs alpha.5: records from before name no aggregate, and an
earlier Levee keeps writing records that name none. It's kept by the stored schema and table, so a migration that renames
a root's table strands its history under the old name (the rows are append-only, so they stay there), and a table made
under a name used before inherits that one's. History is what the unit of work's
saves wrote through EF, as ABP's entity history and Hibernate Envers record their ORM's: a save callback or interceptor
that stops EF's account and the database's agreeing (suppressing the save, accepting its changes itself, clearing the
change tracker) is outside it ([trust model](decisions.md#trust-model)).

Postgres's refusals come back classified: a write in a read-only transaction is `effects.undeclared`, a row inserted or
moved outside the scope is `scope.violation`, an update or delete EF tracked that finds no row to change (another write
changed it first, or row-level security hides it from this scope: EF's concurrency exception) is `store.stale`; a
set-based `ExecuteUpdate` or `ExecuteDelete` returns how many rows it changed, and a handler that needs one checks the count
(it runs as it's called, past the change tracker: an update of a root's table moves that root's `xmin` but isn't held to
the version a caller saw; one of a child table is refused, since it would move none), a duplicate is `conflict`, any other constraint
or trigger refusal is `store.constraint`, a value its column's type refuses (a scope key that isn't the policy's uuid) is
`store.invalid_value`, and contention or an unreachable database is `Unavailable` (so jobs retry it).

## Outside an operation

The app's context refuses every command that isn't in a transaction the unit of work began: a seeder, a context a Host
resolved, a hosted loop, `SaveChanges` in EF's own transaction. None of those is authorized, scoped or audited, so none
runs. EF's connection probe (`SELECT 1`, from `CanConnect` and the health check on the context) is let through: it reads
and changes nothing. A Tool's owner work (migrations, the role bootstrap) runs inside `LeveeOwner.Run()`, which the build
allows only in a Tool (LEVEE018); runs nest.

The guard is on the context `AddLeveePostgres` names, so another context registered beside it (`AddDbContext`,
`AddDbContextFactory`, or the context itself, by its type or behind an interface) fails the host's start: map its entities
in the one context. The guard reaches the context through `DbContextOptions<TContext>`, so a context that configures
itself in `OnConfiguring` instead fails the host's start too (outside a host, its first transaction), with the fix.

One context is exempt: a separate bounded context's, marked `[SeparateContext("OpenIddict")]` with the library it
serves. A generic subdomain the app doesn't model (identity: OpenIddict's applications, authorizations and tokens) keeps
its own store, used by the library outside every operation, since it's not the product's data and not a tenant's. The
database keeps it apart, not an inspection of what it maps: it connects as a role of its own, granted only its schema,
while the app's role is granted only the tables Levee's policies hold. So it's registered one way,
`AddLeveeSeparateContext<T>`, and the host's start refuses it registered any other way (keyed, behind an interface,
through a factory), connecting as the app's own role, or mapping an entity that isn't the library's (an assembly built
with Levee is the app's, whatever the attribute names). The build refuses the app's own code holding it (LEVEE018), so
only the library's registration names it.

```csharp
[SeparateContext("OpenIddict")]
public sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder model) { model.HasDefaultSchema("identity"); model.UseOpenIddict(); }
}

// Composition: its own connection string, as its own role
services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(identityConnectionString));
services.AddOpenIddict().AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDb>());
```

What the app needs of identity (who a client is, for its access policy) comes through an operation or a port, not the
context.

A retrying execution strategy (`EnableRetryOnFailure`) can't run a transaction its caller began, so it's refused the same
way: a transient failure answers `Unavailable`, which a client may repeat and a job retries.

The build refuses the other ways to a connection of the app's own outside a Tool: `new NpgsqlConnection`, a data
source's connections, a context factory or a design-time factory's `CreateDbContext`, `new` on a context, the context's
own connection (`GetDbConnection`: its SQL is `Database.SqlQuery` and `ExecuteSql`) or its internal services (`GetService<T>`),
SQL that sets the scope settings or writes the audit by hand, and transaction control (LEVEE004, LEVEE005, LEVEE018).
See the [trust model](decisions.md#trust-model) for where these guarantees stop.
