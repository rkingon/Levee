namespace Levee.Oxbow;

/// <summary>What enqueuing a job or starting a process refuses, as it's asked: each a bug, thrown with its fix.</summary>
internal static class JobChecks
{
    private const string Area = "Jobs";

    private const string Seal = "or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.";

    public static readonly RunTimeCheck GuestUnrestored = new(Area,
        "A guest (IGuestPrincipal) {0} it, and the app's IJobPrincipals restored it as {1}, which isn't held to the guest's own partition, so it isn't run. "
        + "Fix: in the app's IJobPrincipals, hand back the job itself when job.Guest is set, job.Guest ? job : <YourOtherRestore>, so its run stays in the guest's partition.");

    public static readonly RunTimeCheck ProcessFromEveryHolder = new(Area,
        "{1} starts the process {0}, and reaches every holder's rows (Holders = Holders.Any): a process is held step by step to the scope and "
        + "the holder it's started in, and one reaching every holder has none. Fix: start it from an operation holding one holder or none "
        + "(Holders.Own, the default), or enqueue each holder's work as a job of its own (IJobs.EnqueueAsync) for an operation naming it.");

    public static readonly RunTimeCheck HolderUnrestored = new(Area,
        "It was {0} holding {2} (IHeldPrincipal), and the app's IJobPrincipals restored it as {1}, holding {3}, so it isn't run: it would read "
        + "another holder's rows, or not its own. Fix: in the app's IJobPrincipals, hand back a principal holding exactly job.Holder (the job "
        + "itself, or <YourAgentPrincipal> with Holder = job.Holder), and one holding none where job.Holder is blank.");

    public static readonly RunTimeCheck MemberUnrestored = new(Area,
        "A member (IMemberPrincipal) {0} it, and the app's IJobPrincipals restored them as {1}, which no membership holds, so it isn't run. "
        + "Fix: in the app's IJobPrincipals, restore one whose job.Member is set as its member principal, job.Member ? new <YourMember>(job.Subject) : <YourOtherRestore>, so its run is held to their membership as it is now.");

    public static readonly RunTimeCheck NotFromHandler = new(Area,
        "{0} only from an operation's handler, as it runs, in its transaction: {1}. Fix: call it from the handler, awaited before it returns.");

    public static readonly RunTimeCheck Streams = new(Area,
        "{0} streams, and a job runs an operation that answers once. Fix: enqueue an operation that does the work; the subscription reads what it "
        + "wrote.");

    public static readonly RunTimeCheck NotRepeatable = new(Area,
        "{0} can't run as a job: jobs run at least once, and it declares that repeating it isn't safe (Idempotency.None). Fix: declare what a "
        + "repeat does, Idempotent (it leaves the same state) or Conflicts (it's refused), as LEVEE105 says.");

    public static readonly RunTimeCheck SecretInput = new(Area,
        "{0} can't run as a job: its input {1} is a secret, and job inputs are stored. Fix: pass a reference to it, " + Seal);

    public static readonly RunTimeCheck SecretProcessInput = new(Area,
        "{0} can't start a process: its input {1} is a secret, and a process's input is stored. Fix: pass a reference to it, " + Seal);

    public static readonly RunTimeCheck NoProcess = new(Area,
        "No IProcess<{0}> is registered to run what this starts. Fix: implement it in Application, where the generated registration finds it.");

    public static readonly RunTimeCheck ProcessDeadline = new(Area,
        "A process of {0} is started with a deadline, and a process's steps are operations of their own, each committed as it runs, so no "
        + "one time holds them all. Fix: give the deadline to the job whose operation makes the vendor's send (IJobs.EnqueueAsync(<yourOperation>, "
        + "new JobOptions {{ Deadline = <yourDeadline> }}, ct)), or check the time in a step.");

    public static readonly RunTimeCheck Timeout = new(Area,
        "{0} is given a timeout of {1}, and a run's timeout is finite and positive: a millisecond up to JobOptions.MaxTimeout. Fix: give it how "
        + "long one run may take (new JobOptions {{ Timeout = TimeSpan.FromMinutes(<minutes>) }}); a run that computes for longer heartbeats "
        + "(ProcessContext.HeartbeatAsync) and is held to a timeout that outlasts it.");

