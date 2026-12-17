# Aggregates

## Levee decides

An aggregate is a root and its child rows, versioned as one: any change to a child is a write of its root's row, so two
operations that change the same aggregate can't both commit, wherever in it they change it. That's what lets a rule
across rows (a team keeps a lead) be a method on the root that concurrent changes can't break, with no row lock of the
app's own, and every mapping that would let a part slip past the root's version is refused when the host starts.

## You write

A team and its members. The root is an `IAggregateRoot` in Domain that changes only through its own methods, the rule
over its members among them; its members are a read-only view over a private list EF fills through its field:

<!-- snippet: team-root -->
```csharp
/// <summary>
/// A team and its members, each a row of a table of its own, so the database holds what a team's member list can't hold
/// on the team's row: one membership per email (a unique index). A member is changed only through its team, whose version
/// covers every member.
/// </summary>
public sealed class Team : IAggregateRoot
{
    private readonly List<Member> _members = [];

    private Team(TeamId id, string tenant, string name)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
    }

    public TeamId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public uint Version { get; private set; }

    public IReadOnlyList<Member> Members => _members.AsReadOnly();

    public static Team Form(TeamId id, string tenant, string name) => new(id, tenant, name);

    public void Rename(string name) => Name = name;

    public Result<Member> Add(Guid id, string email)
    {
        var address = email.Trim().ToLowerInvariant();
        if (_members.Any(m => m.Email == address))
        {
            return Error.Conflict("member.taken", "That email is already a member of the team.");
        }
        var member = new Member(id, Id, Tenant, address);
        _members.Add(member);
        return member;
    }

    /// <summary>Takes a member off the team; not the team's last lead (<see cref="StepDown"/>).</summary>
    public Result<Unit> Remove(Guid member)
    {
        if (_members.Find(m => m.Id == member) is not { } leaving)
        {
            return Unit.Value;
        }
        if (LastLead(leaving) is { } refused)
        {
            return refused;
        }
        _members.Remove(leaving);
        return Unit.Value;
    }

    public bool Promote(Guid member) => _members.Find(m => m.Id == member) is { } found && found.Promote();

    /// <summary>
    /// A team with a lead keeps one: a rule over several members' rows, held here because every change to any of them is a
    /// change of the team, so of two concurrent changes that would each leave the other the last lead, one is stale and,
    /// tried again, refused. Every way a lead leaves (stepping down, being removed) asks it.
    /// </summary>
    public Result<Unit> StepDown(Guid member)
    {
        if (_members.Find(m => m.Id == member) is not { Lead: true } lead)
        {
            return Unit.Value;
        }
        if (LastLead(lead) is { } refused)
        {
            return refused;
        }
        lead.StepDown();
        return Unit.Value;
    }

    private Error? LastLead(Member leaving) =>
        leaving.Lead && !_members.Any(m => m != leaving && m.Lead) ? Error.Conflict("team.lead", "A team keeps a lead.") : null;
}

```
<!-- end-snippet -->

<!-- snippet: team-member -->
```csharp
/// <summary>A member of a team: its scope is its team's, set as the team adds it.</summary>
public sealed class Member
{
    internal Member(Guid id, TeamId teamId, string tenant, string email)
    {
        Id = id;
        TeamId = teamId;
        Tenant = tenant;
        Email = email;
    }

    public Guid Id { get; private set; }

    public TeamId TeamId { get; private set; }

    public string Tenant { get; private set; }

    [Personal]
    public string Email { get; private set; }

    public bool Lead { get; private set; }

    /// <summary>A value on the member's own row: its columns, audited as each changes.</summary>
    public Standing Standing { get; private set; } = new("member");

    internal bool Promote()
    {
        Lead = true;
        Standing = new("lead");
        return true;
    }

    internal void StepDown()
    {
        Lead = false;
        Standing = new("member");
    }
}

public sealed record Standing(string Rank);
```
<!-- end-snippet -->

Mapped as EF's ordinary one-to-many, in the one shape Levee allows, with `configurationBuilder.AddLeveeConventions()` in
the context's `ConfigureConventions`:

<!-- snippet: team-mapping -->
```csharp
modelBuilder.Entity<Team>(e =>
{
    e.ToTable(TeamsTable);
    e.HasKey(t => t.Id);
    e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new TeamId(value));
    e.Property(t => t.Tenant).HasColumnName("tenant");
    e.Property(t => t.Name).HasColumnName("name");
    e.HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired();
});
modelBuilder.Entity<Member>(e =>
{
    e.ToTable(MembersTable);
    e.HasKey(m => m.Id);
    e.Property(m => m.Id).HasColumnName("id");
    e.Property(m => m.TeamId).HasColumnName("team_id").HasConversion(id => id.Value, value => new TeamId(value));
    e.Property(m => m.Tenant).HasColumnName("tenant");
    e.Property(m => m.Email).HasColumnName("email");
    e.Property(m => m.Lead).HasColumnName("lead");
    e.ComplexProperty(m => m.Standing, s => s.Property(x => x.Rank).HasColumnName("rank"));
    e.HasIndex(m => new { m.TeamId, m.Email }).IsUnique();
});
```
<!-- end-snippet -->

`AddLeveeConventions()` maps every root's version, and every child's, to Postgres's `xmin` (an `xid`, which a query
compares by `==` and `!=` alone); auto-includes each child collection; and leaves a child's `Guid` id the app's
(`context.NewId()`), where EF's convention would take a new child with its id set for one already written.

