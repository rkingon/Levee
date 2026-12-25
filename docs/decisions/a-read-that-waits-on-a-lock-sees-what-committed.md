---
status: open
release: 0.23.0
from: a trial
---

# A read that waits on a lock sees what committed while it waited

Open, with a proposal for 0.24 below. Today an operation that declares only reads runs at repeatable read ([its
decision](a-read-on-one-snapshot.md)), so every statement reads the snapshot its first statement took. That first
statement is Levee's own, as the unit opens, before the handler runs. A read that waits on a lock (another call's send
or refresh of the same thing, held by an advisory lock or a row the write holds) and then reads what that call wrote
sees the snapshot from before it waited, not what committed meanwhile. Taking the lock as the transaction's first
statement doesn't help: Postgres takes a repeatable read's snapshot as that statement starts, before its wait. Asked
for: a read that waits on a lock and then reads what the lock's holder committed. Until it's built, declare such a read
a write (`Effects.Write`) that writes nothing: it runs at read committed, so each statement after the wait sees what
committed before it, and the cost is that it's listed and audited as a write.

**Why:** a read's one snapshot keeps its statements agreeing, so the wait has to end before that snapshot is taken:
before the read's unit opens. Only Levee opens the unit, so only Levee can take the wait there, and to know which lock,
it has to be named on the contract. Naming it there also lets Levee hold the writer's side, which apps hand-roll today:
one at a time per value, as an advisory lock taken in an adapter under a key each app spells its own way. That's the
shape every app converges on for work in flight on one thing (a send under a reference, a refresh of a connection), so
it gets one shape. Levee already does it for itself: a credential is refreshed by one node at a time, and the others
wait. It's for work in flight, never for a rule across rows: that rule is the aggregate's ([a rule across rows, without
a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock)), and [`.ForUpdate()`](row-lock-operator.md) stays
held.

**The shape.** `[OneAtATime("exports.by_batch", Member = nameof(BatchId))]`, named as a quota is: lowercase and dotted,
and shared by every operation that names it, so the write that runs an export, the write that settles it and the read
that finds what it became name one lock. At most one per operation. `Member` is optional; left out, it's one at a time
per scope.

- **On a write**, Levee takes the key exclusively, transaction-scoped, as early as the unit allows: right after its
  scope, pins and role check, before admissions and the handler. It's held to commit or rollback, so two writes naming
  one value run one at a time.
- **On a read**, before the read's unit opens, Levee opens a unit of its own as the read's: scope, membership and parent
  pins, and the role check, at repeatable read, read only, so those checks agree with each other. In that unit it waits
  for the key shared, then commits, which releases the key and discards that unit's snapshot. Only then does it open the
  read's own repeatable-read unit, which runs every check again. Reads never wait on each other, and a read holds
  nothing while it reads. Its shared hold lasts only as long as the wait's own unit, so it delays a later write only
  until that unit commits, never through its handler.

