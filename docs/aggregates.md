# Aggregates

## Levee decides

An aggregate is a root and its child rows, versioned as one: any change to a child, added, changed or removed, is a
write of its root's row, so two operations that change the same aggregate can't both commit, wherever in it they
change it. Levee holds that by construction, so a rule across rows (a team keeps a lead) is a method on the root that
concurrent changes can't break, and the app takes no row lock of its own for it. Every shape that would let a part slip
past the root's version is refused when the host starts, and what can only be caught at run time is refused with nothing
written.

What this page says a save does is an integration test, run as the app's least-privilege role against Postgres 16 and
17 (`tests/Levee.IntegrationTests`: `ChildRowTests`, `SquadTests`, `RuleAcrossRowsTests`); what start refuses is a check
of the EF model, needing no database (`ChildRowShapeTests`). `tests/Levee.Cli.Tests/AggregatesPageTests.cs` holds this
page to them: the concurrency table's answers are the data those tests assert, and the code below is quoted from the
sample app, which the same tests run.

## You write

A team and its members, the sample app's (`tests/Sample`). The root is an `IAggregateRoot` that changes only through its
own methods; its members are a read-only view over a private list EF fills through its field
(`tests/Sample/Sample.Domain/Team.cs`):

```csharp
public sealed class Team : IAggregateRoot
{
    private readonly List<Member> _members = [];

    public TeamId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public uint Version { get; private set; }

    public IReadOnlyList<Member> Members => _members;

    public Result<Member> Add(Guid id, string email)
    // ...
    public Result<Unit> Remove(Guid member)
    // ...
    public Result<Unit> StepDown(Guid member)
    // ...
}

public sealed class Member
{
    internal Member(Guid id, TeamId teamId, string tenant, string email)
    // ...
    public Guid Id { get; private set; }

    public TeamId TeamId { get; private set; }

    public string Tenant { get; private set; }

    [Personal]
    public string Email { get; private set; }

    public bool Lead { get; private set; }

    public Standing Standing { get; private set; } = new("member");
    // ...
}
```

The mapping is EF's ordinary one-to-many, in the one shape Levee allows, with Levee's conventions in the context's own
`ConfigureConventions` (`tests/Sample/Sample.Adapters/SampleDbContext.cs`):

```csharp
protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();
// ...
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

`AddLeveeConventions()` maps every root's version, and every child's, to Postgres's `xmin`; auto-includes each child
collection; and leaves a child's `Guid` id the app's (`context.NewId()`), where EF's convention would take a new child
with its id set for one already written. The repository loads a team the plain way, and its members come with it
(`tests/Sample/Sample.Adapters/SampleDbContext.cs`):

```csharp
public Task<Team?> FindAsync(TeamId id, CancellationToken ct) => db.Set<Team>().SingleOrDefaultAsync(t => t.Id == id, ct);
```

A query can still load a team in part (a filtered `Include`, `IgnoreAutoIncludes()`); [that's refused as it
saves](#concurrency-case-by-case).

The schema, as the sample's owner runs it: each table isolated to its scope, and the child held to its root's scope by a
key over the root's id and scope, on top of the model's own key to the root (`tests/Sample/Sample.Adapters/SampleDbContext.cs`):

```csharp
create table {TeamsTable} (id uuid primary key, tenant text not null, name text not null);
{LeveeSchema.Isolation(TeamsTable, "tenant")}
create table {MembersTable} (id uuid primary key, team_id uuid not null references {TeamsTable} (id) on delete cascade, tenant text not null,
  email text not null, lead boolean not null default false, rank text not null, unique (team_id, email));
{LeveeSchema.Isolation(MembersTable, "tenant")}
{LeveeSchema.ChildOf(MembersTable, "team_id", TeamsTable, "id", "tenant")}
```

In a migration the same statements are `migrationBuilder.EnableScopeIsolation("team_members", "tenant")` and
`migrationBuilder.HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant")`, after the tables are created;
`dotnet levee db child team_members team_id teams id tenant` prints the second. `ChildOf` adds a unique key over the
team's id and scope, and a key from the member's team and scope to it, deleted with the team. So no member of one tenant
sits under another tenant's team, for the app's role and the owner alike, and a team that loads loads every member it
has. Before the first operation, a child table without that key (validated, over columns that can't be null), or held by
other policies than its root's, is refused with its fix. A root and child table both shared across scopes
(`ShareAcrossScopes`) need no such key: there's no scope for a row to be in another of.

The unique index is why members are rows. In a JSON column on the team's row, a member list can be indexed as a whole,
but nothing makes one email unique per member within it, so "one membership per email" would be held only by the code
that writes the list. As rows, the database holds it, whatever code wrote the row.

A value with no constraint of its own is a complex type: on a child's row as its columns (`Standing`, its `Rank` column
audited as it changes), or on the root's row, `ComplexProperty`, or `ComplexCollection(...).ToJson()` for a list of them
(an address, a set of preferences). A change to one is a change of the row it's on.

