namespace Levee;

/// <summary>
/// Every send of a billed vendor action (<c>[ProviderAction(..., Billed = true)]</c>), as Levee.Http recorded it: each one
/// committed before anything of it left, in a transaction of its own, so neither its operation's rollback nor a crash
/// mid-send loses it. Read in the operation's own transaction and scope, so a tenant reads only its own sends.
/// </summary>
[Brief("A vendor call that's billed per request, and a record of each for its invoice",
    Shape = "IBilledSends.ListAsync(from, to, ct) in a handler reads every billed send and its outcome. No ledger, internal operation or Composition dispatcher of the app's for it.",
    Index = "`IBilledSends.ListAsync(from, to, ct)` in a handler: Levee.Http records each billed send itself",
    Doc = "docs/providers.md#A send the vendor bills for")]
public interface IBilledSends
{
    /// <summary>The billed sends recorded from <paramref name="from"/> up to <paramref name="to"/>, oldest first.</summary>
    Task<IReadOnlyList<BilledSend>> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

/// <summary>
/// One billed send: its id (sent to the vendor in the action's <c>SendIdHeader</c>, where it names one), when it was recorded,
/// which action of which provider, the operation and the principal's subject it was sent for, and how it ended.
/// </summary>
/// <param name="Id">The send's id, which its logs carry as the call's id.</param>
/// <param name="At">When its record committed, just before it was sent.</param>
/// <param name="Provider">The provider's name, as <c>[Provider]</c> declares it.</param>
/// <param name="Action">The action's name, as <c>[ProviderAction]</c> declares it.</param>
/// <param name="Operation">The operation whose handler sent it.</param>
/// <param name="Subject">Who that operation ran for (<see cref="Principal.Subject"/>).</param>
/// <param name="Outcome">How it ended, as far as the app knows.</param>
/// <param name="Status">The vendor's status, when it answered.</param>
/// <param name="Failure">Levee's code for how it failed (<c>provider.unavailable</c>, <c>operation.cancelled</c>, <c>internal</c>), when it did; for one answered, <c>provider.credential_refused</c> where the vendor refused its credential.</param>
/// <param name="MayHaveReached">Whether the vendor may have received it, and so may bill it: true unless nothing of it was handed to the wire.</param>
/// <param name="Elapsed">From its record to its outcome, when its outcome was recorded.</param>
public sealed record BilledSend(Guid Id, DateTimeOffset At, string Provider, string Action, string Operation, string Subject, BilledOutcome Outcome,
    int? Status, string? Failure, bool MayHaveReached, TimeSpan? Elapsed)
{
    /// <summary>
    /// The connection it was authenticated with, as its credential named it (<c>ProviderCredential</c>): the app's id for a credential
    /// (a tenant's own, the platform's), never the credential; null when it was sent with the provider's own credentials.
    /// </summary>
    public string? Connection { get; init; }

    /// <summary>
    /// The send this one was sent again after, when the vendor refused that one's credential and the credential was had
    /// afresh for one more (<c>ProviderCredentialExchange</c>, or Levee's own client credentials): the pair is one call the
    /// app made, the first refused (<see cref="Failure"/> <c>provider.credential_refused</c>). Null for any other send.
    /// </summary>
    public Guid? RetryOf { get; init; }

    /// <summary>
    /// The origin of the tenant's endpoint it was sent to (<c>TenantEndpoint.Origin</c>: its scheme, host and port), never its
    /// path or query, which can carry the tenant's secret; null for a send to the provider's own address, and for every send
    /// recorded before 0.10.0.
    /// </summary>
    public string? Origin { get; init; }
}

/// <summary>How a billed send ended, as far as the app knows.</summary>
public enum BilledOutcome
{
    /// <summary>No outcome was recorded: still in flight, or the process stopped (or its outcome's write failed) after it was recorded. It may have reached the vendor.</summary>
    Unknown,

    /// <summary>The vendor answered, with <see cref="BilledSend.Status"/>.</summary>
    Answered,

    /// <summary>It failed without an answer; <see cref="BilledSend.MayHaveReached"/> says whether it may have been received.</summary>
    Failed,

