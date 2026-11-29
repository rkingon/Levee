# Jobs & processes

Jobs are Oxbow's, enlisted in Levee's unit of work: a job commits or rolls back with the operation that enqueued it, so a
post-commit side effect (an email, a vendor call, a handover) is a job, with no window to lose it.

```csharp
services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(configuration.GetConnectionString("Jobs")!),   // the jobs role's, never the app's
        o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs(sealSecrets: true);   // with Oxbow's AddArgsEncryption, for inputs that carry secrets
```

## Committed together

```csharp
internal sealed class CreateAccountHandler(IAccounts accounts, IJobs jobs) : IOperationHandler<CreateAccount, AccountView>
{
    public async Task<Result<AccountView>> HandleAsync(CreateAccount operation, OperationContext context, CancellationToken ct)
    {
        var account = Account.Open(operation.Id, operation.Email, context.Now);
        accounts.Add(account);
        var queued = await jobs.EnqueueAsync(new SendWelcomeEmail(account.Id), new JobOptions { Queue = "mail" }, ct);
        if (!queued.IsSuccess)
        {
            return queued.Error;   // refused: the account isn't created either
        }
        return AccountView.Of(account);
    }
}
```

The account and its welcome-email job commit together. If the transaction rolls back, neither is saved. If the process
dies right after the commit, the job is already in Postgres for a worker to pick up. What the commit guarantees is that
the job is **durably queued**; running it, its retries, and the email's delivery happen afterward. Publishing an
integration event is the same shape: the event is the job.

## An operation as a job