Another aggregate is referred to by its id, never navigated to: a key with no navigation, restricted, so deleting the one
referred to never writes this one. EF still knows the relationship, so a save that adds both inserts the one referred to
first (`tests/Levee.IntegrationTests/ChildRowShapeTests.cs`):

```csharp
e.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
```

A root holding children is keyed by a `Guid` or an integer stored as one (`uuid`, `smallint`, `integer`, `bigint`), or a
typed id over one: the audit names the aggregate by that key. A child is keyed by one column: a `Guid`, an `int`, a
`long`, text, or a typed id over one.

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
   orders it (`order by` the key column, so a text key in its collation). Two saves over the same aggregates never wait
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
(`A_save_writes_its_teams_row_once_whether_or_not_the_team_changed_too`). Each flush is a save of its own and moves the
root's `xmin` again, even within one operation: an `xmin` is opaque, compared for equality and never ordered, and Levee
carries each new one back so the next flush is held to it. A root holding no children runs none of this: EF's own
concurrency check on its row is all it needs.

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
| A member another operation removed after this one read it | `store.stale`, a 409, not transient | Under the lock, the table no longer holds a member this operation tracks | Yes: a fresh call reads it again and succeeds |
| A member another operation changed after this one read it on its own | `store.stale`, a 409, not transient | The member's own `xmin` isn't the one read | Yes: a fresh call reads it again and succeeds |
| The team reloaded (`Entry(team).ReloadAsync()`) after another operation added a member, or its members read before it | `store.stale`, a 409, not transient | A reload moves the root's version, not its collection: each member is noted with the team version it was read under, and these weren't read under the one the team is held to | Yes: a fresh call reads it again and succeeds |
| A partial load: `Include(t => t.Members.Where(...))`, `Take`, `IgnoreAutoIncludes()` and a subset loaded by hand, or a team removed without its members | `internal`, not transient | Under the lock, the table holds rows the context never loaded, though what it holds was read at the version it's held to; a filtered include that happens to load every row passes | No: the same call answers the same |
| Two teams in one save, one loaded whole and one in part | `internal`, not transient | Each team is judged on its own rows, so the whole one doesn't make the other's partial load read as a concurrent change | No: the same call answers the same |
| A disconnected attach: a member read apart and `Attach`ed or `Update`d, given a state by hand, or the team attached again after `ChangeTracker.Clear()` | `internal`, not transient | A member's values are known to be the store's only as a query read them or the operation's own save wrote them | No: the same call answers the same |
| A member changed or added apart from its team (the team not tracked), or moved to another team | `internal`, not transient | No version covers it; a move is a change of two aggregates: remove it from one and add a new one to the other, each through its root | No: the same call answers the same |
| Raw SQL inserts or deletes a member and commits before the operation loads the team | Succeeds | It's just what the team loads | Nothing to retry |
| Raw SQL inserts a member, committing after the operation loads the team and before it saves | `internal`, not transient | Raw SQL moves no version, so under the lock it looks exactly like a partial load; this is the one `internal` a fresh call gets past, and raw writes are outside the guarantee | Yes: a fresh call reads it again and succeeds |
| Raw SQL deletes a member, committing after the operation loads the team and before it saves | `store.stale`, a 409, not transient | A member it tracks is gone | Yes: a fresh call reads it again and succeeds |
| One save changes two teams, another the same two in the opposite order | `store.stale`, a 409, not transient | Within a save, roots are locked in one order, so there's no deadlock: the second waits, then finds the first's commit | Yes: a fresh call reads it again and succeeds |
| Two operations flush the same two teams in opposite orders, one team per flush | `store.contention`, transient | Locks from an earlier flush stay held to the commit; Postgres finds the deadlock and refuses one | Yes: it's transient, so a fresh call succeeds, and `LeveeClient` (a write with an idempotency key, within its budget) or a job (within its attempts) makes it |

## A rule across rows, without a row lock

A team keeps a lead. Two leads step down at once, each from a different member's row. Under read committed, with each
member an aggregate of its own, each operation checks the rule, sees the other lead still there, and writes its own row:
two rows, two versions, no conflict, and the team has no lead. This is write skew, and the usual reach is a lock the app
takes on a row neither operation writes:

```csharp
// Wrong: the rule lives between aggregates, held by a lock on a row neither operation changes
await db.Database.ExecuteSqlAsync($"select 1 from teams where id = {team} for update", ct);
if (!await db.Set<Seat>().AnyAsync(s => s.Team == team && s.Id != seat.Id && s.Lead, ct))
{
    return Error.Conflict("team.lead", "A team keeps a lead.");
}
seat.StepDown();
```