**What it guarantees, exactly.** The read sees every write that held the key when its wait began and then committed. A
holder that rolled back leaves nothing. A write that hadn't taken the key yet (still authorizing or opening its unit),
or that takes it after the read's wait ends, may or may not be in the snapshot, which is consistent either way. The read
stays a read in full: read only, repeatable read, one snapshot, unaudited, retried freely, and an MCP read-only tool
unless it also records ([a read that records a write of its own](a-read-that-records-a-write-of-its-own.md), whose
`Records` decides how it's shown). It holds on the primary its writers commit to. The wait's unit also reads
`pg_is_in_recovery()`, so a waiting read sent to a standby is refused there (`internal`, a bug: its writers commit
elsewhere). And the read's own unit must reach the same target as the wait's (server address, port, start time and
database, as Levee already resolves a target), since a transaction-mode bouncer may hand the second transaction to
another backend. A different target is refused the same way.

**The key.** An int8 advisory key: the first 8 bytes of SHA-256, read big-endian as a signed 64-bit integer, over a
framed, versioned encoding. Each field is its UTF-8 bytes after their length as a 4-byte big-endian unsigned integer.
The fields, in order, are `levee.one_at_a_time/1`, the lock's name, the scope's kind (`partition`, `parent`, `platform`
or `unscoped`), and the full scope key or the parent (empty for platform and unscoped). Then comes the member: a field
`1` followed by its value as Levee writes a quota's member, or a field `0` alone when there's none. A unit test pins
golden vectors, so every process and culture computes one key. Levee computes it from the authorized `WorkScope`; no app
code computes it. So two tenants, and two subscopes of one partition, never wait on each other. The holder isn't part of
it: the lock is the scope's, so sibling holders naming one value wait on each other, and a value a holder must keep to
itself puts the holder in its member. Advisory locks are per database already. What's one value is the app's to say, in
its value object: Levee folds nothing, so a value that's trimmed is a value object whose parse trims.

**Waits are bounded as every lock wait in Levee is.** A call sent from inside another waits at most 5s, or its session's
`lock_timeout` where that's shorter. A call nothing sent waits as its session does, so a deployment that wants a bound
sets the role's `lock_timeout`. Past `lock_timeout`, the call is `store.contention`, transient. `LeveeClient` retries it
within its retry window where the call may be retried (a read, or a write sent with a key), and a job within its
attempts. A wait longer than the client's window is that call's answer, so a writer that holds a key across a slow
vendor call is what sets how long readers wait. A statement's or the driver's own timeout stays `store.unavailable`, as
now.

**No nesting.** While a call holds a key, nothing sent from it may take or wait for any key: not its handler's sends,
not its admissions', not a stream pulled inside it, nothing whose `PartOf` chain reaches it. Such a send is refused
before it runs: inside one call, a send that waits on its own sender would wait forever across two connections, where
Postgres sees no deadlock. Every call takes at most one key, before any lock its handler takes, so no cycle runs through
two of Levee's keys. A cycle through a key and another lock (a membership row a pin holds for share) can still form.
Postgres finds that one and refuses a side, `store.contention`. A cycle through the app's own process, which Postgres
can't see, ends at the nested wait's bound. A waiting read sent under a kept read's fill (a `[Cached]` read, or one kept
across scopes, which reads at read committed) is refused at run time. The refusal leaves the fill unkept, so a handler
that swallows it keeps nothing, and no kept answer is ever filled through a waiting read. A read that sends a waiting
read keeps its own older snapshot: the guarantee is the waiting read's, about its own unit.

**What the catalog and `levee diff` show.** The catalog's JSON and `dotnet levee catalog` list `oneAtATime` with its
name and member. `levee diff` lists a lock added, removed or renamed, never as breaking, since no client sees it. Each
deploy that changes one is a rollout of its own (below), as a renamed quota is.