A handler reaches a team through its repository, a port declared in Application: `IRepository<T>` of the root, with no
`[Port]`, its methods the app's own ([LEVEE010](rules.md#levee010-ports-are-declared-in-application)):

<!-- snippet: team-port -->
```csharp
public interface ITeams : IRepository<Team>
{
    void Add(Team team);

    /// <summary>The team with every member it has.</summary>
    Task<Team?> FindAsync(TeamId id, CancellationToken ct);
}
```
<!-- end-snippet -->

Its adapter loads a team the plain way, and its members come with it:

<!-- snippet: team-repository -->
```csharp
internal sealed class EfTeams(AppDbContext db) : ITeams
{
    public void Add(Team team) => db.Set<Team>().Add(team);

    public Task<Team?> FindAsync(TeamId id, CancellationToken ct) => db.Set<Team>().SingleOrDefaultAsync(t => t.Id == id, ct);
}
```
<!-- end-snippet -->

A query can still load a team in part (a filtered `Include`, `IgnoreAutoIncludes()`); [that's refused as it
saves](#concurrency-case-by-case).

The schema, as the owner runs it: each table isolated to its scope, and the child held to its root's scope by a key over
the root's id and scope, on top of the model's own key to the root:

<!-- snippet: team-schema -->
```csharp
public static string TeamsSql { get; } = $"""
    create table {TeamsTable} (id uuid primary key, tenant text not null, name text not null);
    {LeveeSchema.Isolation(TeamsTable, "tenant")}
    create table {MembersTable} (id uuid primary key, team_id uuid not null references {TeamsTable} (id) on delete cascade, tenant text not null,
      email text not null, lead boolean not null default false, rank text not null, unique (team_id, email));
    {LeveeSchema.Isolation(MembersTable, "tenant")}
    {LeveeSchema.ChildOf(MembersTable, "team_id", TeamsTable, "id", "tenant")}
    """;
```
<!-- end-snippet -->

In an EF migration, the same statements follow the tables it creates: both tables isolated, then the child held to its
root's scope (`dotnet levee db child team_members team_id teams id tenant` prints the last):

<!-- snippet: team-migration -->
```csharp
// After the tables `dotnet ef migrations add` wrote: each isolated, and the child held to its root's scope.
migrationBuilder.EnableScopeIsolation(TeamModel.TeamsTable, "tenant");
migrationBuilder.EnableScopeIsolation(TeamModel.MembersTable, "tenant");
migrationBuilder.HoldChildToRoot(TeamModel.MembersTable, "team_id", TeamModel.TeamsTable, "id", "tenant");
```
<!-- end-snippet -->

`ChildOf` adds a unique key over the team's id and scope, and a key from the member's team and scope to it, deleted with
the team. So no member of one tenant sits under another tenant's team, for the app's role and the owner alike, and a
team that loads loads every member it has. Before the first operation, a child table without that key (validated, over
columns that can't be null), or held by other policies than its root's, is refused with its fix. The child's policies
are compared with its root's as Postgres stores them, each column read as the root's it's keyed to, never as they print:
a policy of the app's that reads a column's type (`tenant > 0`, `pg_typeof(tenant)`) over a child's bigint and its root's
integer is two policies, however alike they print, and the refusal names the types to move. A root and child table
both shared across scopes (`ShareAcrossScopes`) need no such key: there's no scope for a row to be in another of.
The key compares the two scopes as their column does, so both are text or varchar under a deterministic collation, a
uuid or an integer: under a case-insensitive collation it would hold a member spelled `ACME` under acme's team, which the
policies, comparing each key exactly, put in two tenants. `ChildOf` refuses that column, and so does the start. The key
compares by the operator class of the unique index it rests on, so the start refuses one of the app's on a scope column
too (an index made with a case-blind one), whatever the column's collation: its fix rebuilds that index with the
column's own, then each key resting on it as it was. Where the root's id isn't its scope, an equality of the app's on the
id alone holds no child in another scope, and isn't refused.

A root that is its scope (a firm whose id is the tenant's, scoped by `EnableScopeIsolation("firms", "id")`)
keeps no copy of its own id as a scope column, and neither do its children: a child is isolated on its key to the root
(`EnableScopeIsolation("firm_staff", "firm_id")`), and the key EF writes for it, required and deleted with the
firm, is what holds it, with no `HoldChildToRoot`. The start check takes it as it takes the other shape: each column
the child's policy reads is one of its key's to the root, so a child isolated on a column of its own that only shares
the root's name (its own `id`) is refused.

Then every aggregate the model maps is held by Levee's triggers, made from the context's model, in the migration that
creates or changes its tables, after them, or in one after it, so a write past the unit of work is held as the unit of
work's own are ([What holds it](#database-guarantees)); the Host doesn't start until it's run. It holds what exists as it
runs, so a new app's first migration can add Levee's schema, create the tables and hold them, in that order. An
installation from an earlier release (0.11.0's among them) runs `UpgradeLeveeSchema()` before it, in the same migration,
then the runtime role's grants:

<!-- snippet: hold-aggregates -->
```csharp
// From the context's model: each root's table and each child table get Levee's triggers. Called again in the migration
// that adds an aggregate, a child table or renames one of their columns, since the Host doesn't start until it is.
migrationBuilder.UpgradeLeveeSchema();
migrationBuilder.HoldAggregates<AppDbContext>();
```
<!-- end-snippet -->

The model it reads is the design-time factory's, in the context's assembly, configured as the app's provider is, so a column a provider
plugin maps (pgvector's `vector`) is held as any other ([migrations](postgres.md#migrations)).

The unique index is why members are rows. In a JSON column on the team's row there's no ordinary per-member unique
index inside the list, so "one membership per email" would be held only by the code that writes the list. As rows, the database holds it, whatever code wrote the row.

A value with no constraint of its own is a complex type: on a child's row as its columns (`Standing`, its `Rank` column
audited as it changes), or on the root's row, `ComplexProperty`, or `ComplexCollection(...).ToJson()` for a list of them
(an address, a set of preferences). A change to one is a change of the row it's on. Another aggregate is referred to by
its id, never navigated to: a key with no navigation, restricted
(`HasOne<Team>().WithMany().HasForeignKey(i => i.TeamId).OnDelete(DeleteBehavior.Restrict)`), so deleting the one
referred to never writes this one, and a save that adds both still inserts the one referred to first.

A root holding children is keyed by a `Guid` or an integer stored as one (`uuid`, `smallint`, `integer`, `bigint`), or a
typed id over one: the audit names the aggregate by that key. A child is keyed by one column: a `Guid`, an `int`, a
`long`, text, or a typed id over one.

This page's code is built with Levee's analyzers, and line for line what Levee's integration tests run as an app's
least-privilege role against Postgres 16 and 17: the concurrency table's answers are what those tests assert.

**Held:** nothing outside the root assigns its state
([LEVEE007](rules.md#levee007-aggregates-change-only-through-their-own-methods)), its repository is a port of
Application's ([LEVEE010](rules.md#levee010-ports-are-declared-in-application)), and every save is the unit of work's
([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)); a mapping one root's version can't cover, or a
child table not held to its root's scope or missing its triggers, stops the Host
([startup checks](reference/startup-checks.md#aggregates)); every change to a child writes the root's row, so two
concurrent changes of one aggregate can't both commit. **You decide:** where the aggregate's boundary is, which parts are
child rows and which values, and the root's methods and the rules they keep.

## What a save does

A save is a flush (`IFlush.FlushAsync`) or the unit of work's last save before the commit; each is held on its own. What
follows is for each root the save writes (its own change or a child's) that already exists and whose type holds
children, an empty one included. A root the save adds is inserted with its children; nothing to lock or check yet.

```mermaid
sequenceDiagram
    autonumber
    participant H as Handler
    participant L as Levee's unit of work
    participant EF as EF Core
    participant P as Postgres
    H->>L: FlushAsync (or the commit's save)
    L->>P: lock the roots, table by table, each by key<br/>select id, xmin, ctid ... where id = any(@ids) order by id for update
    P-->>L: each root's xmin and ctid
    Note over L: a root gone or at another xmin than read: store.stale, nothing written
    L->>P: each child type's rows under those roots: key and xmin<br/>(and the columns of the ones the save changes or removes)
    Note over L: membership: the keys tracked are the keys stored,<br/>each at the xmin read, under the root version held
    L->>EF: write
    EF->>P: insert, update, delete the children (and the root, if it changed)
    L->>P: touch each root whose children changed and whose ctid didn't move<br/>update teams set name = name where (id, ctid) in (...) returning xmin
    P-->>L: the root's new xmin, carried back to the tracker
    Note over L: no row written and the row not moved (a trigger dropped it): the save fails
    L->>P: read back each child added or changed, each column as to_jsonb renders it
    L-->>H: saved, and the audit record is written before the commit
```

1. **Lock.** Roots are taken in one order within a save: by schema and table name (ordinally), then by key as Postgres
   orders it (`order by` the key column). Two saves over the same aggregates never wait
   on each other in turn. Each must still be at the `xmin` it was read at (or the one a versioned operation names); if
   not, the save is `store.stale` and writes none of its rows.
2. **Membership.** Under that lock, each child type's rows under the locked roots are read by key and `xmin`, and must be
   exactly the children the context tracks under each root: the aggregate was loaded whole, and nothing changed under
   it since. Each root is judged on its own rows. What happens when they differ is the next section.
3. **EF writes** the children it has changes for, and the root if the root's own columns changed. Nothing is predicted
   from EF's metadata.
4. **Touch.** For a root whose children the save wrote, the store says whether EF's update wrote the root's row: its
   physical version (`ctid`) moved since the lock. If not, Levee writes it, setting a column of the root's own to itself
   (never an identity key), and carries the new `xmin` back so EF neither writes it again nor finds it moved. A write a
   trigger drops (as `suppress_redundant_updates_trigger` drops one that changes no value) fails the save rather than
   leave the version where it was.
5. **Read-back.** Each child added or changed is read back as the table now holds it: what the audit says it became.

So a save writes each root it changes exactly once, whether the root changed, a child did, or both
(`A_save_writes_its_teams_row_once_whether_or_not_the_team_changed_too`). Each flush is a save of its own: each that
changes the aggregate writes the root's row, and Levee carries the `xmin` Postgres returns back to the tracker, so the next
flush is held to it. An `xmin` is opaque, compared for equality and never ordered, and two flushes of one operation may
leave the same one. A root whose type holds no child collection runs none of this (an empty team still does): EF's own
concurrency check on its row is all it needs.

### A flush

Only the dispatcher commits, but a handler or an adapter may send its pending writes before then: `IFlush` sends them
inside the open transaction, so a later query or set-based statement of the operation sees them. An adapter whose next
query reads what it added flushes:

<!-- snippet: levee004-right -->
```csharp
internal sealed class EfNotes(AppDbContext db, IFlush flush) : INotes
{
    public async Task AddAsync(Note note, CancellationToken ct)
    {
        db.Notes.Add(note);
        await flush.FlushAsync(ct);
    }
}
```
<!-- end-snippet -->

A handler flushes when what it answers is what the save writes: a versioned edit answers the root's new `Version` (the
`xmin` the save returns), which its caller's next edit is held to. Until a save, the root still carries the version the
edit started from, so a handler that answers it unflushed hands its caller a version that's already stale, and that
caller's next edit is refused 409 `store.stale`. So the handler takes `IFlush` and flushes before it reads the version;
the dispatcher still commits once. A handler whose answer holds nothing the database writes (an id it made, the text it
was given) needn't flush. The edit, held to the version its caller saw:

<!-- snippet: versioned-edit -->
```csharp
// Held to the version its caller saw (a view's Version): a repeat is stale, so it changes nothing.
[Operation("teams.rename", "member", Summary = "Renames a team, held to the version its caller saw.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["team.missing"])]
public sealed record RenameTeam(Guid Id, string Tenant, string Name, uint Version) : IOperation<TeamView>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Id);
}
```
<!-- end-snippet -->

and its handler:

<!-- snippet: versioned-edit-flush -->
```csharp
internal sealed class RenameTeamHandler(ITeams teams, IFlush flush) : IOperationHandler<RenameTeam, TeamView>
{
    public async Task<Result<TeamView>> HandleAsync(RenameTeam operation, OperationContext context, CancellationToken ct)
    {
        if (await teams.FindAsync(new TeamId(operation.Id), ct) is not { } team)
        {
            return Error.NotFound("team.missing", "There's no such team.");
        }
        team.Rename(operation.Name);
        // The version is the database's, written by the save: flushed first, the answer carries the one this edit made, which
        // the caller's next edit is held to. Unflushed, it would carry the version the edit started from.
        await flush.FlushAsync(ct);
        return new TeamView(team.Id.Value, team.Name, team.Version);
    }
}
```
<!-- end-snippet -->

**Held:** no `SaveChanges` or transaction of the app's own
([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)), so each flush is a save held as above; a flush
outside an operation is refused, and one that fails fails the operation, every later flush and the commit throwing the
same failure ([Postgres & RLS](postgres.md#outside-an-operation)). **You decide:** where a flush is needed: before a query that
reads what the operation wrote, or an answer that carries what the save writes.

## Concurrency, case by case

`store.stale` is a 409 conflict, not transient: the aggregate changed under the operation, so the caller reads it again
and decides again (a versioned edit with the version it reads now), and the fresh call succeeds or the root's own rule
refuses it. `store.contention` is `Unavailable`, transient: `LeveeClient` tries a write again only when it carries an
idempotency key and has retries left, and a job within its attempts. `internal`, marked not transient, is how the code
loaded the aggregate; for a load the code makes the same way every time, the same call meets it again, so nothing tries
it again.

| Case | Answer | Why | Retry |
|---|---|---|---|
| Two operations change different members of one team at once | `store.stale`, a 409, not transient | Both lock the team at the `xmin` they read; the second waits for the first's commit, then finds the version moved, and none of its save is written | Yes: a fresh call reads it again and succeeds |
| A versioned edit of a member (`IVersionedOperation<TeamId>`) after the team moved | `store.stale`, a 409, not transient | A member's change is the team's, held to the version the caller saw; the fresh call carries the version it reads now | Yes: a fresh call reads it again and succeeds |
| A write held to the team it only read (`IReadVersionedOperation<TeamId>`), after the team moved | `store.stale`, a 409, not transient | Its commit takes the team `for share` and finds it at another `xmin` than the one it names, so nothing it wrote commits | Yes: a fresh call reads it again and succeeds |
| A write held to a root its scope reads but may not write (shared across scopes, a parent's rows) | `internal`, not transient | Postgres holds `for share` to the row's update policy, so the lock finds no row though the root is there; start refuses it on a table Levee's own policies share | No: the same call answers the same |
| A member another operation removed after this one read it | `store.stale`, a 409, not transient | Under the lock, the table no longer holds a member this operation tracks | Yes: a fresh call reads it again and succeeds |
| A member another operation changed after this one read it on its own | `store.stale`, a 409, not transient | The member's own `xmin` isn't the one read | Yes: a fresh call reads it again and succeeds |
| The team reloaded (`Entry(team).ReloadAsync()`) after another operation added a member, or its members read before it | `store.stale`, a 409, not transient | A reload moves the root's version, not its collection: each member is noted with the team version it was read under, and these weren't read under the one the team is held to | Yes: a fresh call reads it again and succeeds |
| A partial load: `Include(t => t.Members.Where(...))`, `Take`, `IgnoreAutoIncludes()` and a subset loaded by hand, or a team removed without its members | `internal`, not transient | Under the lock, the table holds rows the context never loaded, though what it holds was read at the version it's held to; a filtered include that happens to load every row passes | No: the same call answers the same |
| Two teams in one save, one loaded whole and one in part | `internal`, not transient | Each team is judged on its own rows, so the whole one doesn't make the other's partial load read as a concurrent change | No: the same call answers the same |
| A disconnected attach: a member read apart and `Attach`ed or `Update`d, given a state by hand, or the team attached again after `ChangeTracker.Clear()` | `internal`, not transient | A member's values are known to be the store's only as a query read them or the operation's own save wrote them | No: the same call answers the same |
| A member changed or added apart from its team (the team not tracked), or moved to another team | `internal`, not transient | No version covers it; a move is a change of two aggregates: remove it from one and add a new one to the other, each through its root | No: the same call answers the same |
| Raw SQL inserts or deletes a member and commits before the operation loads the team | Succeeds | It's just what the team loads | Nothing to retry |
| Raw SQL inserts a member, committing after the operation loads the team and before its save checks the members | `store.stale`, a 409, not transient | The member table's trigger writes the team's row, so its version moved | Yes: a fresh call reads it again and succeeds |
| Raw SQL deletes a member, committing after the operation loads the team and before its save checks the members | `store.stale`, a 409, not transient | A member it tracks is gone | Yes: a fresh call reads it again and succeeds |
| One save changes two teams, another the same two in the opposite order | `store.stale`, a 409, not transient | Within a save, roots are locked in one order, so there's no deadlock: the second waits, then finds the first's commit | Yes: a fresh call reads it again and succeeds |
| Two operations flush the same two teams in opposite orders, one team per flush | `store.contention`, transient | Locks from an earlier flush stay held to the commit; Postgres finds the deadlock and refuses one | Yes: it's transient, so a fresh call succeeds, and `LeveeClient` (a write with an idempotency key, within its budget) or a job (within its attempts) makes it |

## A write held to a root it only read

A write derived from an aggregate it doesn't change (a note of a team's roster, a recompute of a campaign's projection) is
right for the version it was derived from. Two can run at once, and the older, slower one can commit last, over the
newer. Nothing held it: a versioned edit holds the root it writes, and this writes another table. An
`IReadVersionedOperation<TId>` names the root it read and the version it read it at, as the root's view carries it
(`team.Version`):

<!-- snippet: read-versioned-operation -->
```csharp
// A note of a team's roster, derived from the team as it was read: held to that version, so an older, slower one never
// lands over a newer one.
[Operation("teams.publish_roster", "member", Summary = "Writes a note of a team's roster, as of the version read.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = ["team.missing"])]
public sealed record PublishRoster(Guid Team, string Tenant, uint Version, Guid Note) : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Team);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}
```
<!-- end-snippet -->

<!-- snippet: read-versioned-handler -->
```csharp
internal sealed class PublishRosterHandler(ITeams teams, INotes notes) : IOperationHandler<PublishRoster, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishRoster operation, OperationContext context, CancellationToken ct)
    {
        // Loaded at another version than the one named, the call is refused here; moved after, it's refused as it commits.
        if (await teams.FindAsync(new TeamId(operation.Team), ct) is not { } team)
        {
            return Error.NotFound("team.missing", "There's no such team.");
        }
        var roster = $"{team.Name}: {team.Members.Count} members, {team.Members.Count(m => m.Lead)} leading";
        await notes.AddAsync(Note.Create(operation.Note, operation.Tenant, roster, context.Now), ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

It's held twice. **As it loads:** the root materialized at any other version refuses the call `store.stale` before the
handler goes on from the load. **As it commits:** after the last save and before the audit, Levee takes the root
`for share` and compares its `xmin` with `ReadVersion`; moved, gone, or not the operation's scope's (which it doesn't
tell apart), the call is `store.stale` and nothing it wrote commits. The lock is held to the commit, so no write of the
root lands between the compare and the commit: a writer of it waits
(`The_team_read_is_held_for_share_so_a_writer_of_it_waits_for_the_commit`). A handler that never loads the root is held
by the commit alone.

- **Its id** keys one root, as a versioned edit's does, and start refuses one that keys none or several. One operation
  may be both: an edit of one root held to the version its caller saw, and held to the version of another it read.
- **A root its scope may read but not write** (`ShareAcrossScopes`, `EnableScopeParentIsolation`, or a policy of the app's
  whose update is narrower than its select) can't be locked `for share`: Postgres holds the lock to the row's update
  policy. The call fails `internal`, not transient, saying so, rather than `store.stale` every time; start refuses a
  scope's operation held to a root on a table Levee's own policies share. Hold it from an operation that may write the
  root, a platform operation, or derive it from a root of the caller's own scope.
- **A write of the root it read** moves the root's version, so the call is `store.stale`, every time: an operation that
  changes the root is an edit, `IVersionedOperation<TId>`.
- **Lock order.** The `for share` is taken after the save's own locks. Two calls each editing the root the other read
  wait on each other; Postgres breaks the cycle, one is answered `store.contention`, transient, and the other commits
  (`Two_writes_each_editing_the_team_the_other_read_answer_one_contention_to_try_again`).
- **As a job**, its usual shape (the write that changes the root enqueues the recompute, with the version it left), a
  stale read isn't transient: the job is cancelled, or ends with its discard, and the newer job lands
  ([Jobs](jobs.md#an-operation-as-a-job)).

A write derived from some of the root's members is held to those alone, so a write of another (a rename) doesn't make it
stale: the model names them (`HasInputs`, a campaign's rate and allowance), and the operation carries, as `ReadInputs`,
the fingerprint its adapter answered (`db.InputsOfAsync(root, name, ct)`) ([its inputs](derived.md#its-inputs)). Why
it's the root's version and not one the app declares is [its
decision](decisions/a-write-held-to-a-root-it-only-reads.md). [A value derived from an aggregate](derived.md) has the
whole pattern: the fingerprint, what a stale refusal means there, and the backfill.

**Held:** it declares a write ([LEVEE114](rules.md#levee114-a-versioned-operation-writes)); its id keys one root, and a
scope's operation isn't held to a root on a table Levee's own policies share, or the Host doesn't start; its commit
takes the root `for share` and compares its version, so nothing it wrote commits over a newer root; where it names its
inputs, a newer root whose inputs are still equal lets it commit, and only a change to them refuses it. **You decide:** which root a write is derived from, the version its caller hands it (the view's
`Version`), and whether it's held to the whole root or to inputs the model names.

## A rule across rows, without a row lock

A team keeps a lead. Two leads step down at once, each from a different member's row. Under read committed, with each
member an aggregate of its own, each operation checks the rule, sees the other lead still there, and writes its own row:
two rows, two versions, no conflict, and the team has no lead. This is write skew, and the usual reach is a lock the app
takes on a row neither operation writes. It compiles, and it's wrong for a reason no rule can see:

<!-- snippet: rule-across-rows-wrong -->
```csharp
// Wrong: the rule lives between aggregates, held by a lock on a row neither operation changes
public async Task<Result<Unit>> StepDownAsync(Guid team, Seat seat, CancellationToken ct)
{
    await db.Database.ExecuteSqlAsync($"select 1 from teams where id = {team} for update", ct);
    if (!await db.Set<Seat>().AnyAsync(s => s.Team == team && s.Id != seat.Id && s.Lead, ct))
    {
        return Error.Conflict("team.lead", "A team keeps a lead.");
    }
    seat.StepDown();
    return Unit.Value;
}
```
<!-- end-snippet -->

That's raw SQL a renamed column breaks only at run time, and every write of a seat has to remember it. Without it, both
step-downs commit (`Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them`).

The rule is about the team's members, so it belongs to the aggregate that holds them, a method of its root (`Team`, the
`IAggregateRoot` above): `Team.Remove` and `Team.StepDown` both ask `LastLead`, so every way a lead can leave is held. A
team starts with no members, so no lead; once it has one, it keeps one
(`A_teams_last_lead_neither_steps_down_nor_is_removed`). Every change to a member is a write of the team's row, so of
two concurrent step-downs the second is `store.stale`, and tried again it reads the first one's result and the rule
refuses it (`A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once`). Levee's own lock on the
team, as it saves, is what makes the second wait; the app takes none.

**Work split across workers** is the other place a lock looks like the answer: a worker claiming a batch
(`select ... limit 100 for update skip locked`) is a queue of the app's own. Oxbow is the queue. A run enqueues one job
per item, each its own operation and transaction changing one aggregate, held to its version, retried on its own, and
spread across workers. The run returns any enqueue's refusal (the access policy's, for the caller), and counts what it
queued:

<!-- snippet: bills-run -->
```csharp
internal sealed class IssueDueBillsHandler(IBills bills, IJobs jobs) : IOperationHandler<IssueDueBills, int>
{
    public async Task<Result<int>> HandleAsync(IssueDueBills operation, OperationContext context, CancellationToken ct)
    {
        var queued = 0;
        foreach (var id in await bills.DueAsync(context.Now, ct))
        {
            var enqueued = await jobs.EnqueueAsync(new IssueBill(operation.Tenant, id), new JobOptions(Unique: true), ct);
            if (!enqueued.IsSuccess)
            {
                return enqueued.Error;
            }
            queued += enqueued.Value.Duplicate ? 0 : 1;
        }
        return queued;
    }
}
```
<!-- end-snippet -->

`Unique` skips a job equal to one still to run: the same operation and input, enqueued by the same caller in the same
scope. So two runs before the workers reach them queue each bill once. It says nothing once that job has run: a later
run, or a due query that read before a job committed, queues it again. What stops a bill being issued twice is the state
the job checks, persisted with the bill (`One_job_per_item_issues_each_once_however_often_the_run_runs`):

<!-- snippet: bills-issue -->
```csharp
internal sealed class IssueBillHandler(IBills bills) : IOperationHandler<IssueBill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(IssueBill operation, OperationContext context, CancellationToken ct)
    {
        var bill = await bills.FindAsync(operation.Id, ct);
        if (bill.IssuedAt is not null)
        {
            return Unit.Value;
        }
        bill.Issue(context.Now);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

**Held:** no rule refuses a row lock of the app's: it compiles. What holds the rule is the root's version, which every
change to a child moves, so of two concurrent changes the second is `store.stale`; and Oxbow, which skips a `Unique` job
equal to one still to run. **You decide:** which rows are one aggregate's, the rule its root keeps, and the persisted
state a job checks before it acts.

## History

A child's change is its root's: the audit record names the team, and `levee_audit_part` keeps each member row the write
saved, by its table and key, with each column it changed from what to what. A member added, promoted, then removed (with
another lead on the team), as the audit holds it:

| Operation | Root | Child | Change | `changes` |
|---|---|---|---|---|
| `teams.add_member` | `teams` `019ad0c4-…0001` | `team_members` `019ad0c4-…00a1` | added | `{"Id": {"to": "019ad0c4-…00a1"}, "Lead": {"to": false}, "Email": {"to": "[personal]"}, "TeamId": {"to": "019ad0c4-…0001"}, "Tenant": {"to": "t1"}, "Standing.Rank": {"to": "member"}}` |
| `probe.team_promote_versioned` | `teams` `019ad0c4-…0001` | `team_members` `019ad0c4-…00a1` | changed | `{"Lead": {"to": true, "from": false}, "Standing.Rank": {"to": "lead", "from": "member"}}` |
| `teams.remove_member` | `teams` `019ad0c4-…0001` | `team_members` `019ad0c4-…00a1` | removed | `{"Id": {"from": "019ad0c4-…00a1"}, "Lead": {"from": true}, "Email": {"from": "[personal]"}, "TeamId": {"from": "019ad0c4-…0001"}, "Tenant": {"from": "t1"}, "Standing.Rank": {"from": "lead"}}` |

- **From and to are the table's**, not the tracker's: the row as it was under the root's lock, and as it reads back after
  EF wrote, each column as Postgres renders it (`to_jsonb`: an enum's label, an interval's own fields, an array's nulls,
  a number at its scale; a `json` column as its text, which `jsonb` would refuse or rewrite). A column is changed when
  that rendering is, so a value the store rounds or a converter rewrites is what's kept, and a generated key or a store
  default is there. Of a changed row, only the columns EF writes and those the store generates are read.
- **A complex value's member** is kept by its path (`Standing.Rank`).
- **A `[Secret]` or `[Personal]` column**, or one inside a complex value so marked, is kept as its marker
  (`[personal]`). The audit's own queries never select its value, or anything made of it: of a changed row, Postgres
  keeps its rendering for the transaction under the root's lock and, after EF writes, answers only whether it differs,
  so a marked column is in the record only when it changed (`A_marked_column_is_told_changed_by_the_store_and_its_value_never_leaves_it`).
  EF's own update returns a column the store generates to the tracker, as it does any; that's EF's, not the audit's. A key can't be marked, a root's or a child's: the audit names
  rows by their keys, in the clear and append-only, so start refuses one.

`IAggregateHistory.OfAsync(id, ct)` reads who changed the aggregate, when, and through which operation, oldest first, in
the operation's own transaction and scope; the id's type names the root, so it keys that root alone (a typed id, here
`TeamId`, where another root shares the key's type). A child's change is one of those, since it's the team's. What changed on each
child isn't a typed answer yet: it's in `levee_audit_part`, which the app's role reads in its own scope, as SQL of the
app's own, the team's id bound as text:

```sql
select a.at, a.operation, p.part_table, p.part_id, p.change, p.changes
from levee_audit_part p join levee_audit a on a.id = p.audit_id
where p.root_schema = 'public' and p.root_table = 'teams' and p.root_id = @team
order by a.at, a.id, p.seq
```

## Cost

Per save, beyond EF's own writes: one statement per root type locked, one per child type of those roots (each child's key
and version, and the columns of those the save changes or removes), one per root type whose children changed (the
conditional write of its root), and one per child type added to or changed (the read-back). Three existing roots of one
type, holding two child types, each type with a member added or changed: six. The same three with only the roots' own
columns changed: three, a lock and two membership reads. Locked roots stay locked to the commit, as any written row is.

Observed locally on Postgres 17 while #34 was reviewed, not in the benchmark suite: a team's lock and the check of its
members took about 9 ms with 1,200 members, 49 ms with 12,000 and 57 ms with 24,000, warm; a review measured 179 ms the
first time at 24,000 and 51 ms right after. Loading an aggregate that size whole takes longer than either. An aggregate
of tens of thousands of rows is one every change contends on: what grows that far is usually an aggregate of its own,
referring to the root by its id.

The audit's queries never select a marked column's value or anything made of it; of a changed row, Postgres compares
it in the transaction and returns whether it changed.

## Coming from elsewhere

- **Spring Data JDBC** holds an aggregate by its root's `@Version` alone: with one, every save of an existing aggregate
  updates the root (`where id = ? and version = ?`, bumping it even when nothing changed), then deletes every child row
  and inserts them all again from memory. Child rows get new physical rows on every save, and a trigger or audit on a
  child table sees a delete and an insert for each. Its docs state the assumptions (only the root holds a key to a child;
  everything reachable is part of the aggregate) rather than check them, and a `@Modifying` query against a child table
  moves no version and is overwritten by the next save.
- **Plain EF Core** versions each row by its own concurrency token. A change to a child is checked against the child's
  token only; nothing moves the parent's, so two operations changing two children of one parent both commit, and a rule
  across them breaks.
- **Hibernate** bumps the owner's version when an owned collection gains or loses an element, but not when a child
  entity's own properties change; that's the child's version, if it has one.

What Levee holds on top: any change to a child, added, changed or removed, writes the root once, and only when
something changed; children are written as EF diffs them, never deleted and reinserted; whether the aggregate was loaded
whole is read from the store under the root's lock, not assumed; the shapes that would get around the root's version
are refused at start; a set-based write of a child table is refused; the child table is held to the root's scope by a
key; and each child's change is in the root's history, column by column, as the table holds it.

## What holds it

### Rules

- LEVEE007: in Domain, a root's setters, fields and collections are changeable only from inside it, and a part it hands
  out (a child row, a value) has no public setter or mutable collection, so code outside the root can't assign a
  member's state. It checks what's accessible, not what a method does: a public method on a child that changes it is
  the app's to keep off.
- LEVEE114: an `IVersionedOperation<TId>` writes the root it names. As it runs, it's held to the version its caller saw,
  a change to one of the root's child rows included, and a child it adds to another root's collection is refused as a
  change of another aggregate. An `IReadVersionedOperation<TId>` writes too: a read lands over nothing.
- LEVEE004: no `SaveChanges` of the app's own; every save is the unit of work's, so every save runs the lock and the
  membership check above.

### Startup checks

Start checks the model before the first operation, and refuses each mapping one root's version couldn't cover, each with
its fix: a grandchild, a link table, a child split, shared or read from a view, inheritance, owned types, two collections
of one child type or one child type under two roots, a child's own cascade key or a navigation away from its root, an
optional key to the root, a composite or unordered key, a root keyed by a column the audit can't name it by, auto-include
turned off, a child's version moved off `xmin`, a JSON or optional complex type on a child, an entity deleted with a root
that doesn't hold it, a marked key, a root with no column to write, a save interceptor registered after Levee's, and a
child table not held to its root's scope. [Startup checks: Aggregates](reference/startup-checks.md#aggregates) has each
message, generated from the code that refuses; `ChildRowShapeTests` and `ChildRowTests` prove each is raised.

### Database guarantees

- **One version per aggregate.** Every save that changes any part of it writes the root's row, so the root's `xmin` moves
  with each operation that commits a change (two flushes in one operation may leave the same one: compare the `xmin` a
  save returns for equality, never order), and each child's own `xmin` says whether it's the row the operation read.
- **The child's scope is the root's.** The key over the root's id and scope (`HoldChildToRoot`) holds for the app's role
  and the owner alike, so a team that loads loads every member it has, and no member sits under another tenant's team.
- **Constraints of the child's own.** A unique index, a key to another aggregate, an index for a query: the database
  holds them, whatever code wrote the row.
- **History is append-only.** `levee_audit_part` takes rows only through `levee_audit_write`, under the operation's
  scope.
- **Whatever writes it.** Each aggregate's tables carry Levee's triggers, made from the model by
  `migrationBuilder.HoldAggregates<AppDbContext>()` in the migration that creates or changes them, and the Host doesn't start
  while one is missing, off or other than the model says. A table mapping an `OAuthGrant` carries one more, which retires
  the grant a row no longer names ([A user's consent](connections.md#a-users-consent)). A write of a child row however it's made (raw SQL included) writes
  its root's row after the statement, so it moves the aggregate's version; one moving a row to another root, or one whose
  root's write a trigger of the app's drops, is refused. In a versioned operation, a write of its root's row past the unit of
  work is held to the version its caller saw (`store.stale`), and a write of any other aggregate's root, or a root inserted, is
  refused (`internal`): one aggregate per versioned operation, whatever writes it. An unversioned operation may change several,
  each held to its own version. Levee's own save, which locks and writes a root once, tells the trigger which roots it holds,
  so a child's write under one isn't a second write of it. The settings that tell the triggers are local to the transaction,
  a guard against a mistake, not a boundary: SQL of the app's could set them.
- **One savepoint per save.** Each save runs in a savepoint of Levee's own, whatever EF's `AutoSavepointsEnabled`, so every
  row it writes takes a new `xmin`, even one this transaction wrote before.

### Bypasses

- **`ExecuteUpdate` and `ExecuteDelete` of a child table** are refused as they're compiled, `internal`: they'd move no
  version. So is one through a projection whose setters write a child or name no entity, and one that sets a root from a
  child's value (`s.SetProperty(x => x.Team.Name, x => x.Member.Email)`), which decides from a row no version holds. A
  projection that sets a root's own columns from the root, or from what's counted over its children
  (`s.SetProperty(x => x.Team.Name, x => x.MemberCount > 0 ? "occupied" : "empty")`), is allowed
  (`A_set_based_write_of_a_child_table_is_refused_and_of_a_roots_table_moves_its_version`).
- **`ExecuteUpdate` of a root's table** is allowed and moves that root's `xmin`, so a concurrent edit is stale; in a
  versioned operation it's held to the version the caller saw, and refused on any other root. The audit doesn't name it.
  **`ExecuteDelete` of a root's table** is allowed too, held the same way, and the store's cascade takes its children with
  it: none of them is in the history.
- **A save another interceptor suppressed** fails the operation: what it wrote instead isn't what was held and audited.
- **Raw SQL** (`ExecuteSql`, `SqlQuery`) against a child table moves its root's version, through the child table's
  trigger. Committed before an operation loads the aggregate, it's just loaded; committed after the load and before the
  save, the save finds the root moved, `store.stale` ([concurrency](#concurrency-case-by-case)). In the operation that holds
  the aggregate it moves the version too, so a later save of that root through the unit of work is stale: write an aggregate
  through its root or past the unit of work, and past it last.

## Your choice

- **Child rows or a value.** A part with a constraint of its own (unique, keyed, queried on its own) is a child row; a
  value with none (an address, a set of preferences) is a complex type on the row, cheaper to save and with nothing to
  lock or check. Which one a part is, is the app's.
- **Where the aggregate's boundary is.** What grows to tens of thousands of rows, or what many writers change at once, is
  usually an aggregate of its own referring to the root by its id ([cost](#cost)). No rule can tell where a boundary
  belongs.
- **When a lock is still right.** Rarely: a hot row whose current state must be read for a decision of several steps,
  where many writers contend at once and measured retries cost more than waiting in line. Not a counter: Postgres
  already serializes `update ... set count = count + 1` on the row. When it is, it's raw SQL in an adapter, with the
  columns it names covered by a pipeline test.

## Not here

- [A row-lock LINQ operator (`.ForUpdate()`)](decisions/row-lock-operator.md): a rule across rows on the aggregate that
  holds them, work across workers as one job per item; a lock, when a hot row needs one, as raw SQL in an adapter.
- [What's below a child row (grandchildren)](decisions/grandchild-rows.md): a value on the child's row, or child rows of
  the root.
- [A child's changes read back](decisions/child-changes-read-back.md): `IAggregateHistory` for who and when; what
  changed on each child in `levee_audit_part`, read in SQL.
- [Child rows of an append-only root](decisions/child-rows-of-an-append-only-root.md): a table of their own, append-only.
