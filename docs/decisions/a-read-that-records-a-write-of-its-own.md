---
status: open
release: 0.23.0
from: a trial
---

# A read that records a write of its own

Open, with a proposal for 0.24 below. Today an operation that declares only reads sends nothing that writes: a write its
handler sends is refused before it runs, answered `internal` (`SendsBeyondItsEffects`: what it sends is held to what it
declares), and a write of its own in its read-only unit is `effects.undeclared`. Asked for: a read that records one
write of its own beside what it reads, so an agent's tool that reads a mailbox can mark the connection as needing
reconnecting when the vendor refuses its consent, without declaring the whole tool a write. Until it's built, declare
such an operation a write (`Effects.Write`), or have the write send the marker as an operation of its own before it
answers its error, so the marker outlives the rollback ([a record that outlives its operation's
rollback](../operations.md#a-record-that-outlives-its-operations-rollback)).

**Why:** declared a write, a read gives up everything a read holds: one snapshot, a read-only transaction Postgres holds
it to, no audit, no key kept. And the catalog says it writes when it only notes what it found. Levee already commits a
write apart from a read that stays a read, for itself: a billed send's record and a read's quota count. The proposal
opens that to the app, for a write it names on the contract, sent through the pipeline like any other. What it can't
give back is a read with no effects at all, so the read's catalog entry says which writes it may record. A write inside
the read's own transaction is declined. It would end the read-only access Postgres enforces, bring write conflicts
refused as serialization failures, and roll the marker back with the read.

**The shape.** `Records = [typeof(FlagLinkBroken)]` on a read's `[Operation]` (`Effects` stays `Read`, the default). Its
handler may send the operations it names, and only those. Each one is a call of its own through the pipeline:
authorized, scoped, audited, and committed in a unit of its own on a connection of its own. The read's own unit is
unchanged: repeatable read, read only, one snapshot, and an undeclared write is still `effects.undeclared`. That
snapshot predates the record's commit, so the read's later statements don't see what it recorded; the handler has the
record's answer. A record that committed stays whatever the read answers afterwards, an error included, and that's what
a marker wants: under the write workaround, the read's error rolled the marker back.

**A record is held to what its read saw.** Each type `Records` names is an `IVersionedOperation<TId>` declaring
`Idempotency.Idempotent`. The read loaded the root at version V in its snapshot and sends the record with
`ExpectedVersion = V`, the version it read, as a client sends the version its reader saw. A record whose root moved
meanwhile (a reconsent between the vendor's refusal and the record) is refused `store.stale` as the root is loaded or
written, and nothing of it commits. That works only if the root a record edits is the one whose version moves with what
the read observed: the connection whose consent a reconsent replaces, not a row beside it. A repeat at the same version
leaves the same state. So a read with records can still be retried freely: a retry reads again, and a record it sends
again is held the same way. A record's staleness can surface late in its handler, so nothing that commits on its own may
happen while an operation runs as a record. That holds transitively, through everything it sends and everything those
send: no write, no recording read, no billed send or keyed vendor action. Only reads that record nothing, and provider
calls that bill nothing, run under it. Levee's own metering is the one exception: a read under a record that declares a
quota is counted as any read's count is, on a connection apart, and stays counted whatever the record comes to, as a
read's count always does. And it creates no job or process in 0.24: enqueued work would commit with the record, but
nothing dedupes it across a retried read's records. An append-only record (a fresh id each call) isn't a record, since
every retry would add another; it stays an operation of its own, sent from a write. A record's failure, or a commit
whose answer was lost, reaches the read's handler as any send's result does (`store.stale`, `store.contention`,
`store.unavailable`, `internal`). Whether the read then answers its own result or the record's error is the handler's
choice.

**A record runs as the read's caller, in the read's scope.** It's sent as the same principal instance, and its scope
must resolve to exactly the read's `WorkScope`: key, unscoped or platform, parent, holder or every holder. Anything else
is refused before it runs. So a record can't be the `SystemPrincipal` helper of the outliving-record pattern, can't
reach another holder or scope, and can't switch principals where a delivery forbids it. A recording read sent from
another recording read is held the same way: same principal, same scope, so no chain moves a record somewhere its first
read couldn't reach. The access policy grants the record's `Access` to the caller like any call's. A `Holders.Any`
record is sent only from a `Holders.Any` read, and a platform record only from a platform read: the scope rule already
holds both. The record's own catalog entry, which the read's links to, says what it is; run as a record, it does nothing
beyond its own unit, as above.

**Read-only splits in two.** `ReadOnly` keeps meaning the operation's own transaction: repeatable read, read only, not
audited, no answer kept under a key. A new `Pure` (read only, no `Records`) means "has no effects", and each gate that
admits only reads moves to it:

- a check's sends;
- a caller held to a parent;
- a consent's calls;
- a delivery's reads;
- inbound reads and polls;
- `[Cached]`;
- the route method rule;
- MCP's hints;
- the HTTP catalog's `readOnly`.

So a check (an access policy, an admission) never sends a recording read (`CheckSendsEffects`), and neither does a
subscription, a consent or a caller held to a parent.

**Sends of sends.** `Sender.Exceeds` learns `Records`. A read sends a write only if it names that write's type. A read
that sends a recording read names each of that read's records too, since what it sends is what it does, transitively. An
operation that declares `Write` sends a recording read freely. One that declares `External` alone doesn't, since the
read's records are writes. A record is never answered from a ledger. It isn't kept under a process step's key or as a
keyed write's child by its place, since a retry may observe another root or a newer version, and a position would answer
it what an earlier observation recorded. Each send runs again, held by its version and its idempotency. A key the sender
supplies (`Dispatcher.SendAsync(..., key, ...)`) is refused when the operation is sent as a record, while the same
operation sent on its own keeps its keyed behavior. Through a read, Levee walks up to the nearest keyed write, as it
walks to a parent's turn, for the holds that reach a write's sends: under an alone once-send a record is refused
(`AloneSendsWrite`), and under a job's discard too (`DiscardSendsWrite`). Sent as the run's principal inside a process
step, a record enlists in the attempt's fence, so a superseded attempt commits none of it. A recording read sent under a
kept read's fill (a `[Cached]` read, or one kept across scopes) is refused at run time, since the fill would keep an
answer whose record is a write. The refusal leaves the fill unkept, so a handler that swallows it keeps nothing either.

**Beside `[OneAtATime]`.** A read may declare both. The wait comes before the read's own unit, as [a read that waits on
a lock](a-read-that-waits-on-a-lock-sees-what-committed.md) says, and `Records` decides how the read is shown
everywhere: not read-only.

**What the catalog and `levee diff` show.** The catalog's JSON and `dotnet levee catalog` list `records` beside the
effects: the names of the operations it records, as the catalog names any operation. The HTTP catalog says `readOnly:
false` for a recording read, with `effects: read` and `records`, so a consumer that ignores `records` sees it as not
read-only. MCP gives it a write's conservative hints: `readOnlyHint: false`, `destructiveHint: true` and
`idempotentHint: false`. The same arguments sent again may find another root, or a newer version, and record again. An
app's route that maps it is held to the write rule: no GET, no HEAD, no route open to every method. In `levee diff`:

- a read that gains a record is breaking: the published "reads only" ends, and an agent that runs read-only tools
  unasked, or a GET, relied on it;
- a record removed isn't breaking;
- a write moved to a read that records is breaking only where the write kept its answer under a key
  (`CatalogDiff.Kept`): a key sent before the deploy and retried after it runs the read again. It isn't breaking by
  `LessSafe`, which ranks a read below a recording read below a write.

**The build says** (holes in braces are what the diagnostic names). LEVEE132, "A read records only idempotent, versioned
writes it names": each `Records` type is an operation that declares exactly `Effects.Write` and `Idempotency.Idempotent`
and is an `IVersionedOperation<TId>`, and isn't `Destructive`, `Level = Parent`, a subscription or `Holders.Consent`.
Its message: "{record} is recorded by {read}, and a read's record is an idempotent write held to the version the read
saw: {what's missing}. Fix: on {record}'s `[Operation]`, set `Effects = Effects.Write` and `Idempotency =
Idempotency.Idempotent`, and make {record} an `IVersionedOperation<YourRootId>`; or send {record} from a write."
LEVEE133, "Records is a read's": refused on an operation that declares `Write` (it sends writes already) or `External`
alone (it isn't a read), on a subscription, on `Holders.Consent` (it sends nothing), and at `Level = Parent`: there a
record in the read's scope would be a write at the parent's own level sent from inside another call, which is already
refused. Its message, per what it refused: on a write, "{operation} declares Records and Effects.Write, and a write
sends the writes it does already. Fix: take Records off {operation}'s `[Operation]`."; on `External` alone, "{operation}
declares Records and Effects.External, which writes nothing of the platform's. Fix: on {operation}'s `[Operation]`, set
`Effects = Effects.External | Effects.Write` and take Records off."; on a subscription, `Holders.Consent` or `Level =
Parent`, "{operation} declares Records, and {why it can't}. Fix: take Records off {operation}'s `[Operation]`, and send
the write from a write." LEVEE121 adds "a read that records isn't `[Cached]`". The catalog's construction refuses each
of these at start too, a module's operations included. At run time, a `SendChecks` entry: "{read} is a read and sends
{write}, which writes, and {read} doesn't name it. Fix: add `Records = [typeof({write's type})]` to {read}'s
`[Operation]`, or send {write} from a write." Another refuses a record, or a recording read sent from one, as another
principal or in another scope, and a third refuses a write a record sends.

**What it costs.** While a read records, it holds two connections. Each committed record is audited and moves its
partition's generation, dropping the partition's kept reads, whether or not it changed a row. A subscription hears a
record only where the record raises a change signal, and an internal record publishes no webhook. A record's audit names
the read's caller, and the trace links the two where there's an activity; the read itself is still unaudited. A retried
read may record again, idempotently, and a job or a process runs it at least once. The keystone shifts: "a read has no
effects" becomes "a read's effects are the idempotent, versioned writes its catalog entry names". One pipeline still
holds, since every record is a call through it. A recording read is no longer cacheable, nor what an agent may run
unasked. The counterweight is today's workaround: these reads are declared writes, with no read-only transaction and no
one snapshot at all.

**Upgrading.** Additive: `OperationAttribute.Records` and `OperationDescriptor.Pure`, with nothing changed for an
operation that doesn't name records. A consumer moves its reads from `Effects.Write` to the default read with `Records`.
It splits the marker into an operation of its own, versioned on the root it marks. It moves only once nothing can replay
the old write: no client key within its lifetime, and no process that sent it still able to resume a step. Otherwise it
adds the read beside the write and retires the write after that.

**From 0.23's trial (Chassis), with a proposed answer for each:**

- *The reconnect mark is sent as the system; the proposal sends a record as the read's own caller.* Proposed: decline
  another principal. A record is the read's caller's write: run as the system, any read a caller may run would write as
  the platform, past what the caller's access grants, and the audit would name the system for what an agent observed. The
  mark becomes the agent's, granted by the access policy as any call's `Access` is. A mark that mustn't be the caller's
  stays the outliving record sent from a write ([a record that outlives its operation's
  rollback](../operations.md#a-record-that-outlives-its-operations-rollback)). Left open beside it: the mark as Levee's
  own on a vendor's consent refusal, since the consent is Levee's to know; a decision of its own if it's taken.
- *The mark is fenced by the consent's generation, not the row's version, so `ExpectedVersion` makes a correct mark stale
  when the row moves for something else.* Proposed: no new fence API. A record may be held to the inputs it observed
  instead of the root's version: the root's model names them as a recompute's are (`e.HasInputs("consent", c => new {
  c.ConsentGeneration })`) and the record carries their fingerprint as `ReadInputs`, which the read took with what it read
  ([a recompute held to the inputs it read](a-recompute-held-to-the-inputs-it-read.md)). What that decision lacks for a
  record is the order: a recompute's inputs are compared after its last save, on a root it only reads, where a record
  edits the root that holds them. So a record held to inputs loads its root `for update` and compares the named inputs as
  stored there with its fingerprint before its own edit runs; the row lock holds them through its commit. A record that
  also declares `[OneAtATime]` takes its key first, as every write does, so its row lock never comes before a key. A version moved
  by anything else isn't stale; a reconsent is `store.stale`, and nothing of the record commits. LEVEE132 admits a record
  that's an `IVersionedOperation<TId>` or carries `ReadInputs` for its root's named inputs. Tests: a rename committed
  between the read and the mark leaves both; a reconsent there makes the mark stale and writes nothing.
- *`find_sent_email` is sent from a write that already holds the reference's lock, so a record that takes that lock waits
  out its timeout.* Proposed: records follow [`[OneAtATime]`'s nesting rule](a-read-that-waits-on-a-lock-sees-what-committed.md):
  a record, or a recording read, that would take or wait for any key while a call it's sent from holds one is refused
  before it runs, with a `Fix:` to send the write itself from the write holding the lock, which may send writes already.
  A record in its sender's transaction is declined: the sender's rollback would take the record with it, the case
  `Records` is for.
- *A usage report under a record.* Settled: a recorded meter's report ([Usage an adapter
  meters](../providers.md#usage-an-adapter-meters)) commits beside a record whatever the record comes to, stale
  included, as a read's quota count does: what the vendor counted is spent. It's Levee's own metering, the one exception
  to nothing committing on its own under a record.

**Declined:**

- A write in the read's own transaction: no longer read-only access Postgres enforces, write conflicts refused as
  serialization failures, and the marker rolled back with the read.
- A read at read committed, per operation: [a read on one snapshot](a-read-on-one-snapshot.md) declined it.
- An `External` record: a vendor action keyed by nothing the read carries; a read that acts on the world outside isn't a
  read.
- Records on a subscription: not in 0.24.
- A recovery that settles what an uncertain act became: it writes the settlement, so it's a write, and the catalog is
  right to say so (held).

**Tests that would prove it:**

- In `Levee.Analyzers.Tests`, LEVEE132, LEVEE133 and LEVEE121's addition each fire and stay quiet.
- `MessageTests` hold each Fix.
- In `Levee.IntegrationTests`, as the least-privilege role:
  - a record commits when its read then fails;
  - a write the read doesn't name is refused;
  - a read that sends a recording read without naming its records is refused;
  - a reconsent between the read and its record makes the record stale and writes nothing;
  - a concurrent retry, and a lost answer retried, leave one state;
  - a retry that finds another root, or a newer version, records anew, never answered an earlier record's result;
  - a record as another principal or in another scope is refused;
  - a record that sends a write, a recording read or a billed send, at any depth, is refused;
  - a record that enqueues a job is refused, and a lost answer retried commits no job;
  - a key supplied with a record is refused, and the same operation sent on its own with one keeps its key;
  - a superseded process attempt commits no record;
  - a recording read is refused from a check, from a fill and under a discard.
- Catalog and diff tests cover each change listed above, and the MCP hints and HTTP catalog fields are asserted.