**The build says.** LEVEE134, "One at a time names a member its input has": `Member` is a `nameof` of the input's
property of a quota member's types, non-nullable. The attribute isn't on a subscription. Its message: "{operation} is
one at a time by {member}, which {why it can't key}. Fix: `[OneAtATime("{name}", Member = nameof(<YourMember>))]` on
{operation}, naming a non-nullable string, Guid, int or long property of {operation}, or a value object written as one."
LEVEE121 adds "a read that waits one at a time isn't `[Cached]`". A startup check refuses operations that name one lock
but key a different member type or a different kind of scope, since they'd never meet. At run time, `SendChecks` entries
cover the nested send and the read under a fill, each with its `Fix:`.

**What it costs.** A waiting read opens two units, the wait's and then its own, and runs its checks in both. Each
waiting call holds a connection while it waits, so many readers behind one slow writer press on the pool, up to the
wait's bound. A caller its admissions refuse may have waited first, since admissions run in the read's own unit. The
keystone holds: the wait is inside the one pipeline, and the read stays safe to retry. It isn't cacheable, because
caching would answer from before the write it waited for.

**Upgrading.** Additive: `OneAtATimeAttribute`, with nothing changed for an operation that doesn't name one. Moving from
an app's own lock has to keep the ordering through a rolling deploy:

1. Writers take Levee's key, then the app's raw key, in that order. Readers are unchanged.
2. Once no old writer runs, readers move from the write workaround to a read with `[OneAtATime]`.
3. Once no old reader runs either, writers drop the raw key. Otherwise an old reader still waiting on the raw key alone
   would pass a new writer that holds only Levee's.

Or make one coordinated cutover with nothing running. Keeping the raw lock inside the new read's handler is too late,
because its snapshot is already taken. A read moved from `Effects.Write` is breaking in `levee diff` wherever the write
kept its answer under a key. Draining what runs doesn't drain what can replay it, so the move waits until no client key
within its lifetime and no process able to resume a step that sent the old write remain, as [a read that records a write
of its own](a-read-that-records-a-write-of-its-own.md) says; otherwise the read goes beside the write, which retires
after that.

**From 0.23's trial (Chassis), with a proposed answer for each:**

- *The reference is trimmed before it's locked.* Answered by the key as proposed: Levee folds nothing, so the member is a
  value object whose parse trims (`EmailReference`), and LEVEE134 admits it as a value object written as a string. Two
  spellings of one reference are one key because the value object makes them one value, never because Levee normalized
  the text.
- *`email.receive` takes the same lock with the reference found inside the mail, not its input.* Proposed, open: a key
  taken in the handler through a port, `IOneAtATime.WaitAsync<TKey>("email.by_reference", reference, ct)`, beside the
  declared `Member` form, for a write alone. It's held exclusively to the write's commit, keyed as the declared form keys
  it (the same name, scope and member encoding), so `email.receive` and `email.send` meet on one reference. Refused, each
  with its `Fix:`, in a read (its snapshot is taken; reopening it would end its one snapshot, so a read declares its
  member), in a call holding a key already (at most one per call, so no cycle runs through two), after the unit has saved
  or row-locked anything, a root a record loads `for update` included (the key comes before any row lock, as the
  declared form's does), and under the nesting rule above. LEVEE134 holds the
  name's literal and the key's type to the declared uses of that name, and the startup check counts it among them.
- *What fits as proposed:* `engine_find_reply` is exactly `[OneAtATime]`: a read declaring the reference as its member
  waits for the send in flight and reads what it committed.

**Not taken:**

- A lock taken as the read's transaction's first statement: the snapshot comes before the wait.
- A session-level shared lock held across the read: it leaks through a pool or a transaction-mode bouncer.
- A barrier on an aggregate root's row: a save locks its roots only as it saves; `for share` is refused in a read-only
  transaction; and it needs row-level security set up in a writable one.
- A nested read sent after a wait in the handler: it works today, but with two connections and every app writing it its
  own way.
- The lock named by an operation type: different operations share one lock.
- A per-operation read committed: [a read on one snapshot](a-read-on-one-snapshot.md) declined it.
- A lock API of the app's own: still raw SQL in an adapter, [held](row-lock-operator.md).

**Tests that would prove it:**

- In `Levee.Analyzers.Tests`, LEVEE134 and LEVEE121's addition each fire and stay quiet.
- `MessageTests` hold each Fix.
- In `Levee.IntegrationTests`, as the least-privilege role:
  - a read started while a write holds the key sees what the write committed;
  - a read behind a rolled-back write sees nothing of it;
  - reads never wait on reads;
  - a write that takes the key after the read's wait may or may not be seen, and the snapshot agrees with itself either
    way;
  - the wait past its bound is `store.contention`;
  - a member the database refuses never waits;
  - two tenants, two subscopes and sibling holders behave as the key says;
  - a write that sends a waiter on any key is refused;
  - a waiting read under a cold fill, and its concurrent followers, are refused and keep nothing;
  - a write holding a key collides with a membership pin held for share, and the deadlock is refused;
  - a waiting read on a standby, or whose read unit reaches another target, is refused;
  - a mixed-version rollout keeps its order through the three steps, an old reader against a new writer included.
- The startup check refuses two operations keying one lock apart.
- Catalog and diff tests cover each change listed above.