    public static readonly RunTimeCheck StartedFromRead = new(Area,
        "{0} declares no write, and a process is started with the write it follows, committed with it or not at all. Fix: start it from an "
        + "operation that declares Effects.Write.");

    public static readonly RunTimeCheck FromFilter = new(Area,
        "{0}'s filter {1}: a filter decides before its delivery is kept, and a job would run for a delivery it may decline, so the delivery is kept. "
        + "Fix: only read in the filter, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); enqueue from a write the source's DeliverAsync sends once it's kept.");

    public static readonly RunTimeCheck EnqueuedWithoutWrite = new(Area,
        "{0} enqueues {1} and declares no write, and a job is queued with the write it follows, committed with it or not at all. Fix: enqueue "
        + "it from the handler of an operation that declares Effects.Write.");

    public static readonly RunTimeCheck InsertedWithoutWrite = new(Area,
        "{0} inserts a job through Oxbow's client and declares no write, and a job is queued with the write it follows, committed with it or "
        + "not at all. Fix: enqueue it through IJobs from the handler of an operation that declares Effects.Write.");

    public static readonly RunTimeCheck CancelledWithoutWrite = new(Area,
        "{0} cancels job {1} and declares no write, and a cancel commits with the write that makes the job pointless. Fix: cancel it "
        + "from an operation that declares Effects.Write.");

    public static readonly RunTimeCheck CancelUngranted = new(Area,
        "{0} cancels job {1}, and the app's role can't call {2}: the installation's grants don't include it. Fix: as the owner, "
        + "run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.");

    public static readonly RunTimeCheck AdminUngranted = new(Area,
        "{0} administers Oxbow's queue, and the installation has no staff functions for it yet: its grants are from before 0.18.0. Fix: as the owner, "
        + "run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.");

    public static readonly RunTimeCheck StartedByHandedDelivery = new(Area,
        "{0} starts a process for a vendor's delivery its hook handed to a partition: its steps would run later, where nothing holds them to that partition. "
        + "Fix: do the partition's work in the writes the delivery sends there; work that follows it is started by an operation the partition's own caller, or the platform, sends.");

    public static readonly RunTimeCheck DiscardUnderParent = new(Area,
        "{0} declares a discard ({1}), and it's enqueued by a client a member consented to at a parent: the discard runs later from the job's end, "
        + "which keeps nothing to hold it to that parent. Fix: enqueue it from a client consented in the partition, or from the member's own session; "
        + "work through the parent's client enqueues only operations that declare no discard.");

    public static readonly RunTimeCheck SecretUnderParent = new(Area,
        "{0} carries a secret ({1}), and it's enqueued by a client a member consented to at a parent, whose jobs are never sealed. "
        + "Fix: enqueue it from a client consented in the partition, or from the member's own session.");

    public static readonly RunTimeCheck ParentIncomplete = new(Area,
        "Job {0} was queued under a member's consent at a parent, and its row doesn't hold all of it (the parent, the client, the words, a member's, "
        + "who enqueued it), so it isn't run. Fix: nothing to fix in the app: such a job is only ever enqueued whole by Levee; a row changed by hand is cancelled.");

    public static readonly RunTimeCheck ParentUnrestored = new(Area,
        "A job {0} under a member's consent at {2} was restored as {1}, held to {3}. Fix: in the app's IJobPrincipals, hand back the member's own "
        + "principal (job.Subject, an IMemberPrincipal): Levee holds the run to the parent the job was queued under.");

    public static readonly RunTimeCheck StartedByParentDelegate = new(Area,
        "{0} starts a process as {1}, a client a member consented to at a parent: its steps would run later, where nothing holds them to that parent "
        + "or the member's membership of it. Fix: do the partition's work in the write the client sends; work that follows it is started by an operation "
        + "the member's own session, or the platform, sends.");

    public static readonly RunTimeCheck StartedByParent = new(Area,
        "{0} starts a process as {1}, a caller held to a parent (IParentScopedPrincipal): its steps would run later, as whoever started it, where nothing "
        + "holds them to that parent. Fix: do the partition's work in the write the parent's caller sends; work that follows it is started by an operation "
        + "the partition's own caller, or the platform, sends.");
}