    /// <summary>Answered before anything reached the wire (a handler of the app's, from its cache): the vendor never received it.</summary>
    Unsent,
}

/// <summary>
/// Where Levee.Http records a billed send, around the wire: <see cref="SendingAsync"/> commits its record before anything
/// leaves, <see cref="SentAsync"/> its outcome after. Levee.EntityFrameworkCore's, registered by <c>AddLeveePostgres</c>,
/// records each in a unit of work of its own under the call's scope and principal; Levee.Testing's, in memory, for a test
/// of an adapter alone.
/// </summary>
internal interface IBilledSendLedger
{
    /// <summary>
    /// Whether it records a send made outside any operation's handler or long step (a test's, of an adapter alone). The
    /// database's doesn't: such a send has no operation, process or scope to be held to, so it's refused.
    /// </summary>
    bool RecordsOutsideOperations { get; }

    /// <summary>
    /// The send's record, committed; or why it couldn't be (the store's failure, classified), in which case nothing is sent.
    /// Null for whom only where <see cref="RecordsOutsideOperations"/>.
    /// </summary>
    Task<Error?> SendingAsync(BilledSendStart send, BilledFor? sentFor, CancellationToken ct);

    /// <summary>The send's outcome, after it ended. Never throws: an outcome lost leaves the send <see cref="BilledOutcome.Unknown"/>, which is logged.</summary>
    Task SentAsync(Guid id, BilledSendEnd end, BilledFor? sentFor);
}

/// <summary>
/// Whom one billed send is recorded for, from its record to its outcome: the operation whose handler sends it, or the long
/// step whose adapter does (<see cref="LongStep"/>), held to its process's caller, scope and run.
/// </summary>
internal sealed class BilledFor
{
    private BilledFor(Principal principal, WorkScope scope, string operation, JobLink? job)
    {
        Principal = principal;
        Scope = scope;
        Operation = operation;
        Job = job;
    }

    public static BilledFor Of(ICallContext call) =>
        new(call.Principal, call.Scope, call.Descriptor.Name, (call as OperationContext)?.Job) { Call = call };

    public static BilledFor Of(LongStep step) =>
        new(step.Caller, step.Scope ?? new WorkScope(null, ReadOnly: false), step.Process, step.Run.Link) { Step = step };

    public Principal Principal { get; }

    public WorkScope Scope { get; }

    /// <summary>What its record names as sending it: the operation, or the long step's process.</summary>
    public string Operation { get; }

    /// <summary>The job its record names, which the job's end reads: a job's run's, or a process's whose end is recorded.</summary>
    public JobLink? Job { get; }

    /// <summary>The operation whose handler sends it; null for a long step's.</summary>
    public ICallContext? Call { get; private init; }

    /// <summary>The long step whose adapter sends it; null for an operation's.</summary>
    public LongStep? Step { get; private init; }

    /// <summary>What the ledger holds from the record to the outcome where no unit of work does between them (a long step's): its own.</summary>
    public Beside? Held { get; set; }

    /// <summary>What sends it, as a refusal names it.</summary>
    public override string ToString() => Step is { } step ? $"{step.Process}'s long step {step.Step}" : $"{Operation}'s handler";
}

/// <summary>
/// A job's run marked as having handed an unbilled send that changes a vendor (<c>Acts.ByKey</c>, <c>Acts.Idempotently</c>) to
/// the wire, so its end says it may have reached it: committed beside the run's unit, before the send leaves.
/// </summary>
internal interface IJobReach
{
    /// <summary>Committed, or thrown: <see cref="AttemptSuperseded"/> for an attempt no longer running, anything else when it couldn't be.</summary>
    Task ReachAsync(OperationContext call, JobLink job, CancellationToken ct);
}

/// <summary>
/// A provider's billed actions, registered by Levee.Http as its typed client is: what the database's start check knows a
/// billed send will need recorded, before the first one is sent.
/// </summary>
internal sealed record BilledActions(string Provider, IReadOnlyList<string> Actions);

/// <summary>
/// A billed send's record before it leaves: its connection the one its request named, or null for the provider's own
/// credentials; the send it's sent again after, the vendor having refused that one's credential; and the origin of the
/// tenant's endpoint it goes to, or null for the provider's own address.
/// </summary>
internal sealed record BilledSendStart(Guid Id, string Provider, string Action, string? Connection, Guid? RetryOf = null, string? Origin = null);

/// <summary>How a billed send ended: <see cref="BilledSend"/>'s outcome, status, failure and reach, and how many attempts it took.</summary>
internal sealed record BilledSendEnd(BilledOutcome Outcome, int? Status, string? Failure, bool MayHaveReached, int Attempts);
