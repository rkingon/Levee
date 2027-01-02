# Jobs & processes

## Levee decides

Work that follows a write is a job, enqueued in the write's own transaction, so it's queued exactly when the write
commits: an outbox with no window to lose it, and no table or loop of the app's own. A job is an operation run later,
through the same pipeline as a request, and work that runs for minutes is a process whose every step is an operation that
commits on its own.

## You write

The handler writes and enqueues, in one transaction:

<!-- snippet: post-note -->
```csharp
internal sealed class PostNoteHandler(INotes notes, IJobs jobs, IChangeSignals signals) : IOperationHandler<PostNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(PostNote operation, OperationContext context, CancellationToken ct)
    {
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        // Queued in this transaction: if the note rolls back, so does the job. The send id is made here, where the mail is
        // decided: followers hear of a note once, so the note names it.
        var queued = await jobs.EnqueueAsync(new NotifyFollowers(note.Id, note.Tenant, SendId: $"note-posted:{note.Id}"), new JobOptions(Queue: "mail"), ct);
        if (!queued.IsSuccess)
        {
            return queued.Error;
        }
        // Delivered to watchers when this commits, never if it rolls back.
        await signals.RaiseAsync("notes.changed", note.Id.ToString(), ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
```
<!-- end-snippet -->

The job is an operation like any other, declared for being run again:

