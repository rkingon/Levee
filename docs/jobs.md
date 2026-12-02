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
queue the app's jobs name (`mail` here):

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
        })
        .AddLeveeJobs();
```
<!-- end-snippet -->

## Committed together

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

## An operation as a job

- **Authorized as the caller, at enqueue:** the access policy decides then, and the scope it was authorized in is stored
  with the job; a refusal is `EnqueueAsync`'s result. When the job runs, the dispatcher authorizes and admits it again,
  as it does any call.
- **Run for whoever enqueued it**, as a `JobPrincipal`, in the scope stored. An `IJobPrincipals` turns that subject back
  into the app's own principal; one restored as another subject, or a caller-scoped job whose caller is now scoped
  elsewhere, is cancelled rather than moved.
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
  (LEVEE105).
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

### Work across workers

A batch is one job per item, never a worker claiming rows (`for update skip locked`): each item is its own operation and
transaction, changing one aggregate, retried on its own, and the job's handler checks what's persisted before it acts,
since `Unique` only skips a job still to run. [Aggregates](aggregates.md#a-rule-across-rows-without-a-row-lock) has the
shape, with the test that holds it.

## Long-running work

An operation is one transaction, so work that runs for minutes isn't one operation. It's a process: an
`IProcess<TInput>` in Application, started by an operation and run as a job, outside any transaction. Each step is an
operation it sends, as the caller that started it and in the scope it was started in, so each commits on its own and
nothing is held open while it waits. What changes anything, in the platform or at a vendor, is an operation it sends:
a vendor's send is an `Effects.External` operation's, never the process's own.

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
cancelled, never loaded.

Steps need Oxbow's schema version 3. A fresh installation gets it from `dotnet levee db schema --jobs`; an older one
applies Oxbow's pending migrations (`OxbowSchema.GetMigrations(fromVersion: 2)`), then runs
`dotnet levee db grants <role> --jobs-role <jobs_role>` again. A step's keys need `LeveeSchema.Upgrade` from alpha.5, which names Oxbow's
job table for their sweep ([Postgres](postgres.md)); until it's run, a step's write is refused before its handler runs.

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

## Which process works which queue

Every process registers every worker through the shared composition; each chooses only which queues it works. A process
that works no queue only enqueues, and may enqueue kinds other processes work: its jobs run where a process works their
queue, as the API's do above.

An app with one process works `default` and every queue it names, or its jobs sit in `oxbow_job` and never run.

A process that works no queue and no periodic job holds no jobs role: `AddLeveeOxbow(jobs: null)`, and no
`Postgres:Logins:jobs`. It enqueues as the app's role, and Oxbow reads its schema's version on the same. So the
stronger split is a worker of its own: the Host that serves requests enqueues only, holding no credential that reaches
the queue, and the Host that works the queues holds the jobs role's.

## The jobs role

Oxbow works the queue as a role of its own, never the app's: the jobs role, a login on its own data source
(`LeveeDataSource.Create(configuration, environment, "jobs")`, from `Postgres:Logins:jobs`), handed to `AddLeveeOxbow`. It claims, runs and finishes jobs and records a process's steps,
and reaches none of the app's tables: the operation a job runs goes through the pipeline as the app's role, in its scope,
as any operation does. The app's role only enqueues, in its operation's transaction: it inserts one of Levee's jobs,
which names the caller that operation runs as (subject, whether it's the system, and its scope), through the columns
Oxbow's insert names, waiting to run in no batch, sequence or partition, and sees only the jobs its own transaction
inserted. So an operation's SQL reads no other tenant's queued work, and queues none that runs as someone else; a sealed
job, whose envelope Postgres can't read, is held to the same by the worker, which cancels one naming anyone but who its
row says enqueued it.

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
prints after them, in the same migration.

## What holds it

- **The build:** a write declares what a repeat does, and an operation that acts outside the platform is `Idempotent`
  (LEVEE105); each process input has one process (LEVEE112); what a job keeps, a process's input and a step's result, is
  in the contract language (LEVEE115); a check (an access policy, an admission) holds no `IJobs` (LEVEE117); and Oxbow's
  transaction accessor is Levee's to read, and Oxbow's client no app code's (LEVEE018); SQL that notifies or listens on
  Oxbow's channels is refused (LEVEE022), since Postgres grants no channel. A process's input that wouldn't read back as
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
  ([Startup checks](reference/startup-checks.md#jobs)).
- **At run time,** each a bug, thrown with its fix ([Run-time checks](reference/run-time-checks.md#jobs)): enqueuing or starting a process anywhere but a running handler (a
  check, a task left running after the handler returned); enqueuing an operation that declares `Idempotency.None` or
  streams; a `[Secret]` in a stored input, a step's result or a step's write's input while jobs don't seal; a process's input or a step's result that
  doesn't read back as written, or a step answering null; starting a process from an operation that declares only reads;
  a process sending what may not run again.
- **The database:** the job's row is inserted in the operation's transaction, held by Levee's policies to the caller and
  scope the unit of work set (whose settings SQL of the app's can't set, LEVEE004), and a process's write commits only
  under its attempt's lock, taken in its own transaction.

## Your choice

Which queues each process works and how many workers each has, a job's `RunAt`, `MaxAttempts` and `Unique`, and whether
jobs seal their inputs. `IJobPrincipals` turns the subject a job stores back into the app's own principal.

## Not here

- [Hand a secret to a vendor before the operation commits](decisions/secret-handover-as-a-job.md): enqueue the handover as
  a job.
- [Skip Oxbow's unknown-kind check where a process works some queues](decisions/every-worker-registered-in-every-process.md):
  register every worker in every process; choose queues per process.