That's raw SQL a renamed column breaks only at run time, and every write of a seat has to remember it. Without it, both
step-downs commit (`Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them`).

The rule is about the team's members, so it belongs to the aggregate that holds them, on every way a lead can leave
(`tests/Sample/Sample.Domain/Team.cs`):

```csharp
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
// ...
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
```

A team starts with no members, so no lead; once it has one, it keeps one
(`A_teams_last_lead_neither_steps_down_nor_is_removed`). Every change to a member is a write of the team's row, so of
two concurrent step-downs the second is `store.stale`, and tried again it reads the first one's result and the rule
refuses it (`A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once`). Levee's own lock on the
team, as it saves, is what makes the second wait; the app takes none.

**Work split across workers** is the other place a lock looks like the answer: a worker claiming a batch
(`select ... limit 100 for update skip locked`) is a queue of the app's own. Oxbow is the queue. A run enqueues one job
per item, each its own operation and transaction changing one aggregate, held to its version, retried on its own, and
spread across workers. The run returns any enqueue's refusal (the access policy's, for the caller), and counts what it
queued (`tests/Levee.IntegrationTests/RuleAcrossRowsTests.cs`):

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

`Unique` skips a job equal to one still to run: the same operation and input, enqueued by the same caller in the same
scope. So two runs before the workers reach them queue each bill once. It says nothing once that job has run: a later
run, or a due query that read before a job committed, queues it again. What stops a bill being issued twice is the state
the job checks, persisted with the bill (`One_job_per_item_issues_each_once_however_often_the_run_runs`). The job's
handler (`tests/Levee.IntegrationTests/RuleAcrossRowsTests.cs`):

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
  (`[personal]`), and its value is never selected. Of a changed row, Postgres's `md5` of its rendering is read instead,
  so a marked column is in the record only when it changed. A key can't be marked, a root's or a child's: the audit names
  rows by their keys, in the clear and append-only, so start refuses one.

`IAggregateHistory.OfAsync(id, ct)` reads who changed the aggregate, when, and through which operation, oldest first, in
the operation's own transaction and scope. A child's change is one of those, since it's the team's. What changed on each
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

A marked column's value is never selected by the membership read or the read-back; of a changed row, only its `md5` is.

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
  change of another aggregate.
- LEVEE004: no `SaveChanges` of the app's own; every save is the unit of work's, so every save runs the lock and the
  membership check above.

### Startup refusals

Start checks the model before the first operation, and refuses each shape one root's version couldn't cover, with its
fix. Each is a case of `ChildRowShapeTests.A_child_row_is_mapped_in_one_shape`, except where named.

| Shape | Why it's refused | Fix |
|---|---|---|
| A grandchild: a child navigating to a row, or a row keyed to a child | Nothing below a child is covered by the root's version | A value of the child is a complex type on its row; a row of its own is a child of the root |
| Another aggregate holding a key to a child | A part has no identity outside its aggregate | Refer to the aggregate by its root's id |
| A many-to-many link, from a root or a child | The join table's rows are covered by no version | The link is a child row holding the other aggregate's id |
| A child split across tables, sharing one, or read from a view, SQL or a function; a root likewise | A child is one row of one table, a root's version one row's | One table of its own, read and written there |
| A child or a root in an inheritance hierarchy | Its rows span tables or types | A class of its own; a variation is a value on its row |
| An owned type (`OwnsMany`, `OwnsOne`), on a root or a child | An entity with a key of its own, kept by EF's own rules | A child row (`HasMany`), or a complex type for a value |
| Two collections of one child type on a root | Which one a row is in is two keys' to say | One collection; a value on the child tells them apart |
| One child type held by two roots | No one root's version covers it | A child type per root, or an aggregate of its own |
| A single entity navigated to from a root | A child is one of a collection; an entity referred to isn't part of the aggregate | Child rows, a complex type, or a reference by id |
| A navigation from a child to anything but its root | What it reaches isn't part of the aggregate | A reference by id |
| A child's own cascade or set-null key | Deleting what it refers to would write this aggregate unversioned | `OnDelete(DeleteBehavior.Restrict)`, no navigation |
| An optional or restricted key to the root, or one to anything but its primary key | A child could outlive its root or be left behind | `.IsRequired()`, deleted with the root |
| A child keyed by more than one column | A child's key is its identity, one column | One id; what's unique within the root is a unique index |
| A root with children keyed by more than one column | A child is held to its root by one id | One id; the rest is values on its row |
| A root with children, or a child, keyed by anything but a `Guid`, `int`, `long`, text or a typed id over one | Every save orders, reads and compares keys alike | One of those |
| A root with children keyed by a column the audit can't name it by: text, or a `Guid` kept as text | Its children's changes would be kept under no aggregate | A `Guid` or integer stored as one; a natural key is a unique index beside it |
| Auto-include turned off | A root could be changed over some of its children | Leave it to `AddLeveeConventions()` |
| A child's version mapped to a column of its own | No write moves it | Leave it on `xmin` |
| A JSON or optional complex type on a child, at any depth | A child's values are its own columns, each audited | A required complex type mapped to columns; a list of them is child rows of the root |
| An entity deleted with a root (a cascade key) that the root doesn't hold, owned or not | A change to it is no change of the root | Hold it from the root, or make it an aggregate referred to by id |
| A root's or a child's key marked `[Secret]` or `[Personal]` | The audit names rows by their keys, in the clear | Key it by an id of its own; mark the value's own column |
| A root with children and no column it may set to itself (an identity key and nothing else) | A child's change must write the root's row | A column of its own, or an id the app makes |
| A root without a version (`AddLeveeConventions()` missing, or its version on another column) | Two changes at once would both commit (`ConcurrencyTests`) | Call `AddLeveeConventions()` in `ConfigureConventions` |
| A save interceptor registered after Levee's | What it changes as the save begins would be written past the version (`ChildRowTests`) | Register it before; one before Levee's is seen like the handler's change |
| A child table without the key to its root's id and scope, or under other policies than its root's | A whole-looking aggregate could be missing rows a policy hid (`ChildRowTests`, before the first operation) | `HoldChildToRoot` and `EnableScopeIsolation`, as the root's |

