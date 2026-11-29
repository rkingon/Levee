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

An aggregate is its root's row: every part of it a complex type on the root, its lines in a JSON column. The root shows
them read-only (LEVEE007), so EF maps the private list and ignores the view:

```csharp
modelBuilder.Entity<Order>(e =>
{
    e.Ignore(o => o.Lines);
    e.ComplexCollection<List<Line>, Line>("_lines", l => l.ToJson("lines"));
});
```

Another aggregate is referred to by its id, never navigated to: a key with no navigation, restricted, so deleting the one
referred to never writes this one. The key is still a relationship EF knows, so a save that adds both inserts the one
referred to first:

```csharp
modelBuilder.Entity<Invitation>().HasOne<Team>().WithMany().HasForeignKey(i => i.TeamId).OnDelete(DeleteBehavior.Restrict);
```

A root's version is `xmin`, a system column `*` doesn't return, so a raw read of a root selects it too:
`FromSql($"select i.*, i.xmin from invoices i where ...")`. Without it EF answers
`The required column 'xmin' was not present in the results of a 'FromSql' operation`, or, for a root with a JSON
column (EF reads it from a query over the raw one), Postgres answers `column ... xmin does not exist`.

An installation from an earlier release is brought up to date by `migrationBuilder.UpgradeLeveeSchema()`
(`LeveeSchema.Upgrade(schema)`), safe to run again, then Levee's grants once more: alpha.3 added idempotency keys, alpha.5
the aggregates each audit record names. Not `dotnet levee db schema`, which prints a fresh installation.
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

## Per operation

`AddLeveePostgres<TContext>()` makes each operation's unit of work the scoped context and one transaction on it:

1. `begin`; `set transaction read only` when the operation declares only reads.
2. `levee.scope` (the operation's scope key) and `levee.platform` (`on` for a platform operation), local to the transaction.
3. With an idempotency key, for a write: the key claimed, or what its first request committed answered without running
   the handler again. An equal request still in flight is waited for, so equal requests at once make one write.
4. The handler, with `IFlush` to make pending writes visible to a later query in the same transaction. An aggregate is
   its root's row, parts included, and EF checks its version (`xmin`) as it writes it. A versioned operation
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
   context's `SavingChanges` callbacks: a callback that tracks a root, or moves one's state, from then until the save
   ends fails the operation too, since what the save wrote could no longer be told; so does a flush inside the save.
5. The audit record, for a write, through `levee_audit_write`, after the last save: it names every aggregate the
   operation's saves wrote (inserted, changed or deleted, a flush's included), by the relation its table resolves to in
   the operation's session and its key as stored, a row each in `levee_audit_aggregate`. A root keyed otherwise than by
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
the version a caller saw), a duplicate is `conflict`, any other constraint
or trigger refusal is `store.constraint`, a value its column's type refuses (a scope key that isn't the policy's uuid) is
`store.invalid_value`, and contention or an unreachable database is `Unavailable` (so jobs retry it).

## Concurrency without a row lock

A root's version is what makes two concurrent changes conflict: EF writes the root's row `where xmin = ` the version it
read, so of two operations that read one aggregate and change it, one commits and the other is refused as `store.stale`.
The unit of work runs read committed and takes no lock. There are no child rows for a change to slip past the version:
every part of an aggregate is a complex type on its root's row, so changing any part writes that row, and a row of its own
is an aggregate of its own, with a version of its own. EF Core has no row-lock operator, so a lock is raw SQL a renamed
column breaks only at run time; the two cases that reach for one each have a shape without it.

**A rule across several rows.** A team must keep an admin. With each member an aggregate of its own, the rule is checked
in the adapter, and a lock is the only thing holding it, since two operations demoting two different admins each read the
other as still an admin, write different rows, and both commit:

```csharp
// Wrong: the rule lives between aggregates, held by a lock on a row neither changes
await db.Set<Team>().FromSql($"select * from teams where id = {team} for update").ToListAsync(ct);
if (!await db.Set<Membership>().AnyAsync(m => m.TeamId == team && m.Id != member && m.Admin, ct))
    return Error.Conflict("team.admin", "A team keeps an admin.");
membership.Demote();
```

The rule belongs to the aggregate whose state it's about: the team owns its members, so every change to a member is a
change to the team, and the second of two concurrent demotions fails the team's version check. Retried, it reads the
first one's result, and the rule refuses it.

```csharp
public sealed class Team : IAggregateRoot
{
    private readonly List<TeamMember> _members = [];   // e.ComplexCollection<List<TeamMember>, TeamMember>("_members", m => m.ToJson("members"))

    public Result<Unit> Demote(Guid member)
    {
        if (!_members.Any(m => m.Id != member && m.Admin)) return Error.Conflict("team.admin", "A team keeps an admin.");
        var at = _members.FindIndex(m => m.Id == member);
        _members[at] = _members[at] with { Admin = false };
        return Unit.Value;
    }
}
```

**Work split across workers.** A billing run issues every invoice that's due. A worker claiming a batch
(`select ... limit 100 for update skip locked`) is a queue of the app's own. Oxbow is the queue: the run enqueues one job
per invoice, each its own operation and transaction, retried on its own, and Oxbow spreads them across workers. Two jobs
that reach one invoice at once conflict on its version, so one rolls back, and any later one finds it issued; `Unique`
keeps a duplicate from being queued while the first is still to run.

```csharp
foreach (var id in await invoices.DueAsync(context.Now, ct))
{
    await jobs.EnqueueAsync(new IssueInvoice(id), new JobOptions(Unique: true), ct);
}

// IssueInvoice's handler: one aggregate, held to its version
return (await invoices.FindAsync(operation.Id, ct)).Issue(context.Now);   // refuses one already issued
```

A lock is still the answer for one hot row that many writers change at once (a counter every request bumps), where
retrying each conflict costs more than waiting in line. That's rare, and it's raw SQL in an adapter, with the column
names it depends on covered by a pipeline test.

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