<!-- snippet: job-operation -->
```csharp
// Run as a job, at least once: what it does outside the platform is held to a key the vendor answers once.
[Operation("notes.notify_followers", "member", Summary = "Mails a new note to the tenant's followers.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record NotifyFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Where the app composes, Oxbow joins the operation's transaction and `IJobs` goes on top, and some process works every
queue the app's jobs name ([Which process works which queue](#which-process-works-which-queue)).

## Committed together

The handler enqueues before it returns, in its operation's transaction, and answers the access policy's refusal as its
own:

<!-- snippet: job-enqueue -->
```csharp
// Queued in this transaction: if the note rolls back, so does the job. The send id is made here, where the mail is
// decided: followers hear of a note once, so the note names it.
var queued = await jobs.EnqueueAsync(new NotifyFollowers(note.Id, note.Tenant, SendId: $"note-posted:{note.Id}"), new JobOptions(Queue: "mail"), ct);
if (!queued.IsSuccess)
{
    return queued.Error;
}
```
<!-- end-snippet -->

The note and its job commit together. If the transaction rolls back, neither is saved; if the process dies right after
the commit, the job is already in Postgres for a worker to take. The commit guarantees the job is durably queued; its run,
its retries and the mail's delivery come after. Publishing an integration event is the same shape: the event is the job.

`JobOptions` says when and where: `RunAt`, `Queue` (`default` when none), `MaxAttempts`, and `Unique`, which skips the
insert while an equal job is still to run (the same operation and input, enqueued by the same caller in the same scope).
`Enqueued.Duplicate` says it was skipped. `Unique` says nothing once the equal job has run, so what must happen once is
held by the state the job checks, not by the queue.

Write a job as an operation enqueued through `IJobs`, the only way app code reaches the queue: Oxbow's client reads and
changes any tenant's jobs as the jobs role, so holding it fails the build (LEVEE018), and the app's role inserts none of
the app's own job kinds. An app's own Oxbow job kind is a periodic one Oxbow's elected node enqueues, and its worker is
Oxbow's, not an operation: running it gets no authorization, scope or audit, and it reaches the app only by sending an
operation as a principal it makes, as [the nightly run's worker](#scheduled-work) does.

**Held:** Oxbow's client in app code fails the build
([LEVEE018](rules.md#levee018-data-is-reached-only-through-the-operations-unit-of-work)), and so does `IJobs` in a check
([LEVEE117](rules.md#levee117-a-check-decides-it-doesnt-act)); an enqueue outside a running handler, or of an operation
declaring `Idempotency.None`, is thrown ([Run-time checks](reference/run-time-checks.md#jobs)); Postgres inserts the row
in the operation's transaction, held to its caller and scope. **You decide:** the operation the job runs, and its
`JobOptions`: `RunAt`, `Queue`, `MaxAttempts`, `Unique`.

## An operation as a job

- **Authorized as the caller, at enqueue:** the access policy decides then, and the scope it was authorized in is stored
  with the job; a refusal is `EnqueueAsync`'s result. When the job runs, the dispatcher authorizes and admits it again,
  as it does any call.
- **Run for whoever enqueued it**, as a `JobPrincipal`, in the scope stored. An `IJobPrincipals` turns that subject back
  into the app's own principal; one restored as another subject, or a caller-scoped job whose caller is now scoped
  elsewhere, is cancelled rather than moved. A member's job (`job.Member`) runs only restored as a member principal, so
  an app whose members enqueue registers one in Composition (`services.AddScoped<IJobPrincipals, JobMembers>()`);
  without it, their jobs and processes are cancelled. `dotnet levee new` writes the one its member needs, `JobPrincipals`
  beside the access policy (`job.Member ? new Member(job.Subject) : job`), with its tests; an app with more principals
  grows it as these docs' app does:

<!-- snippet: job-principals -->
```csharp
// A member's job, or a process a member started, runs as that member as they are now, held to their membership; the
// platform's own runs as itself.
internal sealed class JobMembers : IJobPrincipals
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
        ValueTask.FromResult<Principal>(job switch
        {
            { Member: true } => new Person(job.Subject), // held to their memberships as they are now
            { System: false, Scope: { Length: > 0 } tenant } => new Member(job.Subject, tenant),
            _ => job,
        });
}
```
<!-- end-snippet -->

- **Held to its holder.** An agent's job (an `IHeldPrincipal`'s, [a holder inside a scope](postgres.md#a-holder-inside-a-scope))
  carries its holder as `job.Holder`, a process the holder it was started in, and runs holding exactly that: a restore
  handing back a principal holding another, or one where the job holds none, cancels it, so an app with agents restores
  them holding `job.Holder` (or returns the job itself). Its target, its process's steps, its discard and its cancel are
  held by holder as by scope; a process isn't started from an operation reaching every holder. Upgrade every process that
  works a queue before any producer enqueues a held job: a worker from before reads no holder, and runs it holding none.

- **At least once.** An operation declaring `Idempotency.None` can't be enqueued, nor a subscription (a job answers once),
  and a job is held to the same on every delivery: one whose operation has since come to declare either is cancelled,
  never run. An input carrying a `[Secret]` anywhere is refused unless jobs seal their inputs
  (`AddLeveeJobs(sealSecrets: true)` with Oxbow's `AddArgsEncryption`, over a Data Protection key ring every node
  shares). Sealed, a unique job's key is a keyed hash of its input, so sealing takes `ArgsEncryptionOptions.UniqueKeySecret`
  too: 32 random bytes or more, the same on every node, a `[Secret]` of a settings record
  (`AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(settings.UniqueKeySecret))`). Every process is
  sealed once jobs seal, so a process started `Unique` needs it; the Host refuses to start without it.
- **Failures:** a transient one ([Failures](failures.md#every-kind-of-failure) says which) is retried with Oxbow's
  backoff, or after the failure's own `RetryAfter` (a vendor's rate limit); anything else cancels the job. Its writes in the platform rolled back, and what it
  did outside is harmless to repeat: an operation that acts outside the platform (`Effects.External`) is `Idempotent`
  (LEVEE105). A recompute held to the version of a root it read (`IReadVersionedOperation<TId>`), whose root moved since,
  is `store.stale`, not transient: it's cancelled, or ends with its discard, and the job the newer write enqueued is the
  one that lands ([Aggregates](aggregates.md#a-write-held-to-a-root-it-only-read)).
- **A vendor's send carries a key from the input,** so every delivery sends the same one and the vendor answers it once
  ([Vendor calls](providers.md#every-action-is-sent-again)):

<!-- snippet: job-handler -->
```csharp
internal sealed class NotifyFollowersHandler(INoteViews views, IMailer mailer) : IOperationHandler<NotifyFollowers, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NotifyFollowers operation, OperationContext context, CancellationToken ct)
    {
        if (await views.FindAsync(operation.NoteId, ct) is not { } note)
        {
            return Unit.Value;
        }
        // The send id is the job's input, so every delivery of this job sends the same one.
        return await mailer.SendAsync(new Mail(operation.Tenant, "A new note", note.Text), operation.SendId, ct);
    }
}
```
<!-- end-snippet -->

- **Interrupted is not failed.** A job stopped mid-handler (a shutdown, a crash, a lost lease) runs again: that's
  at-least-once delivery, and nothing can tell whether a vendor call it made went through. Through `Levee.Http` the
  repeat is one the vendor answers once; an effect of another kind (mail over SMTP) is the operation's to hold.
- **What it sends, it does:** an operation its handler sends declares no effect the job's operation doesn't, and nothing
  that may not run again, so a job retried for what it declares never repeats what mustn't be.
- **Traced:** its span links to the operation that enqueued it ([Telemetry](telemetry.md#jobs-and-processes)).
- **Read strictly by whichever worker runs it:** a member a worker doesn't know is refused and the job cancelled. In a
  rolling deploy, upgrade every process that works a queue before any producer writes a new member into an operation's
  input, even one with a default.

**Held:** a job runs as its enqueuer restored now and is authorized and admitted again; one whose member isn't restored as
a member, or whose row names another enqueuer, isn't run ([Run-time checks](reference/run-time-checks.md#jobs)); an
`Effects.External` operation is `Idempotent`
([LEVEE105](rules.md#levee105-operations-with-effects-declare-their-idempotency)), and what a job keeps is in the
contract language ([LEVEE115](rules.md#levee115-what-a-job-keeps-is-in-the-contract-language)). **You decide:** the
`IJobPrincipals` turning a stored subject into the app's principal, whether jobs seal their inputs, and each vendor
send's key.

### Work across workers

A batch is one job per item, never a worker claiming rows (`for update skip locked`): each item is its own operation and
transaction, changing one aggregate, retried on its own, and the job's handler checks what's persisted before it acts,
since `Unique` only skips a job still to run. [Aggregates](aggregates.md#a-rule-across-rows-without-a-row-lock) has the
shape, with the test that holds it. A batch over every row of a large table is enqueued a page at a time
([A backfill, a page at a time](#a-backfill-a-page-at-a-time)).

### Work a client connected to an organization queues

A client a member connected to a whole organization ([Sign-in](sign-in.md#a-whole-organization)) enqueues as the member,
into the project its call runs in, and the job is held as the client's calls are: it carries the organization and the client,
a kind of its own (`levee_operation_parent`), and runs restored as the member (the app's `IJobPrincipals`, as for any
member's job), held in its own unit of work to the member's membership of the organization then, the project's organization
then, their roles and the words consented. A project moved away, the membership ended or a role lowered before it runs
cancels it, its write never made; its audit names the member and the client. A restorer handing back a caller held to a
parent, or a delegate of another consent, cancels it too. The queue's guard admits the kind only from a transaction under
that organization's consent, and no other kind from one, so the organization is never dropped on the way in.

Refused, with the call that asked (`scope.parent`): an operation declaring a discard, or carrying a secret, enqueued through
it, and a process started through it: none would keep the organization as it ran. Revoking the consent doesn't cancel what
it already queued, as for a client consented in one partition. A worker of a release before 0.33 has no worker for the kind
and never runs it, but it can spend its attempts and discard it: run every worker on 0.33 before the Host takes whole
organizations, and retry a discarded one as staff once they are ([From 0.32 to 0.33](deploying.md#from-032-to-033)).

## A job's deadline

`JobOptions.Deadline` is the latest time Levee hands a send of the job's to a vendor. A run that starts past it doesn't
run the operation; and in its handler, an action that changes the vendor (`Acts.Idempotently`, `Acts.ByKey`) is checked
against it before its billed record is opened and again before each attempt is handed to the transport, after any
backoff and on a resend after a refused credential. Past it, the send is answered `job.deadline_passed`, never transient:
nothing is sent, and a billed send whose record had committed keeps it, as one that never reached the wire. A read is
sent whatever the time. A job past its deadline is cancelled with it, or ended with its discard where its operation
declares one (below).

<!-- snippet: job-deadline -->
```csharp
internal sealed class ScheduleReminderHandler(IReminders reminders, IJobs jobs) : IOperationHandler<ScheduleReminder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ScheduleReminder operation, OperationContext context, CancellationToken ct)
    {
        if (await reminders.FindAsync(operation.NoteId, ct) is not null)
        {
            return Unit.Value;
        }
        // A reminder that lands after the morning is no reminder: past the deadline, nothing more of it reaches the vendor.
        var morning = new DateTimeOffset(context.Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1).AddHours(8);
        var queued = await jobs.EnqueueAsync(new RemindFollowers(operation.NoteId, operation.Tenant, SendId: $"note-reminder:{operation.NoteId}"),
            new JobOptions(RunAt: morning, Queue: "mail", MaxAttempts: 5) { Deadline = morning.AddHours(2) }, ct);
        if (!queued.IsSuccess)
        {
            return queued.Error;
        }
        reminders.Add(Reminder.Schedule(operation.NoteId, operation.Tenant, queued.Value.JobId));
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

`OperationContext.Deadline` carries it to the handler, and to what the handler sends. It's an operation's job's alone:
a process's steps each commit on their own, so `IJobs.StartAsync` with a deadline is refused. It isn't part of what
`Unique` compares: an equal job still to run keeps its own. A worker from before 0.0.1-alpha.6.6 ignores a deadline,
so every process that works a queue is upgraded before any producer sets one.

**Held:** past the deadline the job isn't run and `Levee.Http` sends nothing that changes the vendor
(`job.deadline_passed`, never transient); a process started with one is thrown
([Run-time checks](reference/run-time-checks.md#jobs)). **You decide:** when the send stops being worth making.

## A job's timeout

Oxbow signals a run's cancellation token at its `JobTimeout`, a minute unless the node says otherwise, for every job the
node works. Work that takes longer (a search, a report, a year's summary) takes its own, `JobOptions.Timeout`, on
`IJobs.StartAsync` or `IJobs.EnqueueAsync`, rather than every job of the node being given an hour:

<!-- snippet: job-timeout -->
```csharp
internal sealed class ReviewYearHandler(IJobs jobs) : IOperationHandler<ReviewYear, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReviewYear operation, OperationContext context, CancellationToken ct)
    {
        // A year of notes takes minutes to summarize: the run is held to its own half hour, not the node's minute.
        await jobs.StartAsync(new YearDue(operation.Tenant, operation.Year), new JobOptions(MaxAttempts: 3, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

A step that computes for minutes without sending tells the queue it's alive (`context.HeartbeatAsync(ct)`), so the
rescuer doesn't take a run that's still working:

<!-- snippet: job-heartbeat -->
```csharp
internal sealed class ReviewTheYear : IProcess<YearDue>
{
    public async Task RunAsync(YearDue due, ProcessContext context, CancellationToken ct)
    {
        var notes = await context.StepAsync("read the notes", t => context.SendAsync(new ListNotes(due.Tenant), t), ct);
        if (!notes.IsSuccess)
        {
            Fail(notes.Error, context);
        }
        // Minutes of work that sends nothing: it tells the queue it's alive as it goes, so a live run isn't rescued.
        var review = await context.StepAsync("summarize the year", async t =>
        {
            var text = new StringBuilder();
            foreach (var (note, i) in notes.Value.Select((n, i) => (n, i)))
            {
                if (i % 1000 == 0)
                {
                    await context.HeartbeatAsync(t);
                }
                text.AppendLine(note.Text);
            }
            return Result<string>.Success(text.ToString());
        }, ct);
        if (!review.IsSuccess)
        {
            Fail(review.Error, context);
        }
        var year = due.Year.ToString(CultureInfo.InvariantCulture);
        var mailed = await context.StepAsync("mail the review",
            t => context.SendAsync(new MailDigest(due.Tenant, $"Your {year}", review.Value, SendId: $"review:{due.Tenant}:{year}"), t), ct);
        if (!mailed.IsSuccess)
        {
            Fail(mailed.Error, context);
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
```
<!-- end-snippet -->

- **Finite:** a millisecond up to `JobOptions.MaxTimeout` (a little under fifty days, what a timer takes); anything else
  is refused as it's asked. A job with none is held to the node's `JobTimeout`, which may be infinite. A stored one
  outside that range (a row written by hand or by another writer) is read as none, and logged once per job.
- **Cancellation, not a kill:** the token is signalled; a run that ignores it and returns still completes. One that ends
  on it has failed its attempt, retried until its attempts run out.
- **The rescuer** takes a run it finds still running from a node that may have died: one that never heartbeat once both
  its timeout and Oxbow's `RescueStuckJobsAfter` (an hour by default) have passed; one that heartbeat once
  `RescueStuckJobsAfter` passes with no heartbeat, whatever its timeout. A step heartbeats as it starts and never again
  on its own, a long step ([A step that runs for minutes](#a-step-that-runs-for-minutes)) as it runs; a heartbeat never
  extends the timeout. A rescued run's writes are refused from then on, as
  [a superseded run's](#steps) are.
- **Sealed jobs:** the rescuer reads the timeout from the job's sealed input, so a node that may lead maintenance needs
  the key ring every node shares; one without it holds the job to the node's `JobTimeout`.
- **Not part of what `Unique` compares:** an equal job still to run keeps its own.

A worker from before 0.0.1-alpha.6.8 ignores a timeout and holds the job to the node's: upgrade every process that works
a queue, and every one that may lead maintenance, before a producer sets one.

**Held:** a timeout that isn't a millisecond up to `JobOptions.MaxTimeout` is thrown as it's asked
([Run-time checks](reference/run-time-checks.md#jobs)); the run's token is signalled at it, and a rescued run's writes are
refused. Nothing refuses the node's `JobTimeout` raised for every job instead. **You decide:** each job's or process's
timeout, and where a step that sends nothing heartbeats.

## A job cancelled by a write

A write that makes a job pointless (a newer request superseding it, an undo, a stop) cancels it in its own transaction:
`IJobs.CancelAsync` with the id its enqueue answered, kept by what the write changes, never taken from the caller:

<!-- snippet: job-cancel -->
```csharp
internal sealed class CallOffReminderHandler(IReminders reminders, IJobs jobs) : IOperationHandler<CallOffReminder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CallOffReminder operation, OperationContext context, CancellationToken ct)
    {
        if (await reminders.FindAsync(operation.NoteId, ct) is not { CalledOff: false } reminder)
        {
            return Unit.Value;
        }
        // The job the reminder kept, cancelled with this write: if the write rolls back, the reminder still goes out.
        await jobs.CancelAsync(reminder.Job, ct);
        reminder.CallOff();
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

- **Committed with the write:** nothing of the cancel is seen until the write commits, and nothing at all if it rolls
  back. Only the handler of a write (`Effects.Write`) cancels, as only it enqueues: one declaring `Effects.External` alone
  does neither.
- **Held to its scope:** a write cancels the jobs of its own scope, as each was authorized when it was enqueued or
  started (an operation scoped by its input, where its input points; the platform's job enqueued from a tenant's write,
  in that tenant); the platform's write cancels any. A job of no one's scope, or of the platform's, is the platform's to
  cancel. Another scope's job answers `None`, as one that doesn't exist.
- **`Waiting`:** it hadn't started, or was waiting to run again after an attempt that failed (a process, after a
  snooze): it doesn't run again, and the cancel sends no discard of its own.
- **`Running`:** once the write commits, the run's cancellation token is signalled on whichever node runs it. A run that
  ends on it is cancelled, or discarded if it was its last attempt, and a declared discard is sent as for any end Oxbow
  decided (`JobEnd.Abandoned`); the cancel is cooperative, so a run that finishes anyway, its work done before it heard,
  completes. A run holding a write of its own open (a job
  whose operation declares a discard, for its whole run; a process, for each write it sends) is cancelled once that
  write ends: the cancel waits for it, so work that runs for minutes is [a long step](#a-step-that-runs-for-minutes),
  which holds no write open and is cancelled at once.
- **`None`:** it ended, it's gone, or it isn't this scope's.

A worker from before 0.11.0 can run again a job a rescue let go before its cancel committed: upgrade every process that
works a queue before a write cancels.

**Held:** a cancel outside a running handler, or from an operation that declares no write, is thrown
([Run-time checks](reference/run-time-checks.md#jobs)); Postgres commits it with the write and holds it to the jobs of
the write's scope. Nothing refuses an id taken from the caller: the scope bounds it. **You decide:** which write makes the
job pointless, and where it keeps the id its enqueue answered.

## A job that ends unfinished

A job that doesn't succeed ends when its attempts are spent on a failure that may pass, at a refusal that won't, or at
its deadline. What the app does then (a message marked failed, a hold released) is a write, recorded once for that end:
its operation declares it with `IDiscardedAs<TDiscard>`, and Levee records the end and sends the discard. The app writes
no catch in the handler and no sweep over stuck rows.

<!-- snippet: job-discard -->
```csharp
// Run as a job until its attempts or its deadline run out; then the tenant is told, once, that its followers weren't.
[Operation("notes.remind_followers", "member", Summary = "Mails the tenant's followers a reminder of a note.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RemindFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation,
    IDiscardedAs<RecordReminderFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    // Made from the input and the end's codes, once: what's recorded is what every delivery sends.
    public RecordReminderFailed Discarded(JobDiscarded discarded) =>
        new(NoteId, Tenant, discarded.End, discarded.ErrorCode, discarded.MayHaveReached);
}

[Operation("notes.record_reminder_failed", "member", Summary = "Records that a note's reminder didn't go out.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordReminderFailed(Guid NoteId, string Tenant, JobEnd End, string Code, bool MayHaveReached) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: job-discard-handler -->
```csharp
// Sent once for the end Levee recorded, in the job's scope as its caller: it writes, and sends nothing to a vendor.
internal sealed class RecordReminderFailedHandler(INotes notes) : IOperationHandler<RecordReminderFailed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordReminderFailed operation, OperationContext context, CancellationToken ct)
    {
        var told = operation.MayHaveReached ? "may have been mailed" : "wasn't mailed";
        await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, $"The reminder {told} ({operation.End}, {operation.Code}).", context.Now), ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

- **One record per job.** The job's end is a row of Levee's, by its job alone. Its success is recorded in its
  operation's own unit of work, under its attempt's lock, as it commits: a run that finds it (Oxbow running the job
  again after a crash) completes the job and runs nothing. Otherwise the run that ends it records the end once, under
  the same lock, and a success committed first stands.
- **Decided once, then delivered.** `JobDiscarded` is frozen as the end is recorded: why (`JobEnd`), the last failure's
  code and kind (codes, never a message), how many attempts ran, and whether a billed send of the job's may have reached
  its vendor (one with no outcome, or one handed to the wire, its credential not refused) or an effect it did once may
  have acted (its marker landed, or pending once handed over). The discard is made from it
  and the job's input once, kept (sealed where jobs seal) and sent as the job's caller in the scope the job was
  authorized in; its unit records it delivered as it commits, so a run that finds it delivered sends nothing.
- **A refusal is final.** A discard refused for good (the access policy, an admission, a refusal of its handler's, or
  a bug) is recorded refused and logged at error; one that fails for now waits and is sent again, using no attempt. A
  caller the app's `IJobPrincipals` no longer restores as who enqueued it is refused with no code of the app's run, and
  so is a discard whose input points at another scope than its job's.
- **Nothing is stranded.** A pending end whose job was cancelled or pruned before its discard went out is delivered by
  Levee's own periodic settling, and an end is swept once it's settled and its job's row is gone. Settling runs wherever
  the schema keeps ends, whatever the catalog declares now.
- **A declaration changed is no fresh start.** A job queued with a discard its operation no longer declares (removed, or
  another in its place) keeps the end recorded for it and isn't run past it; a pending one is refused
  `job.discard_undeclared` and logged at error, nothing sent. With none recorded, it runs as a job without one.
- **Levee's alone.** The ends are reached through Levee's functions, in the job's run under its attempt's lock, the
  discard's own unit, or a transaction of Levee's bookkeeping that runs no app code: an operation's SQL, a platform
  one's included, reads and writes none ([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits) refuses it
  at build). A run's refusal is held to its attempt, so a superseded run's loses to its rescuer's end.
- **Its effect is its unit's.** A discard writes in the platform and nothing else: an operation it sends that writes, a
  billed send, and an action that changes a vendor are refused, so its record covers all it did.
- **What isn't Levee's.** Oxbow ends a few jobs with no run of Levee's deciding: a cancel through its client (which no
  app code holds, LEVEE018), a scheduler's unique-key conflict, and the few attempts it keeps past the app's for runs
  that crash, spent (repeated crashes, a database outage). Each is logged, and its discard sent through Oxbow's own
  hook, best-effort, under the same record: not guaranteed.

A process ends the same way, declared on its input, which is what its job stores and what its discard is made from:

<!-- snippet: process-discard -->
```csharp
// Started from the tenant's own operation, so its end is recorded in the tenant, as the member who asked: once its attempts are
// spent, the tenant is told once that its review didn't go out, or may have.
internal sealed record YearDue(string Tenant, int Year) : IDiscardedAs<RecordReviewFailed>
{
    public RecordReviewFailed Discarded(JobDiscarded discarded) => new(Tenant, Year, discarded.End, discarded.ErrorCode, discarded.MayHaveReached);
}

internal sealed class RecordReviewFailedHandler(INotes notes) : IOperationHandler<RecordReviewFailed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordReviewFailed operation, OperationContext context, CancellationToken ct)
    {
        var told = operation.MayHaveReached ? "may have been mailed" : "wasn't mailed";
        await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, $"The review of {operation.Year} {told} ({operation.End}, {operation.Code}).", context.Now), ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

Its run returning records its success, under its attempt's lock, as its caller in the scope it was started in; its last
attempt failing (a snooze is no attempt, and a superseded attempt's end is its rescuer's), or its caller no longer restored
(or no longer able to open that scope as it returns, a member removed meanwhile), records the end once and sends the
discard, in that scope. The discard may be any scope kind, since a process runs where it was started, and is held there as
it's sent, so a process started from more than one scope kind declares a discard each of them can run. A process started
before 0.9.0 has no discard.

`MayHaveReached` is true when the run of the job (or of a process, any of its steps) may have reached a vendor with a send
that acts there: a billed send it began, unless the vendor refused its credential; an effect done once that landed, or was
handed over and never settled; or an unbilled send that changes the vendor's state (`Acts.ByKey`, `Acts.Idempotently`,
through a provider or a tenant's endpoint), marked on the job as it's handed to the wire, whatever came back, a 4xx
included. An unbilled read never sets it, nor a send Levee refused before the wire (a deadline passed, a credential that won't open).
The mark commits beside the run, before the send leaves, so a crash after it still counts.

A job enqueued before 0.0.1-alpha.6.6 has no discard. A job's end needs `LeveeSchema.Upgrade` and the grants run again
([Postgres](postgres.md)); until both have, a Host whose jobs' operations declare a discard doesn't start. A job a vendor's
delivery enqueued keeps the delivery's binding in its end, so a discard settled later is held where the delivery was
([Processed as the connection](inbound.md#processed-as-the-connection)): a schema from before 0.11.0 keeps none, and
stops such a Host as it starts until it's upgraded. A worker from
before it ignores a discard, finishing or cancelling such a job with no end recorded and none sent, so every process
that works a queue is upgraded before any producer enqueues one.

**Held:** a discard is an internal write of its job's scope kind
([LEVEE123](rules.md#levee123-a-jobs-discard-is-an-internal-write-of-its-jobs-scope)), checked again as the Host starts
([Startup checks](reference/startup-checks.md#jobs)); a discard that sends a write is thrown
([Run-time checks](reference/run-time-checks.md#jobs)); Postgres records each end once, through Levee's functions alone.
**You decide:** whether a job's operation or a process's input declares a discard, and what its write records.

## An effect done once

A job runs at least once, so what it does outside the platform runs again after a crash or a lost answer. A vendor's
action through `Levee.Http` is held by its kind ([Vendor calls](providers.md#every-action-is-sent-again)); an effect
outside it (a printer's SDK, a message over SMTP) is held by `IExternalEffects.OnceAsync`, from the handler of an
operation declaring `Effects.External`, under the send id the deciding operation made:

<!-- snippet: effect-once -->
```csharp
// The printer's SDK holds a print to no key: a marker of Levee's does. A run that finds it may have printed asks the
// printer's log, which the maker documents as complete, and prints again only where it says none.
internal sealed class PrintReceiptHandler(IExternalEffects effects, IReceiptPrinter printer) : IOperationHandler<PrintReceipt, Unit>
{
    public Task<Result<Unit>> HandleAsync(PrintReceipt operation, OperationContext context, CancellationToken ct) =>
        effects.OnceAsync("receipts.print", operation.SendId,
            c => printer.PrintAsync(operation.Tenant, operation.OrderId, operation.SendId, c),
            async c => (await printer.PrintedAsync(operation.SendId, c)).Map(printed => printed switch
            {
                true => Landing.Of(Unit.Value),
                false => Landing<Unit>.Absent,
                null => Landing<Unit>.Unknown,
            }), ct);
}
```
<!-- end-snippet -->

Its marker commits before the act runs, in a transaction of its own, as an `Acts.Once` action's does, and ends landed
when the act succeeds. A run that finds it landed answers success and does nothing; one that finds another run holding
it answers `effect.in_flight`. An act that failed, or a run that stopped mid-act, may have acted: the next run runs the
read, acting again only where it answers `Landing<Unit>.Absent`. Without a read, or where it answers `Unknown`, the run
answers `effect.may_have_acted`, never retried. Its way out is one of two: the job ends, and its discard
([above](#a-job-that-ends-unfinished)) is told `MayHaveReached`; or an operator lists the markers still pending
(`IExternalEffects.PendingAsync`, from a platform operation) and settles one as the vendor's side says
(`SettleAsync(marker, landed, ct)`, from a platform write, so it's audited), and the next run does nothing or acts.
The act runs under a token cancelled at its lease, five minutes; it's refused from a discard and past the job's
deadline. A marker ended is kept 30 days, then swept with the expired keys, once its job's end is recorded.

**Held:** `OnceAsync` outside an External operation's handler, from a discard, or from a marker's read is thrown, and so
is a marker settled outside a platform write ([Run-time checks](reference/run-time-checks.md#jobs)); the marker commits
before the act runs. **You decide:** the effect's name, the send id the deciding operation makes, and the read that says
whether it landed.

## Long-running work

An operation is one transaction, so work that runs for minutes isn't one operation. It's a process: an
`IProcess<TInput>` in Application, started by an operation and run as a job, outside any transaction. Each step is an
operation it sends, as the caller that started it and in the scope it was started in, so each commits on its own and
nothing is held open while it waits. What changes anything, in the platform or at a vendor, is an operation it sends:
a vendor's send is an `Effects.External` operation's, never the process's own. So `IJobs.StartAsync` answers the job it
inserted (`Enqueued`), not a `Result` as `EnqueueAsync` does: starting asks the access policy nothing, since what it may do is
decided as each step is sent.

<!-- snippet: process -->
```csharp
// Its input is stored with the job and read back on every run: beside the process, in the contract language (LEVEE115).
internal sealed record DigestDue(string Tenant, DateOnly Day);

internal sealed class SendDigest : IProcess<DigestDue>
{
    public async Task RunAsync(DigestDue due, ProcessContext context, CancellationToken ct)
    {
        // The input carries its day, and what was done for it is recorded by tenant and day: a second run for a day already
        // sent (an operator's rerun, a second nightly job) stops here.
        var sent = await context.SendAsync(new DigestSent(due.Tenant, due.Day), ct);
        if (!sent.IsSuccess)
        {
            Fail(sent.Error, context);
        }
        if (sent.Value)
        {
            return;
        }
        // Each step is recorded once it succeeds: a later run (a retry, a snooze, a rescue) gets it back, not done again.
        var notes = await context.StepAsync("read the notes", t => context.SendAsync(new ListNotes(due.Tenant), t), ct);
        if (!notes.IsSuccess)
        {
            Fail(notes.Error, context);
        }
        // The send id names the tenant and day, written the same on every worker whatever its culture: the vendor answers a
        // repeat of this send once.
        var day = due.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var digest = new MailDigest(due.Tenant, $"Notes for {day}", string.Join("\n", notes.Value.Select(n => n.Text)), SendId: $"digest:{due.Tenant}:{day}");
        var mailed = await context.StepAsync("mail the digest", t => context.SendAsync(digest, t), ct);
        if (!mailed.IsSuccess)
        {
            Fail(mailed.Error, context);
        }
        var recorded = await context.StepAsync("record the digest",
            t => context.SendAsync(new RecordDigest(due.Tenant, due.Day, notes.Value.Count), t), ct);
        if (!recorded.IsSuccess)
        {
            Fail(recorded.Error, context);
        }
    }

    // A process that returns has completed, so a failure never falls through: an unavailable store or vendor comes back
    // later (a snooze uses no attempt); anything else fails the run, retried until its attempts run out.
    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
```
<!-- end-snippet -->

The mail is an operation of its own, whose handler hands `SendId` to the mail port
([Vendor calls](providers.md#every-action-is-sent-again)):

<!-- snippet: process-mail -->
```csharp
// A keyed vendor action is sent only from an External operation's handler, so the process's mail is one.
[Operation("digests.mail", "member", Summary = "Mails a tenant its digest for a day.", Internal = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record MailDigest(string Tenant, string Subject, string Body, string SendId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

A run that's retried, or that snoozes (`context.Snooze(delay)`), starts again from the top. A process that returns has
completed, so a failure never falls through: an unavailable store or vendor snoozes, and anything else (a refusal, a
bug) throws, failing the run, which is retried until its attempts (`MaxAttempts`) run out. A snooze isn't an attempt, so
snoozing on a failure that won't pass (a caller who lost access) would come back forever; and `context.Attempt` doesn't
say where a process is: its steps and what its operations committed do.

**Held:** each process input has one process
([LEVEE112](rules.md#levee112-every-process-input-has-one-process)), in the contract language
([LEVEE115](rules.md#levee115-what-a-job-keeps-is-in-the-contract-language)); a process with none registered, one started
from an operation declaring no write, and one sending what may not run again are thrown ([Run-time checks](reference/run-time-checks.md#jobs),
[a process's send](reference/run-time-checks.md#process-sends-unrepeatable));
a superseded run's writes are refused under its attempt's lock. **You decide:** the steps and their names, the guard a
rerun stops at, and which failure snoozes.

### Steps

`context.StepAsync(name, run, ct)` records a step's result under its name once it succeeds; every later run (after a
failed attempt, a snooze, a rescue) gets the recorded result back instead of running it again.

- **A step answers a `Result`.** Only a success is recorded; a failure is answered as it is, and the next run tries the
  step again.
- **A step's writes run once.** Each write a step sends (through its context, or a helper handed its principal) is kept
  under a key Levee makes of the process, the step and what the write is: its input, read as a value (`1.0` is `1.00`, an
  instant at UTC, a null member left out), and the scope it runs in. A run that ends after the write committed but before
  the step was recorded (a crash, a failure, a snooze, a rescue, or Oxbow running the job again) is answered what it
  committed, and its handler doesn't run again, whatever order the rerun sends in. A rerun that sends another value sends
  another write, so what a step sends is made of what's recorded (the input, earlier steps' results). The same write sent
  twice in one run of a step is refused before its handler runs. The key is kept while the job's row is in Oxbow's
  table, in any state, and swept once it's gone. A write sent outside a step gets no step key and runs on every run.
- **Commands still carry their intent.** A command that names what it's for (a digest carries its day, a renewal its
  period) is harmless to apply again, and the same intent arrives by other routes than a rerun: a second job, a
  double-click, an operator's rerun.
- **A vendor's send is an operation the step sends,** declaring `Effects.External`; a keyed action called from the step
  itself, outside any operation, is thrown before anything is sent. Its key comes from the process's input, written the
  same whatever the worker's culture: a run that ends before the operation commits runs its handler again, and the vendor
  answers the repeat once.
- **It sends only what may run again.** An operation a process sends (from a step, its context, or a helper it hands the
  principal to) declaring `Idempotency.None` is a bug, answered `internal` before its handler runs.
- **Names identify results.** Name a step for what it does, unique in the process; renaming it runs it again.
- **Results travel on the contract wire**, kept with the job, and are never null (LEVEE115). A result whose type declares
  a `[Secret]` is refused before the step acts, unless jobs seal their inputs, which seals step results too. A write a
  step sends whose input carries one is keyed by the seal's keyed hash, so two that differ only in the secret stay two
  and its key is no digest to try values against; unsealed, it's refused before its handler runs.
- **A superseded run can't write.** An attempt that outlives its timeout or heartbeat can be rescued while it still runs.
  Every write a process sends takes its attempt's lock first, in the write's own transaction (through a function of the
  owner's, which holds it to the process's own caller and scope, so the app's role reads no job), so a run the rescuer
  has taken over rolls back and ends there. A read takes no lock.

A process started in a scope (or in none) stays there: every step runs in that scope, whatever the step declares, even
where the access policy would let its caller elsewhere, and its principal handed to anything else that sends is held to
it too. One the platform started may act in any scope. Its input is stored by its type's name, so renaming the type
strands runs still queued; a stored name resolves only to the input of a registered process, and anything else is
cancelled, never loaded. The catalog publishes what each process keeps, its input and each step's result, and `dotnet levee diff`
holds them across a deploy a run outlives ([What's in it](clients.md#whats-in-it)).

Levee needs Oxbow's schema version 4, whose functions its own SQL inserts, cancels and retries a job through. A fresh
installation gets it from `dotnet levee db schema --jobs`; an older one from `LeveeJobsSchema.Create()`, which the Tool
runs every deploy and which applies Oxbow's migrations past the version installed, then the grants again
([From 0.26 to 0.27](deploying.md#from-026-to-027)). A step's keys need `LeveeSchema.Upgrade` from alpha.5, which names Oxbow's
job table for their sweep ([Postgres](postgres.md)); until it's run, a step's write is refused before its handler runs.

### A step that runs for minutes

Work outside the platform that runs for minutes (a CLI the platform runs, a build, a model's loop) is a port marked
`[Port(RunsLong = true)]`, called from a long step: `context.LongStepAsync<TPort, T>(name, run, ct)`, `run` handed the
port and the step's token. It's a step as `StepAsync` is (recorded once it succeeds, its result read back on every later
run, a write it sends keyed by it), and what it changes in the platform is still an operation a step sends.

<!-- snippet: long-step-port -->
```csharp
// A build runs for minutes on a CLI, outside the platform: called only from a process's long step, with its token.
[Port(RunsLong = true)]
public interface IBuilds
{
    Task<Result<BuildOutcome>> BuildAsync(string repository, string commit, CancellationToken ct);
}

public sealed record BuildOutcome(string Artifact);
```
<!-- end-snippet -->

<!-- snippet: long-step -->
```csharp
internal sealed record ReleaseDue(string Tenant, string Repository, string Commit, Guid Note);

internal sealed class ShipRelease : IProcess<ReleaseDue>
{
    public async Task RunAsync(ReleaseDue due, ProcessContext context, CancellationToken ct)
    {
        // Outside any transaction, its adapter the step's own, the run kept alive as it goes and the CLI cancelled with it.
        // Recorded once it succeeds: a later run (a snooze, a rescue) gets the artifact back without building again.
        var built = await context.LongStepAsync<IBuilds, BuildOutcome>("build",
            (builds, t) => builds.BuildAsync(due.Repository, due.Commit, t), ct);
        if (!built.IsSuccess)
        {
            Fail(built.Error, context);
        }
        // What it changes in the platform is still an operation it sends.
        var noted = await context.StepAsync("note the release",
            t => context.SendAsync(new PostNote(due.Note, due.Tenant, $"Released {built.Value.Artifact}"), t), ct);
        if (!noted.IsSuccess)
        {
            Fail(noted.Error, context);
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
```
<!-- end-snippet -->

The adapter runs the work, and stops it on the step's token:

<!-- snippet: long-step-adapter -->
```csharp
// The CLI lives as long as the step: cancelled with the run, its whole tree is killed and reaped before the step ends.
[Adapter]
internal sealed class CliBuilds : IBuilds
{
    public async Task<Result<BuildOutcome>> BuildAsync(string repository, string commit, CancellationToken ct)
    {
        using var build = new Process
        {
            StartInfo = new ProcessStartInfo("make", ["release", $"REPOSITORY={repository}", $"COMMIT={commit}"]) { RedirectStandardOutput = true },
        };
        build.Start();
        try
        {
            var artifact = await build.StandardOutput.ReadToEndAsync(ct);
            await build.WaitForExitAsync(ct);
            return build.ExitCode == 0
                ? new BuildOutcome(artifact.Trim())
                : Error.Unavailable("builds.failed", $"make release exited {build.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            build.Kill(entireProcessTree: true);
            await build.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
```
<!-- end-snippet -->

- **Outside any transaction.** The step resolves the port's adapter in a scope of its own, for the step alone, and
  disposes it as the step ends: no operation's unit of work is open while it runs, and nothing else reaches the adapter
  (LEVEE142). Started where an operation's call runs (a handler handed the context), it's refused before it acts.
- **Kept alive.** It tells the queue the run is alive as it goes, as often as Oxbow writes a heartbeat (a tenth of
  `RescueStuckJobsAfter`, at most every 30 seconds), from before its adapter is made until after it's disposed. A node
  that dies mid-step stops telling it, and the rescuer takes the run once `RescueStuckJobsAfter` passes.
- **Cancelled with the run.** Its token is the run's, linked with the one the process passes: the run's timeout
  (`JobOptions.Timeout`, which a long step doesn't extend: give the run one that outlasts it), the node's shutdown and
  the run's cancellation reach the port, which takes the token and is passed the one it was handed (LEVEE142).
- **Run again, maybe twice at once.** A run that ends before the step's result is recorded runs it again. A rescued run
  may run it while the first, on a node that lost touch but still runs, does too, and either's result may be the one
  recorded. A write either sends is keyed and its attempt's lock refuses the superseded one's, but what the port does
  outside isn't: key it (a build's commit, a machine's name) or make it harmless to do twice.
- **Its result carries no secret.** What a long step answers is kept with its job, sealed process or not; a result
  declaring a `[Secret]` is refused (LEVEE144). A credential its adapter needs is handed to the adapter, never answered
  to the process ([Handed to what isn't HTTP](connections.md#handed-to-what-isnt-http)), and a result that carries it is
  refused before it's recorded.

**Held:** a port that runs long is called only from a long step, with its token
([LEVEE142](rules.md#levee142-a-port-that-runs-long-is-called-only-from-a-long-step)), through an adapter of the step's
own ([LEVEE143](rules.md#levee143-a-long-step-calls-a-port-marked-to-run-long-through-an-adapter-of-its-own)), and answers
no secret ([LEVEE144](rules.md#levee144-a-long-steps-result-carries-no-secret)); one started inside an operation's call,
or calling a port not marked, is thrown ([Run-time checks](reference/run-time-checks.md#jobs)). **You decide:** what the
port does, keyed or harmless to do twice, and a run's timeout that outlasts it.

#### A billed send from a long step

A vendor call that runs for minutes and bills (a model's loop, a render) is what a long step is for, and its adapter
sends a billed read as a handler's does ([A send the vendor bills for](providers.md#a-send-the-vendor-bills-for)). Its
record names the process (its input's type) and the process's caller, in the scope the run is held to, and the job where
the process's end is recorded, so a discard says it may have reached its vendor. It's written in a short transaction of
its own, opened as the process's caller, which first takes the run's hold (its attempt's lock, a held socket's claim)
as every write of the run does: a run a rescuer has taken records nothing and sends nothing. The connection its outcome
is written through is reached first, so a send whose outcome couldn't be closed never leaves; the outcome is closed
however the send ends, the step's end and a cancellation included. The send ends with the step, whatever token the adapter passed.

Only the step's own adapter, while the step runs, sends one: a task it left running, work detached from it, and an access
policy's or an admission's code are refused as any send outside an operation is. `Billed` is apart from what an action
does: an action that changes the vendor's state is still sent only from an operation that declares `Effects.External`,
so from a long step it's a billed read alone ([decision](decisions/a-billed-send-from-a-long-step.md)).

## Scheduled work

A nightly run is an Oxbow periodic job, never a `BackgroundService` loop: a loop runs on every node, and Oxbow's elected
node enqueues each run once. Named, its run times are persisted, so a failover neither skips nor repeats one and its
history survives a change of schedule.

<!-- snippet: periodic-job -->
```csharp
// Composed where the worker works its queue, as the jobs role: Oxbow's elected node enqueues each run under the name it persists, onto
// "default", which this process works. The run's day is taken as it's enqueued and stored with it, so a retry after
// midnight still works the same day.
public static IOxbowBuilder AddNightlyDigests(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment,
    TimeProvider time) =>
    services.AddLeveeOxbow(_ => LeveeDataSource.Create(configuration, environment, "jobs"), o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
            o.AddPeriodicJob("nightly-digests", PeriodicSchedule.Cron("0 2 * * *"),
                () => new NightlyDigests(DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime)));
        })
        .AddLeveeJobs()
        .AddWorker<NightlyDigests, NightlyDigestsWorker>();
```
<!-- end-snippet -->

Its worker is Oxbow's own, outside the pipeline, so it sends an operation as the system, where the app composes, which
makes the principal (LEVEE021):

<!-- snippet: periodic-worker -->
```csharp
[JobKind("nightly_digests")]
internal sealed record NightlyDigests(DateOnly Day) : IJobArgs;

internal sealed class NightlyDigestsWorker(Dispatcher dispatcher) : IWorker<NightlyDigests>
{
    private static readonly SystemPrincipal Nightly = new("nightly-digests");

    public async Task WorkAsync(Job<NightlyDigests> job, CancellationToken ct)
    {
        var started = await dispatcher.SendAsync(new StartNightlyDigests(job.Args.Day), Nightly, ct);
        if (!started.IsSuccess)
        {
            throw new InvalidOperationException(started.Error.Message); // Oxbow retries the run
        }
    }
}
```
<!-- end-snippet -->

The run's day is in its job's input, taken as the run is enqueued, so a retry after midnight still works that day.
The operation is `Internal`, so no client can send it, and `Platform`, to see every tenant. It starts a process per
tenant and day, so each tenant's run retries and resumes on its own:

<!-- snippet: process-start -->
```csharp
internal sealed class StartNightlyDigestsHandler(ITenants tenants, IJobs jobs) : IOperationHandler<StartNightlyDigests, int>
{
    public async Task<Result<int>> HandleAsync(StartNightlyDigests operation, OperationContext context, CancellationToken ct)
    {
        var started = 0;
        foreach (var tenant in await tenants.ListAsync(ct))
        {
            // One process per tenant and day, each retried and resumed on its own. Unique skips one still queued; one already
            // done is stopped by its guard.
            var digest = await jobs.StartAsync(new DigestDue(tenant.Key, operation.Day), new JobOptions(MaxAttempts: 5, Unique: true), ct);
            started += digest.Duplicate ? 0 : 1;
        }
        return started;
    }
}
```
<!-- end-snippet -->

`Unique` skips a process still to run, and nothing once it has: another run for the same day (a retry of the nightly
run after some of its processes finished, a run started by hand) starts it again. The guard each process checks first,
its digest recorded for that tenant and day, stops it there.

It lists tenants, which an operation reads at once. A run over every row of a large table (every note, every
campaign) walks it a page at a time instead ([A backfill, a page at a time](#a-backfill-a-page-at-a-time)).

**Held:** the worker's principal is made where the app composes
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)), and Oxbow's elected node
enqueues each named run once. Nothing refuses a `BackgroundService` loop, which runs on every node. **You decide:** the
schedule and its name, the operation the worker sends, and its `SystemPrincipal`.

## A backfill, a page at a time

Recomputing or migrating every row (a new engine's estimate for every campaign, a value filled in) is one job per row,
on a queue of its own, enqueued a page at a time by a process. One operation that reads every row holds one transaction
open over all of them and queues them all at once; a loop outside a step queues them again on every rerun.
`context.EachPageAsync` walks the rows a page at a time, each page a step sending an operation of the app's, and answers
how many jobs the pages queued:

<!-- snippet: backfill-process -->
```csharp
internal sealed record EstimateBackfillDue(int Engine, int Policy);

internal sealed class EstimateBackfill : IProcess<EstimateBackfillDue>
{
    public async Task RunAsync(EstimateBackfillDue due, ProcessContext context, CancellationToken ct)
    {
        // Each page a step: a run that ends between pages resumes at the next, and a page's jobs are queued once.
        var queued = await context.EachPageAsync("stale campaigns", Guid.Empty, after => new QueueStaleEstimates(after, due.Engine, due.Policy), ct);
        if (!queued.IsSuccess)
        {
            if (queued.Error.Kind == ErrorKind.Unavailable)
            {
                context.Snooze(queued.Error.RetryAfter ?? TimeSpan.FromMinutes(5));
            }
            throw new InvalidOperationException($"{queued.Error.Code}: {queued.Error.Message}");
        }
    }
}
```
<!-- end-snippet -->

The page is a write of the app's. It reads the roots past the cursor in a stable order (keyset: by id, never an offset),
enqueues one job per root in its own transaction, and answers how many it queued, the cursor past its last root, and
whether it was the last page, as a record of its own implementing `IPageQueued<TCursor>`:

<!-- snippet: backfill-page-operation -->
```csharp
// One page of the walk: what it read past the cursor, queued. Its answer is the app's record, recorded as the step's result.
[Operation("campaigns.queue_stale_estimates", "system", Summary = "Queues the recompute of a page of campaigns whose estimate isn't current.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record QueueStaleEstimates(Guid After, int Engine, int Policy) : IOperation<EstimatesQueued>;

public sealed record EstimatesQueued(int Queued, Guid Next, bool Done) : IPageQueued<Guid>;
```
<!-- end-snippet -->

<!-- snippet: backfill-page -->
```csharp
internal sealed class QueueStaleEstimatesHandler(IEstimates estimates, IJobs jobs) : IOperationHandler<QueueStaleEstimates, EstimatesQueued>
{
    private const int Page = 500;

    public async Task<Result<EstimatesQueued>> HandleAsync(QueueStaleEstimates operation, OperationContext context, CancellationToken ct)
    {
        // Keyset: past the cursor, by id, so a page reads only its own rows and one transaction holds no more than a page.
        var stale = await estimates.StaleAsync(operation.After, operation.Engine, operation.Policy, Page, ct);
        var queued = 0;
        foreach (var campaign in stale)
        {
            // One job per campaign, the same recompute its own writes start, for its inputs as they are, on the backfill's queue,
            // whose workers set the pace. Unique skips one still queued or running.
            var started = await jobs.StartAsync(new EstimateDue(campaign.Id.Value, campaign.Tenant, Inputs: null, operation.Engine, operation.Policy),
                new JobOptions(Queue: "backfill", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
            queued += started.Duplicate ? 0 : 1;
        }
        return new EstimatesQueued(queued, stale.Count == 0 ? operation.After : stale[^1].Id.Value, Done: stale.Count < Page);
    }
}
```
<!-- end-snippet -->

A platform operation starts the walk, as the nightly run's does, so its pages read every tenant's rows; each job a page
queues acts in its root's tenant, through operations scoped to it. A tenant's own process walks the same way, its pages
reading only the tenant's rows (`A_tenants_own_backfill_reads_and_queues_only_its_own_roots`):

<!-- snippet: backfill-start -->
```csharp
internal sealed class StartEstimateBackfillHandler(IJobs jobs) : IOperationHandler<StartEstimateBackfill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartEstimateBackfill operation, OperationContext context, CancellationToken ct)
    {
        // One walk per engine and policy: started again while it's queued or running, it's skipped. Each run resumes at its
        // next page, so its timeout is a run's, not the whole walk's; it needs at least one page.
        await jobs.StartAsync(new EstimateBackfillDue(EstimateEngine.Version, EstimateEngine.Policy),
            new JobOptions(MaxAttempts: 10, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

- **Each page is a step,** named for the walk and its number (`stale campaigns:1`, `stale campaigns:2`, ...), so a run
  that ends between pages (a crash, a rescue, a timeout, a snooze) resumes at its next page: those done are answered from
  their records, and one whose write committed before its step was recorded is answered what it committed, so no page's
  jobs are queued twice (`A_run_that_dies_after_a_page_committed_resumes_at_the_next_and_queues_none_twice`). Renaming
  the walk walks again from the start, and no other step of the process is named as its pages are.
- **A page's input is the same on every run.** Its write is kept under its input, so a run that resumes sends the page
  it sent before only if the factory makes the same input from the cursor: a value of the clock's or the deploy's (a time,
  `EstimateEngine.Version`) goes in the process's input, read from there (`due.Engine`), never taken in the factory.
- **A page that fails** is answered as its failure, and no later page is sent: the process snoozes on one that may pass and
  fails on anything else, as on any step's failure. A page that isn't done and doesn't move its cursor is a bug, thrown before the
  same page is read again.
- **Done is the page's to say.** A job a page queues is `Unique`, so a walk started again while its jobs wait queues
  nothing new; once they've run, `Unique` says nothing, so a page reads only the rows still to do (here, campaigns with
  no estimate of this engine and policy), and a walk run again after its jobs ran queues nothing
  (`A_backfill_run_again_queues_nothing_new_while_its_jobs_wait_or_once_theyve_run`).
- **The rate is the queue's.** The walk queues as fast as it reads; the jobs run as fast as their queue lets them:
  `QueueOptions.MaxWorkers` is how many a node works at once (`A_queue_with_one_worker_runs_one_recompute_at_a_time`), and
  Oxbow's `QueueOptions.RateLimit`, the same on every node, how many start per period across them all. A queue of its own
  keeps the backlog off the queue the app's own writes enqueue on:

<!-- snippet: backfill-queues -->
```csharp
// A campaign's own recompute and the backfill's, each on a queue of its own, so a backlog of a million never holds up the campaign
// whose inputs just changed. The backfill's pace is its queue's: two at a time on each node, and no more than two a second
// across them all, whatever the walk queued.
public static void WorkEstimates(this OxbowOptions o)
{
    o.Queues["estimates"] = new QueueOptions { MaxWorkers = 4 };
    o.Queues["backfill"] = new QueueOptions { MaxWorkers = 2, RateLimit = new RateLimit(120, TimeSpan.FromMinutes(1)) };
}
```
<!-- end-snippet -->

- **The timeout is a run's.** `JobOptions.Timeout` bounds one run of the walk, not the walk: a run that times out spends
  an attempt, and the next resumes at its next page. Give it long enough for the walk, and never less than one page, or no
  run gets past it; and the attempts (`MaxAttempts`) for the runs it may take.
- **Nothing waits on the backlog.** A page doesn't wait for the queue to drain before the next: the app's role sees only
  the jobs its own transaction enqueued, so no page can read the queue's depth, and a page bounds each transaction; the
  queue's workers and its rate bound the work ([its decision](decisions/a-backfill-a-page-at-a-time.md)).
- **Cost:** one transaction per page, a read and an insert per root; a run that resumes reads each finished page's record
  again, one query a page, before it goes on.

[A value derived from an aggregate](derived.md) puts the backfill together with a job's timeout and a write held to the
root it read.

**Held:** each page is a step, so a rerun queues no page's jobs twice; a page that isn't done and doesn't move its
cursor is thrown before it's read again ([Run-time checks](reference/run-time-checks.md#jobs)). **You decide:** the
page's size and order, the queue it fills and that queue's rate, and the walk's timeout and attempts.

## Which process works which queue

Every process registers every worker through the shared composition; each chooses only which queues it works. A process
that works no queue only enqueues, and may enqueue kinds other processes work: its jobs run where a process works their
queue. Here the API only enqueues, and the worker works `default`, `mail` and the estimates' queues:

<!-- snippet: queues -->
```csharp
// The API: works no queue, so it only enqueues, as the app's role; it holds no jobs role at all.
public static IOxbowBuilder AddApiJobs(this IServiceCollection services) =>
    services.AddLeveeOxbow(jobs: null).AddLeveeJobs();

// The worker: works every queue the app's jobs name, "default" for one that names none, as the jobs role.
public static IOxbowBuilder AddWorkerJobs(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
    services.AddLeveeOxbow(_ => LeveeDataSource.Create(configuration, environment, "jobs"), o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
            o.Queues["mail"] = new QueueOptions { MaxWorkers = 2 };
            o.WorkEstimates();
        })
        .AddLeveeJobs();
```
<!-- end-snippet -->

An app with one process works `default` and every queue it names, or its jobs sit in `oxbow_job` and never run.

A process that works no queue and no periodic job holds no jobs role: `AddLeveeOxbow(jobs: null)`, and no
`Postgres:Logins:jobs`. It enqueues as the app's role, and Oxbow reads its schema's version on the same. So the
stronger split is a worker of its own: the Host that serves requests enqueues only, holding no credential that reaches
the queue, and the Host that works the queues holds the jobs role's. Product events' drains are registered on both: the Host that serves requests
sends the reads, refusals and streams it observes, and the worker drains what committed ([Drains](events.md#drains)).

**Held:** a process that works queues with no jobs role, Oxbow working as the app's role, a jobs role that reaches an
app's table, and an app's role granted more than enqueuing stop the Host as it starts
([Startup checks](reference/startup-checks.md#jobs)). Nothing checks that some process works every queue a job names.
**You decide:** which process works which queues, and each queue's workers and rate.

## The jobs role

Oxbow works the queue as a role of its own, never the app's: the jobs role, a login on its own data source
(`LeveeDataSource.Create(configuration, environment, "jobs")`, from `Postgres:Logins:jobs`), handed to `AddLeveeOxbow`. It claims, runs and finishes jobs and records a process's steps,
and reaches none of the app's tables: the operation a job runs goes through the pipeline as the app's role, in its scope,
as any operation does. The app's role only enqueues and cancels, in its operation's transaction: it inserts one of Levee's jobs,
which names the caller that operation runs as (subject, whether it's the system, and its scope), through the columns
Oxbow's insert names, waiting to run in no batch, sequence or partition, and sees only the jobs its own transaction
inserted, but through staff's admin functions, which Levee's admin operations alone reach (`levee.jobs.*`: every job
read by what it runs and who enqueued it, never its arguments; a retry of the execution staff saw, run as whoever enqueued
it; a cancel committed with staff's write). So an operation's SQL reads no other tenant's queued work, and queues none that runs as someone else; a sealed
job, whose envelope Postgres can't read, is held to the same by the worker, which cancels one naming anyone but who its
row says enqueued it. It changes no queued job but through `levee_oxbow_cancel_job`, which cancels one
of its transaction's scope and nothing else.

A unique key is partitioned by who enqueued the job, so a key one caller writes never meets another's job, and a
duplicate the app is told of is its caller's own, named by its id alone. A job queued before the upgrade still blocks its
equal twin when its row says it's the same caller's, under whatever naming its serializer used; a sealed one's can't be
read, so its twin is queued once more. A process queued before the upgrade is stamped with its caller as it next runs.

```sh
dotnet levee db schema --jobs                           # Oxbow's tables, and what holds the app's role to enqueuing
dotnet levee db grants app_role --jobs-role jobs_role   # the app's role enqueues; the jobs role works the queue
dotnet levee db jobs-guard                              # for an install from before 0.0.1-alpha.5, then the grants again
```

An app whose own migrations install Oxbow's tables (`OxbowSchema.GetMigrations`) runs what `dotnet levee db jobs-guard`
prints after them, in the same migration, and a migration running `LeveeJobsSchema.Create()` where a release of Levee needs a
later version of Oxbow's schema: until it's applied, the grants, the inbound module's install and a Host's start refuse,
each naming it.

## A job in an ended partition

A partition ended by its own write ([A partition ended](security.md#a-partition-ended)) takes its background work with it:
each kind ends once, with `scope.ended` recorded, and isn't attempted again. Nothing for the app to write.

- **A job**, scheduled or not, a row from before targets were kept included: its unit of work is refused as it opens, and
  the job is cancelled with `scope.ended` as its last attempt's code, its handler never run. A deadline passed, or a caller
  no longer restored, still ends it first with its own code.
- **A job whose operation declares a discard:** its end is recorded refused, `scope.ended`, and its discard isn't sent: its
  unit would open in the partition. A discard still pending when the partition ends, delivered by its job's next run or by
  Levee's settling, is recorded refused the same way, once.
- **A process** is checked before its body runs, so one queued before the ending runs none of it, what it does outside the
  store included. One running as the partition ends finishes the step it's in; the next unit it opens in its partition is
  refused, and from then on every send, step and long step of that run is answered `scope.ended` without running, whatever
  the process makes of the refusal; a step that would act with no unit to meet (a port's read, a long step) checks the
  partition first. It's cancelled with `scope.ended`; with a discard, its end is recorded refused, `scope.ended`, with the
  attempts that ran its body (none where the check refused it).
- **A retry by hand** of a cancelled job or process, staff's or `dotnet levee dev jobs`', runs one attempt more, refused the
  same way. One whose end is recorded keeps it: staff's retry answers that it completed or ended, and Oxbow's own runs
  nothing of it.

Only an ending that has committed ends work. A write waiting on an ending still holding the partition runs once it rolls
back; a process's check reads before it, and its first write waits instead. `store.contention` and every other failure that
may pass keep their retries, a handler's own answer of `scope.ended` is a failure like any other, and a failed read of the
partition never ends a process: it waits and tries again, spending no attempt. The platform's work, enqueued from the
partition's write or not, and another partition's run as before.

The check costs a process held to a partition one short read transaction before its body and one before each step it
runs, not one answered from its record: a backfill of many pages pays it per page.

## What holds it

- **The build:** a write declares what a repeat does, and an operation that acts outside the platform is `Idempotent`
  (LEVEE105); each process input has one process (LEVEE112); a job's discard is declared on a write and is an internal
  write of its scope kind (LEVEE123); what a job keeps, a process's input and a step's result, is
  in the contract language (LEVEE115); a check (an access policy, an admission) holds no `IJobs` (LEVEE117); and Oxbow's
  transaction accessor is Levee's to read, and Oxbow's client no app code's (LEVEE018); SQL that notifies or listens on
  Oxbow's channels, or calls Levee's cancel of a job, is refused (LEVEE022), since Postgres grants no channel; a port that runs long is called only from a
  long step, with its token (LEVEE142), through an adapter of the step's own (LEVEE143), and answers no secret (LEVEE144). A process's input that wouldn't read back as
  written:

<!-- snippet: levee115-wrong -->
```csharp
// Read back on every run, Cents is multiplied again: what's stored isn't what's read.
internal sealed record ChargeDue(int Cents)
{
    public int Cents { get; init; } = Cents * 100;
}

internal sealed class Charge : IProcess<ChargeDue>
{
    public Task RunAsync(ChargeDue due, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
}
```
<!-- end-snippet -->

- **Startup:** Oxbow's tables installed with no `AddLeveeOxbow` stop the Host as it starts
  ([Startup checks](reference/startup-checks.md#postgres)), and so do Oxbow on the app's role or on a role not granted as
  the jobs role (one lacking any of Oxbow's grants included), a jobs role that reaches an app's table, a process that
  works queues with no jobs role, an app's role granted more than enqueuing or reached by a policy of anyone's but
  Levee's on Oxbow's tables, and a queue without Levee's guard or with row-level security forced on it
  ([Startup checks](reference/startup-checks.md#jobs)); a job's discard that isn't an internal write of its scope kind, and
  one whose installation has no record of a job's end or whose guard doesn't hold an operation's job's attempt.
- **At run time,** each a bug, thrown with its fix ([Run-time checks](reference/run-time-checks.md#jobs)): enqueuing or starting a process or cancelling a job anywhere but a running handler (a
  check, a task left running after the handler returned), or enqueuing (from one declaring `Effects.External` alone; a read's enqueue is answered `effects.undeclared`) or
  cancelling from an operation that declares no write; enqueuing an operation that declares `Idempotency.None` or
  streams; a `[Secret]` in a stored input, a step's result or a step's write's input while jobs don't seal; a process's input or a step's result that
  doesn't read back as written, or a step answering null; starting a process from an operation that declares no write;
  a process sending what may not run again; a process started with a deadline; a long step started inside an operation's
  call, calling a port not marked to run long, or answering a `[Secret]`; a discard that sends a write; a backfill's
  page that isn't done and doesn't move its cursor; an effect done once outside an External operation's handler, from a
  discard, or from a marker's read; a marker settled outside a platform write.
- **The database:** the job's row is inserted in the operation's transaction, held by Levee's policies to the caller and
  scope the unit of work set (whose settings SQL of the app's can't set, LEVEE004), and a process's write commits only
  under its attempt's lock, taken in its own transaction; so does a job's success, and a job's end is recorded once, through
  Levee's functions alone. A cancel is held to the jobs of the scope the unit of work set, and a job runs only
  in the scope its row says it was authorized in: once that scope's partition has ended, its unit isn't opened there, and a job or a process of it
  ends with `scope.ended`.

## Your choice

Which queues each process works, how many workers each has and its rate, a backfill's page size, a job's `RunAt`, `MaxAttempts`, `Unique`, `Deadline` and `Timeout`,
whether a job's operation declares a discard and what it writes, and whether jobs seal their inputs. `IJobPrincipals` turns the subject a job stores back into the app's own principal.

## Not here

- [Oxbow's client-only mode](decisions/oxbow-client-only-mode.md): a Host starts once its database is reachable, queue or
  none.
- [Oxbow's control messages held to the queue](decisions/oxbow-control-messages-held-to-the-queue.md): Oxbow's to change;
  Oxbow 1.2.1 changed it.
- [`StartAsync` answering a `Result`](decisions/start-answers-the-job-not-a-result.md): the policy isn't asked at the
  start, each step authorized as it's sent; its one refusal, a staff connection's, is thrown.
- [Hand a secret to a vendor before the operation commits](decisions/secret-handover-as-a-job.md): enqueue the handover as
  a job.
- [Skip Oxbow's unknown-kind check where a process works some queues](decisions/every-worker-registered-in-every-process.md):
  register every worker in every process; choose queues per process.
- [A rule refusing a job's id taken from the caller](decisions/a-job-id-taken-from-the-caller.md): keep the id the
  enqueue answered on what the write changes, and cancel from there; the write's scope bounds the rest.
- [A running job cancelled at once while it holds a write](decisions/a-running-jobs-open-write-cancelled-at-once.md):
  a long step, signalled once the cancelling write commits.