### Database guarantees

- **One version per aggregate.** The root's `xmin` moves on every save that changes any part of it, and each child's own
  `xmin` says whether it's the row the operation read.
- **The child's scope is the root's.** The key over the root's id and scope (`HoldChildToRoot`) holds for the app's role
  and the owner alike, so a team that loads loads every member it has, and no member sits under another tenant's team.
- **Constraints of the child's own.** A unique index, a key to another aggregate, an index for a query: the database
  holds them, whatever code wrote the row.
- **History is append-only.** `levee_audit_part` takes rows only through `levee_audit_write`, under the operation's
  scope.

### Bypasses

- **`ExecuteUpdate` and `ExecuteDelete` of a child table** are refused as they're compiled, `internal`: they'd move no
  version. So is one through a projection whose setters write a child or name no entity, and one that sets a root from a
  child's value (`s.SetProperty(x => x.Team.Name, x => x.Member.Email)`), which decides from a row no version holds. A
  projection that sets a root's own columns from the root, or from what's counted over its children
  (`s.SetProperty(x => x.Team.Name, x => x.MemberCount > 0 ? "occupied" : "empty")`), is allowed
  (`A_set_based_write_of_a_child_table_is_refused_and_of_a_roots_table_moves_its_version`).
- **`ExecuteUpdate` of a root's table** is allowed and moves that root's `xmin`, so a concurrent edit is stale, but it
  isn't held to the version a caller saw, and the audit doesn't name it. **`ExecuteDelete` of a root's table** is allowed
  too, and the store's cascade takes its children with it: none of them is in the history.
- **A save another interceptor suppressed** fails the operation: what it wrote instead isn't what was held and audited.
- **Raw SQL** (`ExecuteSql`, `SqlQuery`) against a child table runs past the root's version, as LEVEE004 lets SQL of the
  app's own run: a raw update moves only that member's own `xmin`, and a raw insert or delete moves none. Committed before
  an operation loads the aggregate, it's just loaded; committed after the load and before the save, it's found at the
  save's membership check, a raw delete `store.stale` and a raw insert `internal`
  ([concurrency](#concurrency-case-by-case)). Write aggregates through their roots.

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
  columns it names covered by a pipeline test. A row-lock operator (`.ForUpdate()`) is held until an app has that case
  ([decisions](decisions.md#held-the-consumer-changes)).

## Not here

- **Grandchildren.** A child navigates to nothing but its root, and nothing holds a key to a child: a line's notes are a
  value on the line's row, or child rows of the invoice. Held until an app's parts nest with constraints at both levels
  ([decisions](decisions.md#open)).
- **A row-lock operator** (`.ForUpdate()`). Held until an app has the hot-row case above
  ([decisions](decisions.md#held-the-consumer-changes)).
- **A typed answer per property of a child's change.** `IAggregateHistory` answers who, when and through which
  operation; what changed on each child is in `levee_audit_part`, read in SQL, until an app needs it typed
  ([decisions](decisions.md#open)).
- **Raw SQL against a child table, held.** It runs past the root's version; a trigger per child table writing its root's
  row would close it, and waits for an app that needs raw writes of child rows ([decisions](decisions.md#open)).