- **Authorized as the caller**, now: the access policy decides at enqueue, and again when the job runs.
- **Enqueued in the caller's transaction:** if the operation rolls back, the job was never enqueued.
- **Run as a `JobPrincipal`** for whoever enqueued it, in the scope it was authorized in at enqueue (a caller-scoped
  operation's). Register an `IJobPrincipals` to turn that subject back into the app's own principal; a principal it
  restores as another subject, or a caller-scoped run whose caller is now scoped elsewhere, cancels the job rather than
  moving it.
- **At least once.** An operation declaring `Idempotency.None` can't be enqueued, nor a subscription (a job answers once). One carrying a `[Secret]` anywhere in its
  input is refused unless jobs seal their inputs. A job is held to the same before it runs, on every delivery: one whose
  operation has come to declare `Idempotency.None`, or to stream, since it was queued is cancelled, never run.
- **Failures:** a transient one (`Unavailable`, `internal`) is retried with Oxbow's backoff, or after the failure's own
  `RetryAfter` when it has one (a vendor's rate limit); anything else cancels the job. Its writes in the platform rolled
  back, and what it did outside is harmless to repeat: an operation that acts outside the platform (`Effects.External`)
  declares `Idempotency.Idempotent` (LEVEE105), true through `Levee.Http` by construction. What a job's run decided (a
  cancellation, a retry) is what Oxbow is told: the run's services are disposed first, and one that throws as it's
  disposed is logged, never the job's outcome.
- **What it sends, it does:** an operation its handler sends is held to what the job's operation declares: an effect it
  doesn't declare, or one that may not run again sent from one that may, is a bug before the sent one's handler runs, so
  a job retried by what it declares never sends again what may not be.
- **Interrupted is not failed.** A job stopped mid-handler (a shutdown, a crash, a lost lease) is run again: that's
  at-least-once delivery itself, and no rule of Levee's can tell whether a vendor call it had made went through. A
  vendor's action through `Levee.Http` is harmless to send again, by what it does (a read, an idempotent change) or by the
  idempotency key it carries, taken from the operation's input (never made per send), so a run again is a repeat the vendor answers once
  ([providers.md](providers.md)); an effect of another kind (an email over SMTP) is the operation's to hold.
- **Traced:** its span links to the operation that enqueued it, whose trace it carries beside its input
  ([telemetry.md](telemetry.md#jobs-and-processes)).
- **Read strictly by whichever worker runs it.** A job's input is read as an input is, so a member a worker doesn't know
  is refused and the job cancelled. During a rolling deploy, an older worker can take a job a newer producer wrote: upgrade
  every process that works a queue before any producer starts writing a new member into an operation's input, even one
  with a default. The trace an alpha.4 producer adds sits beside the input, so an alpha.3 worker skips it.

## Long-running work

An operation is one transaction, so work that runs for minutes (an agent's turn, a backfill between pauses) isn't one
operation. It's a process: an `IProcess<TInput>` in Application, started by an operation and run as a job, outside any
transaction. Every step is an operation it sends, as the caller that started it and in the scope it was started in, so
each commits on its own and nothing is held open while it waits. Its I/O goes through ports, as a handler's does.

```csharp
// Application: its input is beside it, not in Contracts, where no operation carries it (LEVEE115)
internal sealed record TurnStarted(Guid TurnId);

internal sealed class RunTurn(IAgentRunner runner) : IProcess<TurnStarted>
{
    public async Task RunAsync(TurnStarted turn, ProcessContext context, CancellationToken ct)
    {
        var state = (await context.SendAsync(new GetTurn(turn.TurnId), ct)).Value;
        if (state.Finished) return;                                   // a retry or a snooze starts from the top
        var reply = await runner.RunAsync(state.Prompt, ct);          // minutes, no transaction open
        await context.SendAsync(new FinishTurn(turn.TurnId, reply), ct);
    }
}

// The operation that starts it: inserted with its transaction, run only if it commits
await jobs.StartAsync(new TurnStarted(turn.Id), null, ct);
```

Its state is what its operations commit (a process manager's aggregate): a run that's retried, or one that snoozes
(`context.Snooze(delay)`) to come back later, starts again from the top and reads where it was. A snooze isn't an
attempt, so `context.Attempt` doesn't say where a process is: its state does.

### Steps

Reading where it was needs an operation that knows; a step needs none. `context.StepAsync(name, run, ct)` records a
step's result under its name once it succeeds, and every later run (after a failed attempt, a snooze, a rescue) gets the
recorded result back instead of running it again, so a process written from the top resumes where it was:

```csharp
var reply = await context.StepAsync("ask the model", ct => runner.RunAsync(state.Prompt, ct), ct);   // done once
if (!reply.IsSuccess) context.Snooze(TimeSpan.FromSeconds(30));                                       // nothing recorded: asked again
var finished = await context.StepAsync("finish", ct => context.SendAsync(new FinishTurn(turn.TurnId, reply.Value), ct), ct);
if (!finished.IsSuccess)
{
    if (finished.Error.Transient) context.Snooze(TimeSpan.FromSeconds(30));           // the store was busy: finish later
    throw new InvalidOperationException(finished.Error.Message);                      // refused: the run fails, and is retried
}                                                                                     // until its attempts run out
```

A process that returns has completed, so a step's failure is never just dropped: snooze to come back, or throw to fail
the run.

- **A step answers a `Result`.** Only a success is recorded; a failure is answered as it is and the next run tries the
  step again. A port's call and `SendAsync` both answer one.
- **At least once.** A result is recorded after its step runs, so a run that dies in between runs it again: a vendor call
  takes an idempotency key.
- **It sends only what may run again.** A process runs at least once, from the top after a failure or a snooze, so an
  operation it sends (from a step, from its context, or through a helper it hands the principal to) declares a repeat
  safe, as a job's operation does: one declaring `Idempotency.None` is a bug, answered `internal` before its handler
  runs. What the run decided (done, snoozed, retried, superseded) is what Oxbow is told, whatever its services' cleanup
  does.
- **Names identify results.** Name a step for what it does, unique in the process; renaming it runs it again.
- **Results travel on the contract wire** (`LeveeJson.Options`), kept with the job (Oxbow's `job_step`), and are never
  null. A result whose type declares a `[Secret]` is refused before the step acts, unless jobs seal their inputs, which
  seals step results too.
- **A superseded run can't write.** An attempt that outlives its timeout or heartbeat can be rescued while it still runs.
  Every write a process sends takes its attempt's lock first, in the write's own transaction (through a function of the
  owner's, so the app's role reads no job), so a run the rescuer has taken over rolls back and ends there; its rescuer's
  run is the process now. A read takes no lock.

Needs Oxbow's schema version 3 (0.2.0-alpha.5 or later; Levee pins Oxbow 1.0.0-rc.1). A fresh installation gets it from `dotnet levee db schema --jobs`; one
from before alpha.3 applies only Oxbow's pending migrations (`OxbowSchema.GetMigrations(fromVersion: 2)`), then runs
`dotnet levee db grants <role> --jobs-role <jobs_role>` again.

A process started in a scope (or in none) stays there: every step runs in that scope, whatever the step declares (its
input's, its caller's, the platform's), even when the access policy would let its caller elsewhere. Its principal is
held to that scope, not its context: handed to anything else that sends, it's refused outside the scope all the same. One the platform started may act
in any scope, as the platform could. A stored process resolves only to an input type some registered process takes;
anything else is cancelled, never loaded. The generated
registration finds a process in Application; its input is stored, so renaming the input type strands runs still queued,
and it carries no `[Secret]` unless jobs seal their inputs.

## Scheduled work

A nightly sweep is an Oxbow periodic job, never a `BackgroundService` loop: a loop runs on every node, and Oxbow's
elected leader enqueues each run once, whichever node it's on, with its run times persisted so a failover neither skips
nor repeats one. Its worker, in Composition, sends an operation as the system; that operation starts a process per
tenant, so each tenant's run retries and resumes on its own.

```csharp
// Composition: registered once, enqueued by the leader
services.AddLeveeOxbow(jobs, o => o.AddPeriodicJob("nightly-invoicing", PeriodicSchedule.Cron("0 2 * * *"), () => new NightlyInvoicing()))
    .AddLeveeJobs()
    .AddWorker<NightlyInvoicing, NightlyInvoicingWorker>();

[JobKind("nightly_invoicing")]
internal sealed record NightlyInvoicing : IJobArgs;

internal sealed class NightlyInvoicingWorker(Dispatcher dispatcher) : IWorker<NightlyInvoicing>
{
    private static readonly SystemPrincipal Nightly = new("nightly-invoicing");

    public async Task WorkAsync(Job<NightlyInvoicing> job, CancellationToken ct)
    {
        var started = await dispatcher.SendAsync(new StartNightlyInvoicing(), Nightly, ct);
        if (!started.IsSuccess) throw new InvalidOperationException(started.Error.Message);   // Oxbow retries it
    }
}

// Application: an internal, platform operation that starts a process per tenant
foreach (var tenant in await tenants.ListAsync(ct))
{
    await jobs.StartAsync(new InvoiceTenant(tenant.Id), new JobOptions(Unique: true), ct);
}
```

Name the periodic job (`"nightly-invoicing"`) so its history survives a change of schedule. The operation is
`Internal = true`, so no client can send it, and `Platform = true`, to see every tenant.

## Which process works which queue

Every process registers every worker through the shared composition; each chooses only which queues it works. A
process that works no queue only enqueues, and may enqueue kinds other processes work: none of its jobs runs there, so
they wait until a process that works their queue picks them up. An app with one process works `default` (where a job
without `JobOptions.Queue` goes) and every queue it names, or its jobs sit in `oxbow_job` and never run.

A process that works no queue and no periodic job is given no jobs role: `AddLeveeOxbow(jobs: null)`, and no
`ConnectionStrings:Jobs`. It enqueues as the app's role, and Oxbow reads its schema's version on the same; start
refuses one that works a queue without the jobs role's data source. So the stronger split is a worker of its own: the
Host that serves requests enqueues only, holding no credential that reaches the queue, and a Host that works the queues
holds the jobs role's.

## The jobs role

Oxbow works the queue as a role of its own, never the app's: the jobs role, a login on its own data source
(`ConnectionStrings:Jobs`), handed to `AddLeveeOxbow`. It claims, runs and finishes jobs, records a process's steps and
holds its attempt, and reaches none of the app's tables: the operation a job runs goes through the pipeline as the app's
role, in its scope, as any operation does. The app's role only enqueues, in its operation's transaction: it inserts one
of Levee's jobs, which names the caller that operation runs as (subject, whether it's the system, and its scope), and sees
only the jobs its own transaction inserted. So an operation's SQL reads no other tenant's queued work, and queues none
that runs as someone else; a sealed job, whose envelope Postgres can't read, is held to the same by the worker, which
cancels one naming anyone but who its row says enqueued it. A unique job's live duplicate is named by its id alone.

```sh
dotnet levee db schema --jobs                           # Oxbow's tables, and what holds the app's role to enqueuing
dotnet levee db grants app_role --jobs-role jobs_role   # the app's role enqueues; the jobs role works the queue
dotnet levee db jobs-guard                              # for an install from before 0.0.1-alpha.5, then the grants again
```

An app whose own migrations install Oxbow's tables (`OxbowSchema.GetMigrations`) runs what `dotnet levee db jobs-guard`
prints after them, in the same migration. A process that works queues has the jobs role's connection; one that only
enqueues needs none ([above](#which-process-works-which-queue)). The Host's start refuses Oxbow on the app's role, on a
role not granted as the jobs role (one lacking any of Oxbow's grants included), on one that reaches an app's table, an
app's role granted more than enqueuing or reached by a policy of anyone's but Levee's, and a queue without the guard or
with row-level security forced on it.

A unique key is partitioned by who enqueued the job, so a key one caller writes never meets another's job, and a
duplicate the app is told of is its caller's own. A process's write takes its attempt's lock in its own transaction,
through a function of the owner's, so the lock lasts exactly as long as the write can commit.

App code reaches jobs only through `IJobs`: holding Oxbow's client (`IOxbowClient`), which reads and changes any
tenant's jobs as the jobs role, fails the build in every role but a Tool (LEVEE018), and the app's role can't insert a
job kind of its own. An enqueue while an access policy or an admission runs is refused, since a check decides and
doesn't act. Work on a schedule is a periodic job, enqueued by Oxbow's leader as the jobs role, whose worker sends an
operation ([Scheduled work](#scheduled-work)).

<!-- guide: pending -->
