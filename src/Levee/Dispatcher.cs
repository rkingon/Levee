using System.Diagnostics;
using System.Text.Json;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// Every operation, from every client and job, goes through here: find its contract, authorize the principal, open a unit
/// of work scoped and read-only as the contract says, admit, run its one handler, audit, commit. Each call gets its own DI
/// scope, shared by the unit of work and the handler. A subscription is authorized and scoped the same way as it opens.
/// In-process callers (the host, jobs) reach internal operations; clients reach them only through the <c>FromClient</c>
/// methods, which refuse them.
/// </summary>
[Brief("A record that outlives the operation's rollback (an attempt kept when it fails)",
    Shape = "An internal operation, sent through the Dispatcher as a SystemPrincipal by a Composition class implementing an Application interface the handler takes, who caused it (context.Principal.Subject) in its input: it commits in its own unit of work. Never for a billed send's record (Billed = true).",
    Index = "an internal operation a Composition class sends through the `Dispatcher`, behind an interface the handler takes",
    Doc = "docs/operations.md#A record that outlives its operation's rollback")]
public sealed partial class Dispatcher(IServiceScopeFactory scopes, OperationCatalog catalog, IAccessPolicy access, LeveeOptions options,
    TimeProvider time, ILogger<Dispatcher> log)
{
    public static readonly ActivitySource Source = new(LeveeTelemetry.ActivitySourceName, Telemetry.Version.Of);

    public OperationCatalog Catalog => catalog;

    public Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, Principal principal, CancellationToken ct) =>
        SendAsync(operation, principal, idempotencyKey: null, ct);

    /// <summary>
    /// As <see cref="SendAsync{TResult}(IOperation{TResult}, Principal, CancellationToken)"/>, retryable: a write sent again
    /// with the same <paramref name="idempotencyKey"/>, by the same caller in the same scope, gets the first result back
    /// instead of writing twice, and an equal request still in flight is waited for. What an app's own projection passes on
    /// from its caller (the <c>Idempotency-Key</c> header). A read ignores it.
    /// </summary>
    public async Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, Principal principal, string? idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(principal);
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Unknown(operation);
        }
        using var observed = Observe(Call.Send, descriptor, principal, entry: null);
        var result = await RunAsync(descriptor, operation, principal, wire: null, pinned: null, idempotencyKey, observed, ct);
        return result.IsSuccess ? Result<TResult>.Success((TResult)result.Value!) : result.Error;
    }

    /// <summary>
    /// As <see cref="SendAsync{TResult}(IOperation{TResult}, Principal, CancellationToken)"/>, answered with the scope it ran in:
    /// what a read of Levee's own beside it (a scheme's sealed secret) is held to, never the operation's scope taken again.
    /// With <paramref name="within"/>, refused before its handler runs unless that scope is exactly that partition; <paramref name="whole"/>,
    /// and its whole scope, no holder inside it.
    /// </summary>
    internal async Task<Result<(TResult Value, WorkScope Scope)>> SendScopedAsync<TResult>(IOperation<TResult> operation, Principal principal, CancellationToken ct,
        string? within = null, bool whole = false) =>
        (await SendTakingScopeAsync(operation, principal, ct, within, whole)).Answer;

    /// <summary>
    /// As <see cref="SendScopedAsync"/>, and whether it took a scope at all: false where it was refused before, so a
    /// <see cref="LeveeErrors.ScopeMissing"/> is its own input's, never one a read its handler sent answered.
    /// </summary>
    internal async Task<(Result<(TResult Value, WorkScope Scope)> Answer, bool Scoped)> SendTakingScopeAsync<TResult>(IOperation<TResult> operation, Principal principal,
        CancellationToken ct, string? within = null, bool whole = false)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(principal);
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return (Unknown(operation), false);
        }
        using var observed = Observe(Call.Send, descriptor, principal, entry: null);
        observed.Within = within;
        observed.Whole = whole;
        var result = await RunAsync(descriptor, operation, principal, wire: null, pinned: null, key: null, observed, ct);
        if (!result.IsSuccess)
        {
            return (result.Error, observed.Scope is not null);
        }
        return observed.Scope is { } scope
            ? (((TResult)result.Value!, scope), true)
            : throw new InvalidOperationException($"{descriptor.Name} answered with no scope taken.");
    }

    /// <summary>
    /// <paramref name="operation"/> done once for good under <paramref name="once"/>, in <paramref name="partition"/> alone and
    /// holding none (one held, or reaching every holder, is refused), whatever operation is made for it later: the claim is Levee's, named apart from every operation, kept with no lifetime,
    /// and committed in the write's own transaction, so a send after one that committed (concurrent, retried, or of an
    /// operation since renamed or reshaped) is answered <see cref="OnceSent.DoneBefore"/> and never runs, and one after the
    /// claim was burned (<see cref="BurnOnceAsync"/>) is answered <see cref="OnceSent.Burned"/>. A write only.
    /// <paramref name="alone"/> holds it to its own transaction: a write its handler sends, which would commit on its own, is
    /// refused, so a claim not committed means nothing of it did.
    /// </summary>
    internal async Task<OnceSent> SendOnceAsync(IOperation<Unit> operation, Principal principal, string partition, string once, CancellationToken ct,
        bool alone = false)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrEmpty(partition);
        ArgumentException.ThrowIfNullOrEmpty(once);
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return new OnceSent.Failed(Unknown(operation));
        }
        if (descriptor.ReadOnly)
        {
            throw new InvalidOperationException($"{descriptor.Name} is a read: only a write is sent once.");
        }
        // A once-send is held by its claim, and a destructive call keeps none: each is a call a person approves.
        if (descriptor.Destructive)
        {
            throw new InvalidOperationException(ApprovalChecks.SentOnce.Format(descriptor.Name));
        }
        using var observed = Observe(Call.Send, descriptor, principal, entry: null);
        var claim = new SentOnce(once, partition, alone);
        observed.Once = claim;
        if (alone)
        {
            observed.Within = partition;
        }
        var result = await RunAsync(descriptor, operation, principal, wire: null, pinned: null, once, observed, ct);
        switch (observed.Claim)
        {
            case IdempotencyClaim.Mismatch:
                return new OnceSent.Burned();
            case IdempotencyClaim.Kept or IdempotencyClaim.Replayed:
                return new OnceSent.DoneBefore();
        }
        if (result.IsSuccess)
        {
            return new OnceSent.Done();
        }
        // Refused before its claim was read (an admission that reads what the first send made, an input whose wire resolves
        // another scope now): whether one committed, or the claim was burned, is the claim's to say, never the refusal's.
        return observed.Claim is null
            ? await SentOnceStateAsync(principal, partition, once, ct) switch
            {
                SentOnceState.Committed => new OnceSent.DoneBefore(),
                SentOnceState.Burned => new OnceSent.Burned(),
                _ => new OnceSent.Failed(result.Error),
            }
            : new OnceSent.Failed(result.Error);
    }

    /// <summary>
    /// Whether a once-send under <paramref name="once"/> committed in <paramref name="partition"/>, as
    /// <see cref="SendOnceAsync"/> claims it: so a send that won't run now still acknowledges one that did.
    /// </summary>
    internal async Task<bool> SentOnceAsync(Principal principal, string partition, string once, CancellationToken ct) =>
        await SentOnceStateAsync(principal, partition, once, ct) == SentOnceState.Committed;

    /// <summary>
    /// What <paramref name="once"/>'s claim in <paramref name="partition"/> holds: nothing, a send that committed, or a burn;
    /// read in a transaction that commits nothing.
    /// </summary>
    internal async Task<SentOnceState> SentOnceStateAsync(Principal principal, string partition, string once, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrEmpty(partition);
        ArgumentException.ThrowIfNullOrEmpty(once);
        await using var services = OwnedScope.Of(scopes, log, OnceSent.Operation);
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        await using var unit = await factory.BeginAsync(new WorkScope(partition, ReadOnly: false), principal, Unwitnessed.Instance, ct);
        return await unit.ClaimAsync(new SentOnce(once, partition).Key(principal), ct) switch
        {
            IdempotencyClaim.Claimed => SentOnceState.Absent,
            IdempotencyClaim.Mismatch => SentOnceState.Burned,
            _ => SentOnceState.Committed,
        };
    }

    /// <summary>
    /// <paramref name="once"/>'s claim in <paramref name="partition"/> taken for nothing, committed, so no send under it ever
    /// runs: the refusal of what it would have done, fenced where its success would commit. Answers the claim as it now is:
    /// burned, here or before, or a send that committed first.
    /// </summary>
    internal async Task<SentOnceState> BurnOnceAsync(Principal principal, string partition, string once, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrEmpty(partition);
        ArgumentException.ThrowIfNullOrEmpty(once);
        await using var services = OwnedScope.Of(scopes, log, OnceSent.Operation);
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        await using var unit = await factory.BeginAsync(new WorkScope(partition, ReadOnly: false), principal, Unwitnessed.Instance, ct);
        var burn = SentOnce.Burn(once, principal);
        switch (await unit.ClaimAsync(burn, ct))
        {
            case IdempotencyClaim.Claimed:
                unit.Keep(burn, null);
                await unit.CommitAsync(ct);
                return SentOnceState.Burned;
            case IdempotencyClaim.Mismatch:
                return SentOnceState.Committed;
            default:
                return SentOnceState.Burned;
        }
    }

    /// <summary>
    /// An operation by name, its input and result as JSON, in-process: internal operations included (jobs run them).
    /// <paramref name="entry"/> is the entry point sending it, as every internal send names its own.
    /// </summary>
    internal Task<Result<JsonElement>> SendJsonAsync(Entry entry, string name, JsonElement input, Principal principal, CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: false), input, principal, pinned: null, key: null, enqueuedBy: default, ct);

    /// <summary>
    /// As <see cref="SendJsonAsync(Entry, string, JsonElement, Principal, CancellationToken)"/>, for a job's run: in the caller's
    /// scope as it was then, its span linked to <paramref name="enqueuedBy"/>, the one that asked; its deadline, its attempt's
    /// lock, and its end, held by <paramref name="job"/>.
    /// </summary>
    internal Task<Result<JsonElement>> SendJsonAsync(Entry entry, string name, JsonElement input, Principal principal, string? pinned, ActivityContext enqueuedBy,
        JobRun job, CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: false), input, principal, pinned, key: null, enqueuedBy, ct, job: job);

    /// <summary>As <see cref="SendJsonAsync(Entry, string, JsonElement, Principal, CancellationToken)"/>, for a client: what a projection sends. Internal operations aren't there.</summary>
    internal Task<Result<JsonElement>> SendFromClientAsync(Entry entry, string name, JsonElement input, Principal principal, CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: true), input, principal, pinned: null, key: null, enqueuedBy: default, ct);

    /// <summary>As <see cref="SendFromClientAsync(Entry, string, JsonElement, Principal, CancellationToken)"/>, with the client's idempotency key.</summary>
    internal Task<Result<JsonElement>> SendFromClientAsync(Entry entry, string name, JsonElement input, Principal principal, string? idempotencyKey, CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: true), input, principal, pinned: null, idempotencyKey, enqueuedBy: default, ct);

    /// <summary>As the other, for a request to <paramref name="http"/>'s route: what its audit record and its event say it came by.</summary>
    internal Task<Result<JsonElement>> SendFromClientAsync(Entry entry, string name, JsonElement input, Principal principal, string? idempotencyKey, HttpArrival http,
        CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: true), input, principal, pinned: null, idempotencyKey, enqueuedBy: default, ct, http);

    /// <summary>
    /// A typed operation an app's own route bound, answered as the wire its result was written as: so a converter writes it
    /// once and a null answer is JSON's <c>null</c>. Internal operations included, as an app's own route may send them.
    /// </summary>
    internal async Task<Result<JsonElement>> SendBoundAsync(IOperation operation, Principal principal, string? idempotencyKey, HttpArrival http,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(principal);
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Unknown(operation);
        }
        using var observed = Observe(Call.Send, descriptor, principal, Entry.Http, http: http);
        // Taken as a typed send is (a refusal of its input told and ended as one), answered as a JSON send is.
        var result = await RunAsync(descriptor, operation, principal, wire: null, pinned: null, idempotencyKey, observed, ct, answerWire: true);
        return result.IsSuccess ? (JsonElement)result.Value! : result.Error;
    }

    /// <summary>
    /// Observed from the moment its contract is found, so what's refused before it runs (its input, its scope) is a call too.
    /// <paramref name="entry"/> is the entry point that sent it; null for the public sends, whose entry is what sent them: a
    /// handler, a check, a process's run, or else the app's own code.
    /// </summary>
    private Observation Observe(Call call, OperationDescriptor descriptor, Principal? principal, Entry? entry, ActivityContext enqueuedBy = default,
        HttpArrival? http = null, JobRun? job = null)
    {
        var sender = SenderOf(principal);
        var sentBy = AmbientOperation.Current as OperationContext;
        var readFrom = (AmbientOperation.Current as SubscriptionContext)?.Reader;
        var caller = AmbientOperation.Caller;
        var inCall = AmbientOperation.InCall;
        var admitting = AmbientOperation.CheckedFor;
        var attempt = job?.Attempt is { Dispatched: false } running ? running : null;
        var observed = Observation.Start(call, descriptor, principal, sender, entry ?? EntryOf(sender), CredentialOf(principal), http, catalog, time, log, Events,
            enqueuedBy, Dev, attempt?.Capture);
        // A job's attempt is the call it dispatches, its record linked already to the call that enqueued it.
        attempt?.Dispatched = true;
        if (attempt is null && observed.Dev is { } capture)
        {
            capture.LinkedCallId = job?.LinkedCall;
        }
        observed.SentBy = sentBy;
        observed.ReadFrom = readFrom;
        observed.Caller = caller;
        observed.InCall = inCall;
        observed.AdmittedFor = admitting;
        return observed;
    }

    /// <summary>
    /// A call in <paramref name="scope"/> is part of <paramref name="above"/> and every read that one is part of, however many sends,
    /// admissions or streams up: each whose key holds no generation of that scope keeps nothing.
    /// </summary>
    private static void ReadsIn(OperationContext? above, WorkScope scope)
    {
        for (; above is not null; above = above.PartOf)
        {
            if (!ReadCacheKeys.Covers(above.Scope, scope))
            {
                above.ReadsBeyondItsPartition = true;
            }
        }
    }

    // How each job's or process's run was established: its enqueuer's, kept with it, whoever the run is restored as.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, StrongBox<CredentialKind?>> Credited = [];

    /// <summary>
    /// Records <paramref name="principal"/> as established the way its enqueuer was: a job's or a process's run, whose own
    /// principal (a <see cref="JobPrincipal"/>, or the app's restored by <see cref="IJobPrincipals"/>) doesn't decide it.
    /// </summary>
    internal static void Credit(Principal principal, CredentialKind? credential) => Credited.AddOrUpdate(principal, new StrongBox<CredentialKind?>(credential));

    /// <summary>Whether <paramref name="principal"/> is a job's or a process's run, restored from what its enqueuer was.</summary>
    internal static bool Restored(Principal principal) => Credited.TryGetValue(principal, out _);

    // Who each job's or process's run is recorded as: its enqueuer's kind, kept with it where the run's own principal would say
    // another (a connection's job, which runs with no authority of the system's but is no person's either).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, StrongBox<SubjectKind>> Recorded = [];

    /// <summary>Records what <paramref name="principal"/> runs is recorded as <paramref name="kind"/>, where its enqueuer's kept one; nothing for null.</summary>
    internal static void RecordAs(Principal principal, SubjectKind? kind)
    {
        if (kind is { } recorded)
        {
            Recorded.AddOrUpdate(principal, new StrongBox<SubjectKind>(recorded));
        }
    }

    /// <summary>Who <paramref name="principal"/> is recorded as: as its run was recorded, or as it says.</summary>
    internal static SubjectKind KindOf(Principal principal) => Recorded.TryGetValue(principal, out var recorded) ? recorded.Value : principal.Kind;

    /// <summary>
    /// The kind a job enqueued by <paramref name="caller"/> keeps, where the job's own principal (the system's, or a user's, as
    /// <paramref name="system"/> says) would be recorded otherwise; null where it would be recorded the same.
    /// </summary>
    internal static SubjectKind? KeptKind(Principal caller, bool system) =>
        KindOf(caller) is var kind && kind != (system ? SubjectKind.System : SubjectKind.User) ? kind : null;

    /// <summary>How <paramref name="principal"/> was established: as its run was credited, or as it says.</summary>
    internal static CredentialKind? CredentialOf(Principal? principal) =>
        principal is null ? null : Credited.TryGetValue(principal, out var credited) ? credited.Value : principal.Credential;

    private static Entry EntryOf(Sender? sender) => sender?.By switch
    {
        Sender.Kind.Handler => AmbientOperation.Current is SubscriptionContext ? Entry.Subscription : Entry.Operation,
        Sender.Kind.Check => Entry.Check,
        Sender.Kind.Process => Entry.Process,
        _ => Entry.App,
    };

    /// <summary>Where observed product events go, where the app drains them (Levee.Events); null when it doesn't.</summary>
    internal ObservedEvents? Events { get; set; }

    /// <summary>Where what each call did goes under <c>dotnet levee dev</c>; null in every other Host, which then captures nothing.</summary>
    internal DevSink? Dev { get; set; }

    /// <summary>Whether an <see cref="IOperationOutcome"/> is told results: a read's is redacted for it only then.</summary>
    internal bool KeepsResults { get; set; }

    /// <summary>
    /// What a call is sent from, read before anything of it runs: a handler, a check, a task one of them left running, or a
    /// process's run (by its principal, as its attempt and scope are, so a helper it hands the principal to counts too).
    /// </summary>
    private static Sender? SenderOf(Principal? principal) =>
        AmbientOperation.Current is { } handler ? Sender.Of(handler.Descriptor)
        : AmbientOperation.Checking ? Sender.Check
        : AmbientOperation.Expired ? Sender.Ended
        : principal is not null && Runs.TryGetValue(principal, out _) ? Sender.Process
        : null;

    /// <summary>
    /// A call sent from inside another (its handler, or a check) does nothing its sender doesn't declare: a bug, thrown before
    /// its handler runs (see <see cref="Sender.Exceeds"/>). The sender is the one <see cref="Observe"/> read: from then on the
    /// call's own observation holds no operation current.
    /// </summary>
    private static void HoldToSender(OperationDescriptor descriptor, Observation observed)
    {
        if (observed.SentFrom?.Exceeds(descriptor) is { } exceeds)
        {
            throw new InvalidOperationException(exceeds);
        }
        // A person's consent for a holder begins and finishes that holder's grant, sent by the person alone: it sends nothing else
        // on as the holder's, and nothing sends it.
        if (observed.SentBy is { Scope.Consenting: true } consenting)
        {
            throw new InvalidOperationException(HolderConsentChecks.ConsentingSends.Format(consenting.Descriptor.Name, descriptor.Name, consenting.Scope.Holder));
        }
        if (descriptor.Holders == Holders.Consent && observed.SentBy is { } sending)
        {
            throw new InvalidOperationException(HolderConsentChecks.ConsentSent.Format(sending.Descriptor.Name, descriptor.Name));
        }
        if (observed.SentBy is { Scope.Parent: not null, Descriptor.ReadOnly: false } from)
        {
            throw new InvalidOperationException(MembershipChecks.AtParentWrite.Format(from.Descriptor.Name, $"sends {descriptor.Name}",
                "send it from the caller once this write has committed, or from a partition's write"));
        }
        if (descriptor.EndsPartition && observed.SentBy is { } outer)
        {
            throw new InvalidOperationException(MembershipChecks.EndSent.Format(descriptor.Name, outer.Descriptor.Name));
        }
        // The ending holds its partition from every other write until it commits: one it sends would wait on it.
        if (!descriptor.ReadOnly && Ending(observed.SentBy) is { } ending)
        {
            throw new InvalidOperationException(MembershipChecks.EndingSends.Format(ending.Descriptor.Name, descriptor.Name));
        }
        // An account's ending holds its person's memberships and subject until it commits: a write it sends could wait on them.
        if (!descriptor.ReadOnly && EndingAccount(observed.SentBy) is { } closing)
        {
            throw new InvalidOperationException(AccountChecks.EndingSends.Format(closing.Descriptor.Name, descriptor.Name));
        }
        // A parent's turn, and the membership rows it changed, are held until the sender commits: a write's pin could wait on them forever.
        if (!descriptor.ReadOnly && HoldingParentTurn(observed.SentBy) is { } holder)
        {
            throw new InvalidOperationException(MembershipChecks.ParentTurnHeldSend.Format(holder.Descriptor.Name, descriptor.Name));
        }
        // Sent from inside another operation, it could wait on a membership row its sender holds until it commits.
        if (descriptor.Level == ScopeLevel.Parent && !descriptor.ReadOnly && observed.SentBy is { } sender)
        {
            throw new InvalidOperationException(MembershipChecks.ParentWriteSent.Format(sender.Descriptor.Name, descriptor.Name));
        }
    }

    /// <summary>The operation sending, or one above it, that ends its partition: null where none does.</summary>
    private static OperationContext? Ending(OperationContext? sending)
    {
        for (var above = sending; above is not null; above = above.SentBy)
        {
            if (above.Descriptor.EndsPartition)
            {
                return above;
            }
        }
        return null;
    }

    /// <summary>The operation sending, or one above it, that ended its caller's account: null where none did.</summary>
    private static OperationContext? EndingAccount(OperationContext? sending)
    {
        for (var above = sending; above is not null; above = above.SentBy)
        {
            if (above.EndsAccount)
            {
                return above;
            }
        }
        return null;
    }

    /// <summary>The operation sending, or one above it, whose transaction took a parent's turn by naming the parent: null where none did.</summary>
    private static OperationContext? HoldingParentTurn(OperationContext? sending)
    {
        for (var above = sending; above is not null; above = above.SentBy)
        {
            if (above.HoldsParentTurn)
            {
                return above;
            }
        }
        return null;
    }

    /// <summary>The input of a call by name, its refusal ending the call: sent when it streams, opened when it answers once, or not its contract.</summary>
    private Result<IOperation> ReadInput(OperationDescriptor descriptor, JsonElement input, Observation observed)
    {
        var read = (observed.Call == Call.Open, descriptor.Streams) switch
        {
            (true, false) => Error.Validation(LeveeErrors.AnswersOnce, $"{descriptor.Name} answers once: send it."),
            (false, true) => Error.Validation(LeveeErrors.Streams, $"{descriptor.Name} streams: subscribe to it."),
            _ => ContractWire.ReadInput(descriptor, input, e => LogInputRefused(log, e, descriptor.Name)),
        };
        if (!read.IsSuccess)
        {
            observed.End(read.Error);
        }
        return read;
    }

    private Result<OperationDescriptor> Find(string name, bool fromClient) =>
        catalog.Find(name) is { } found && !(fromClient && found.Internal)
            ? found
            : Error.NotFound(LeveeErrors.UnknownOperation, $"There's no operation {name}.");

    /// <summary>A bug: logged once with everything, answered with nothing but the trace to find it by.</summary>
    private Result<(JsonElement Wire, IOperation Read)> Snapshot(OperationDescriptor descriptor, IOperation operation)
    {
        try
        {
            return ContractWire.Snapshot(descriptor, operation);
        }
        catch (UnsetValueObjectException e)
        {
            return Unexpected(e, descriptor);
        }
    }

    /// <summary>A failure as its contract holds it: one it doesn't declare is logged, or answered as the bug it is where a test refuses them.</summary>
    private Error HeldToContract(OperationDescriptor descriptor, Error error)
    {
        if (descriptor.Declares(error.Code))
        {
            return error;
        }
        if (options.RefuseUndeclaredErrors)
        {
            // A test switch: the answer names what to declare, where production would only log it.
            var undeclared = Unexpected(new InvalidOperationException($"{descriptor.Name} failed with {error.Code}, which its contract doesn't declare."), descriptor);
            return undeclared with
            {
                Message = error.SaidBy is { } platform
                    ? $"{descriptor.Name} failed with '{error.Code}', which {platform} answered and it doesn't declare. Fix: answer it in the app's own words where its adapter calls it, .MapRefusals(e => e.Code switch {{ \"{error.Code}\" => <YourError>, _ => null }}). ({undeclared.Trace})"
                    : $"{descriptor.Name} failed with '{error.Code}', which it doesn't declare: add it to [Operation(..., Errors = [...])]. ({undeclared.Trace})",
            };
        }
        LogUndeclaredError(log, descriptor.Name, error.Code);
        return error;
    }

    /// <summary>An operation the catalog doesn't hold, which fails a source's filter whose lookup sent it.</summary>
    private static Error Unknown(object operation)
    {
        AmbientOperation.Filtering?.Fail();
        return Error.NotFound(LeveeErrors.UnknownOperation, $"{operation.GetType().Name} isn't in the catalog.");
    }

    private Error Unexpected(Exception exception, OperationDescriptor descriptor)
    {
        var trace = Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString();
        // A filter's lookup runs on a delivery not kept: its exception's message may carry the payload, so only its type is said.
        if (AmbientOperation.Filtering is not null)
        {
            LogUnexpectedFiltering(log, descriptor.Name, trace, exception.GetType().Name);
        }
        else
        {
            LogUnexpected(log, exception, descriptor.Name, trace);
        }
        return Error.Internal(trace, repeats: RepeatedBugException.In(exception));
    }

    private async Task<Result<JsonElement>> SendFoundAsync(Entry entry, Result<OperationDescriptor> found, JsonElement input, Principal principal,
        string? pinned, string? key, ActivityContext enqueuedBy, CancellationToken ct, HttpArrival? http = null, JobRun? job = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!found.IsSuccess)
        {
            AmbientOperation.Filtering?.Fail();
            return found.Error;
        }
        var descriptor = found.Value;
        using var observed = Observe(Call.Send, descriptor, principal, entry, enqueuedBy, http, job);
        var operation = ReadInput(descriptor, input, observed);
        if (!operation.IsSuccess)
        {
            AmbientOperation.Filtering?.Fail();
            return operation.Error;
        }
        var result = await RunAsync(descriptor, operation.Value, principal, input, pinned, key, observed, ct, job: job);
        return result.IsSuccess ? (JsonElement)result.Value! : result.Error;
    }

    // The principal a process runs as, held to the scope it was started in, by whatever path it reaches the dispatcher: the
    // process's own context, or a helper it hands the principal to. Keyed by the instance, which only the process holds.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, WorkScope> Confined = [];

    /// <summary>
    /// Holds <paramref name="principal"/> to <paramref name="scope"/>: every operation it sends from now on runs there,
    /// whatever it declares (its input's scope, its caller's, none, the platform's), though the access policy might let the
    /// caller elsewhere. A process started by the platform isn't confined: it may act in any scope, as the platform could.
    /// </summary>
    internal static void Confine(Principal principal, WorkScope scope) => Confined.AddOrUpdate(principal, scope);

    /// <summary>The scope <paramref name="principal"/>'s process holds it to; null when it runs for none, or the platform's.</summary>
    internal static WorkScope? ConfinedTo(Principal principal) => Confined.TryGetValue(principal, out var to) ? to : null;

    /// <summary>
    /// Where a long step reads a credential it's handed: where its process is held (the platform's, where it isn't), refused
    /// where its caller may never act there, its credential's limits don't reach, or its process wasn't confined there.
    /// </summary>
    internal static Result<WorkScope> HandoverScope(string what, Principal caller, WorkScope? held)
    {
        var at = held is null ? new WorkScope(null, ReadOnly: false) : held with { ReadOnly = false };
        if ((CallerRefused(what, caller, at) ?? CredentialLimits.RefusesScope(what, caller, at)) is { } refused)
        {
            return refused;
        }
        var confined = Confined.TryGetValue(caller, out var to);
        return confined != (held is not null) || (confined && (to!.Key != at.Key || to.Unscoped != at.Unscoped || to.Parent != at.Parent || to.Holder != at.Holder
                || to.EveryHolder != at.EveryHolder))
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{what} would be read outside the scope its process was started in.")
            : at;
    }

    // A process's run, by its own principal, as its confinement is: a helper it hands the principal to sends through the same
    // lock, and under the same keys, as its context does.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, ProcessRun> Runs = [];

    /// <summary>
    /// Holds every write <paramref name="principal"/> sends to its process's <paramref name="run"/>: its attempt's lock runs
    /// first in each write's transaction, so a superseded run's write can't commit; and a write sent in a step is keyed by
    /// the process, the step and what it is, so a rerun of the step is answered what it committed.
    /// </summary>
    internal static void HoldToAttempt(Principal principal, ProcessRun run) => Runs.AddOrUpdate(principal, run);

    // Levee's own platform work, which enqueues nothing: who its unit of work runs as.
    private static readonly SystemPrincipal Sweeper = new("levee.process-keys");

    /// <summary>
    /// Removes the keys processes in <paramref name="jobs"/> kept for their steps' writes once each process's job's
    /// row is gone: Oxbow may run a job again in any state it keeps, completed included. Never from a run. Across every scope,
    /// where a platform process's writes may be. Oxbow's table is read by the owner of Levee's functions, only one the owner
    /// named (<c>LeveeSchema.ProcessJobTable</c>), and the sweep is refused, deleting nothing, where row-level security
    /// would hide a job from it: the runtime role reads none of the table. Every key past its lifetime goes with them, once
    /// the owner has upgraded Levee's schema. Then, in a unit of its own, each kept table's rows of an ended partition past
    /// the period it's kept for.
    /// </summary>
    internal async Task SweepProcessKeysAsync(string jobs, CancellationToken ct)
    {
        await using (var services = OwnedScope.Of(scopes, log, "processes' keys"))
        {
            await using var unit = await services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(null, ReadOnly: false), Sweeper, Unwitnessed.Instance, ct);
            await unit.SweepProcessKeysAsync(jobs, ct);
            await unit.CommitAsync(ct);
        }
        await using (var services = OwnedScope.Of(scopes, log, "kept rows past their period"))
        {
            await using var unit = await services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(null, ReadOnly: false), Sweeper, Unwitnessed.Instance, ct);
            await unit.ExpireKeptAsync(ct);
            await unit.CommitAsync(ct);
        }
    }

    /// <summary>
    /// <paramref name="run"/> in a unit of work of its own, as <paramref name="principal"/> in <paramref name="scope"/>, committed
    /// once it returns: Levee's own bookkeeping, which runs no operation (a job's end decided, looked up, refused).
    /// </summary>
    internal async Task<T> InUnitAsync<T>(WorkScope scope, Principal principal, string what, Func<IServiceProvider, CancellationToken, Task<T>> run,
        CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, what);
        await using var unit = await services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(scope, principal, Unwitnessed.Instance, ct);
        var value = await run(services.ServiceProvider, ct);
        await unit.CommitAsync(ct);
        return value;
    }

    /// <summary>
    /// As <see cref="InUnitAsync{T}"/>, answering the unit's refusal as it opens (a member no longer one there) where it would
    /// throw it: what Levee records of a job's end is then recorded as refused, never retried as if it might still open.
    /// </summary>
    internal Task<Result<T>> InUnitOrRefusedAsync<T>(WorkScope scope, Principal principal, string what, Func<IServiceProvider, CancellationToken, Task<T>> run,
        CancellationToken ct) =>
        InUnitOrRefusedAsync(scope, principal, what, (_, services, t) => run(services, t), ct);

    /// <summary>
    /// A unit of work opened as <paramref name="principal"/>; where its open is refused and the principal is a process's run, the
    /// run is told (<see cref="ProcessRun.Opened"/>), so a refusal of its partition's ending at any open, a send's check, its
    /// call, a long step's read, ends it.
    /// </summary>
    internal static async Task<IUnitOfWork> OpenAsync(IUnitOfWorkFactory factory, WorkScope scope, Principal principal, ITransactionWitness witness, CancellationToken ct,
        JoinRequest? join = null)
    {
        try
        {
            return await factory.BeginAsync(scope, principal, witness, ct, join);
        }
        catch (Exception e) when (Runs.TryGetValue(principal, out var run) && factory.Classify(e) is { } refused)
        {
            run.Opened(scope, refused);
            throw;
        }
    }

    /// <summary>
    /// Whether the partition a process's run is held to (<paramref name="held"/>) has ended, read as the run's caller in a unit
    /// of its own there: its fence's read, in the unit's snapshot, so an ending not yet committed isn't seen. Its refused open
    /// marks the run ended (<see cref="ProcessRun.Opened"/>); any other refusal reads as not ended; a failure to read is thrown,
    /// never answered as either.
    /// </summary>
    internal async Task<Error?> PartitionEndedAsync(Principal principal, WorkScope held, CancellationToken ct)
    {
        var read = await InUnitOrRefusedAsync(held with { ReadOnly = true }, principal, "a process's partition", (_, _) => Task.FromResult(true), ct);
        return read.IsSuccess || read.Error.Code != LeveeErrors.PartitionEnded ? null : read.Error;
    }

    /// <summary>As the other, handing <paramref name="run"/> the unit too: for a write of Levee's own beside it (a long step's billed send's record) that must commit in the transaction the run's hold is taken in.</summary>
    internal async Task<Result<T>> InUnitOrRefusedAsync<T>(WorkScope scope, Principal principal, string what, Func<IUnitOfWork, IServiceProvider, CancellationToken, Task<T>> run,
        CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, what);
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        IUnitOfWork unit;
        try
        {
            unit = await OpenAsync(factory, scope, principal, Unwitnessed.Instance, ct);
        }
        catch (Exception e) when (factory.Classify(e) is { Kind: ErrorKind.Forbidden } refused)
        {
            return refused;
        }
        await using (unit)
        {
            var value = await run(unit, services.ServiceProvider, ct);
            await unit.CommitAsync(ct);
            return Result<T>.Success(value);
        }
    }

    // Every way in (a send, an enqueue, a subscription's opening) is held here: to a process's scope, and to a delivery's binding.
    private static Result<WorkScope> Confine(Result<WorkScope> scoped, OperationDescriptor descriptor, Principal principal) =>
        HoldToBinding(ConfineToProcess(scoped, descriptor, principal), descriptor, principal);

    private static Result<WorkScope> ConfineToProcess(Result<WorkScope> scoped, OperationDescriptor descriptor, Principal principal) =>
        scoped.IsSuccess && Confined.TryGetValue(principal, out var to)
            && (scoped.Value.Key != to.Key || scoped.Value.Unscoped != to.Unscoped || scoped.Value.Parent != to.Parent || scoped.Value.Holder != to.Holder
                || scoped.Value.EveryHolder != to.EveryHolder)
            ? Error.Forbidden(LeveeErrors.ScopeViolation,
                $"{descriptor.Name} would run {(scoped.Value.Key is { } key ? $"in {key}" : scoped.Value.Unscoped ? "in no one's scope" : "across every scope")}"
                + $"{(scoped.Value.Holder is { } holder ? $" holding {holder}" : scoped.Value.EveryHolder ? " reaching every holder" : "")}, outside the scope (or the holder) its process was started in.")
            : scoped;

    /// <summary>
    /// What a read held to a partition (<see cref="OperationContext.HeldTo"/>) refuses of what it sends, opens or reads: anything
    /// but that partition's own key or no one's scope.
    /// </summary>
    private static Error? HeldAway(OperationContext? reader, OperationDescriptor descriptor, WorkScope scope, string how) =>
        reader?.HeldTo is { } heldTo && !heldTo.Admits(scope)
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name}, {how} a read held to {heldTo}, would run in {scope.Key ?? "every scope"}.")
            : null;

    private Task<Result<object?>> RunAsync(OperationDescriptor descriptor, IOperation operation, Principal principal,
        JsonElement? wire, string? pinned, string? key, Observation observed, CancellationToken ct, bool answerWire = false, JobRun? job = null) =>
        AmbientOperation.Filtering is { } filtering
            ? FilteredAsync(filtering, descriptor, () => RunHeldAsync(descriptor, operation, principal, wire, pinned, key, observed, answerWire, job, ct))
            : RunHeldAsync(descriptor, operation, principal, wire, pinned, key, observed, answerWire, job, ct);

    /// <summary>
    /// What a source's filter sends, at any depth and as anyone: a read alone, bounded with its source's other filters' reads,
    /// and any that fails or throws fails the filter's lookup, so it can't decline on a read it didn't have.
    /// </summary>
    private static async Task<Result<object?>> FilteredAsync(InboundFiltering filtering, OperationDescriptor descriptor, Func<Task<Result<object?>>> run)
    {
        if (!descriptor.ReadOnly)
        {
            throw filtering.Refuse(InboundChecks.FilterWrites.Format(filtering.Source, descriptor.Name));
        }
        if (!filtering.Began())
        {
            return Error.Unavailable(LeveeErrors.InboundFilterBusy, $"{descriptor.Name} was sent by {filtering.Source}'s filter past the lookups its filters may have running at once.");
        }
        try
        {
            var result = await run();
            if (!result.IsSuccess)
            {
                filtering.Fail();
            }
            return result;
        }
        catch
        {
            filtering.Fail();
            throw;
        }
        finally
        {
            filtering.Ended();
        }
    }

    // wire: the input as it was received, for an operation sent as JSON, which is answered as JSON; null for one sent typed,
    // which answerWire answers as JSON too.
    private async Task<Result<object?>> RunHeldAsync(OperationDescriptor descriptor, IOperation operation, Principal principal,
        JsonElement? wire, string? pinned, string? key, Observation observed, bool answerWire, JobRun? job, CancellationToken ct)
    {
        var run = Runs.TryGetValue(principal, out var held) ? held : null;
        // A typed input is taken once, before any transaction opens: written and read back as the wire would (refused as it
        // would, if it holds what its own type refuses), and what's read back is what everything after reads.
        var sent = wire ?? default;
        Result<object?>? refused = null;
        if (wire is null)
        {
            var snapshot = Snapshot(descriptor, operation);
            if (snapshot.IsSuccess)
            {
                (sent, operation) = snapshot.Value;
            }
            else
            {
                refused = snapshot.Error;
            }
        }
        Result<WorkScope> Scope()
        {
            var scoped = Confine(ScopeOf(descriptor, operation, principal, pinned), descriptor, principal);
            if (!scoped.IsSuccess || job is null)
            {
                return scoped;
            }
            var at = scoped.Value;
            // A row that kept no holder (queued before 0.17, or before targets) was authorized holding none, reaching no one else's.
            var (holder, every) = (job.Target?.Holder, job.Target?.EveryHolder == true);
            // A job runs where it was authorized, and a discard records its job's end there, never where its input now points.
            return job.Target is { } target && (at.Key != target.Key || at.Platform != target.Platform || at.Unscoped != target.Unscoped)
                // A discard holds its job's holder, and reaches every holder only where its job did.
                || at.Holder != holder || (job.Discarding ? at.EveryHolder && !every : at.EveryHolder != every)
                ? Error.Forbidden(LeveeErrors.ScopeViolation, job.Discarding
                    ? $"{descriptor.Name}, a job's discard, would run outside the scope its job was authorized in."
                    : $"{descriptor.Name}, a job, would run outside the scope it was authorized in.")
                : scoped;
        }
        var scoped = Scope();
        if (!scoped.IsSuccess)
        {
            observed.Dev?.Step(DevStepName.Scope, DevCapture.Mark(), $"refused: {Telemetry.Bounded(scoped.Error.Code, descriptor, catalog)}");
            // Refused for whom its caller holds: a read it's part of, whatever it does with the refusal, is answered for that holder alone.
            if (scoped.Error.Code == LeveeErrors.HolderElsewhere)
            {
                observed.PartOf?.ReadsBeyondEveryPartition();
            }
        }
        if (scoped.IsSuccess)
        {
            observed.Scoped(scoped.Value);
            ReadsIn(observed.PartOf, scoped.Value);
            // Judged on the operation as it runs, read back from its wire: a claim kept in another partition would be another claim.
            if (observed.Once is { } sentOnce && scoped.Value.Key != sentOnce.Partition)
            {
                refused ??= Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name}, sent once in {sentOnce.Partition}, would run in {scoped.Value.Key ?? "no partition"}.");
            }
            // Its claim is read back and burned holding none (SentOnceStateAsync, BurnOnceAsync): one kept under a holder would read as never sent.
            if (observed.Once is not null && (scoped.Value.Holder is not null || scoped.Value.EveryHolder))
            {
                refused ??= Error.Forbidden(LeveeErrors.ScopeViolation,
                    $"{descriptor.Name}, sent once, would hold {(scoped.Value.EveryHolder ? "every holder" : scoped.Value.Holder)}: a once-send runs in its partition holding none.");
            }
            if (observed.Within is { } within && (scoped.Value.Key != within || scoped.Value.Unscoped || scoped.Value.Parent is not null
                || (observed.Whole && (scoped.Value.Holder is not null || scoped.Value.EveryHolder))))
            {
                refused ??= Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name}, sent for {within} alone, would run in {scoped.Value.Key ?? "no partition"}.");
            }
            // Both holds at once: a send for a partition of its own, from inside a held read, narrows that hold and never moves it.
            if (HeldAway(observed.PartOf, descriptor, scoped.Value, "sent from") is { } away)
            {
                refused ??= away;
            }
        }
        // A process whose partition a unit's open found ended: nothing of its run follows, whoever sends as it.
        if (run?.Ended is { } ended)
        {
            refused ??= ended;
        }
        // Redacted once, for the audit and the outcome both.
        string? input = null;
        try
        {
            input = refused is null ? Redact(operation) : null;
        }
        catch (Exception)
        {
            // Unredactable (a getter that throws): a bug, which the audit's own redaction fails on.
        }
        observed.Input = input;
        if (refused is null && key is not null && !descriptor.ReadOnly)
        {
            if (!IsKey(key))
            {
                refused = Error.Validation(LeveeErrors.InvalidIdempotencyKey,
                    $"{descriptor.Name}'s idempotency key isn't one: 1 to 255 characters, none of them a control character.");
            }
            // A key is its sender's: every anonymous caller is one subject, so one's key would answer another's request.
            else if (principal is AnonymousPrincipal)
            {
                refused = Error.Validation(LeveeErrors.InvalidIdempotencyKey,
                    $"{descriptor.Name} was sent with an idempotency key by no one: a key is held by a caller who signs in.");
            }
        }
        StepKey? step = null;
        var taken = false;
        Result<object?> result = Error.Uninitialized;
        try
        {
            HoldToSender(descriptor, observed);
            HoldToDelivery(descriptor, observed, principal);
            if (observed.SentBy is { Discarding: true } discarding && !descriptor.ReadOnly)
            {
                throw new InvalidOperationException(JobEndChecks.DiscardSendsWrite.Format(discarding.Descriptor.Name, descriptor.Name));
            }
            // A write the run sends in a step: kept under the step's key, of what it is, the caller's own key, if any, part of it. One a
            // keyed write's handler sends is that write's child, kept by its place below, whoever it's sent as.
            var parent = observed.SentBy?.Keyed;
            if (parent is { Alone: true } && !descriptor.ReadOnly)
            {
                throw new InvalidOperationException(OnceChecks.AloneSendsWrite.Format(observed.SentBy!.Descriptor.Name, descriptor.Name));
            }
            if (!descriptor.ReadOnly)
            {
                parent?.Sending();
            }
            if (refused is null && scoped.IsSuccess && !descriptor.ReadOnly && parent is null && run is not null && ProcessStep.Current is { } current
                && ReferenceEquals(current.Run, run))
            {
                step = current.KeyOf(descriptor.Name, scoped.Value, key, StepInput(descriptor, current, scoped.Value, operation, run.Seal));
            }
            // Twice in one run of a step, the second would only be answered as the first: a loop that sends the same write is a bug.
            if (step is not null && !(taken = step.Step.Take(step)))
            {
                throw new InvalidOperationException(ProcessChecks.StepSentTwice.Format(step.Step.Name, descriptor.Name));
            }
            // A write a keyed write's handler sent, which commits on its own: kept under a key of the parent's, by its place among
            // the parent's sends of it, so a retry of the parent after it rolled back is answered what this committed.
            var child = refused is null && scoped.IsSuccess && !descriptor.ReadOnly && key is null && parent is not null
                ? parent.ChildOf(descriptor, principal, DeclaresSecret(descriptor))
                : null;
            result = refused ?? (scoped.IsSuccess
                ? await RunCoreAsync(descriptor, operation, input, principal, scoped.Value, Scope, wire ?? (answerWire ? sent : null), sent, key, step, run?.Enlist, observed, ct,
                    job, child)
                : scoped.Error);
        }
        catch (Exception e) when (e is AttemptSuperseded or DiscardSettled)
        {
            // Rolled back with the transaction the lock failed; the run ends, and its rescuer's goes on.
            var superseded = Error.Unavailable(LeveeErrors.Cancelled,
                $"{descriptor.Name} was sent by a job's or a process's run whose attempt was superseded, or as a job's discard settled since.");
            await RecordOutcomeAsync(new OperationOutcome(descriptor, input ?? SafeRedact(operation), scoped.IsSuccess ? scoped.Value : null, principal, superseded),
                CancellationToken.None);
            observed.End(superseded);
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The caller stopped waiting: it still ended, rolled back, and the outcome is told so before the cancel goes on.
            var cancelled = Error.Unavailable(LeveeErrors.Cancelled, $"{descriptor.Name} was cancelled by its caller.");
            await RecordOutcomeAsync(new OperationOutcome(descriptor, input ?? SafeRedact(operation), scoped.IsSuccess ? scoped.Value : null, principal, cancelled),
                CancellationToken.None);
            observed.End(cancelled);
            throw;
        }
        catch (Exception e)
        {
            // Rolled back already: the unit of work was disposed on the way out.
            observed.Dev?.Threw(e);
            result = Unexpected(e, descriptor);
        }
        finally
        {
            // Answered a failure: sent again, it claims the same key, which answers what committed under it, if anything did.
            if (taken && !result.IsSuccess)
            {
                step!.Step.Release(step);
            }
        }
        // After the commit, the caller's cancel can't undo the operation, so it doesn't stop it being told either.
        await RecordOutcomeAsync(new OperationOutcome(descriptor, input ?? SafeRedact(operation), scoped.IsSuccess ? scoped.Value : null, principal,
            result.IsSuccess ? null : result.Error) { Result = result.IsSuccess ? observed.Result : null }, CancellationToken.None);
        observed.End(result.IsSuccess ? null : result.Error);
        return result;
    }

    /// <summary>The operation's one time. Postgres keeps microseconds; Linux's clock ticks in 100ns, so an unrounded time wouldn't read back equal.</summary>
    private DateTimeOffset Now()
    {
        var now = time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    /// <summary>
    /// The call counted against its quota, or refused: past the limit, until the window ends; a read's count that can't be
    /// taken (it's apart from the read's transaction) as the operation declares.
    /// </summary>
    private async Task<Error?> QuotaAsync(OperationDescriptor descriptor, QuotaAttribute quota, IOperation operation, Principal principal, IUnitOfWork unit,
        OperationContext context, IServiceProvider services, CancellationToken ct)
    {
        var value = quota.By == QuotaBy.Member ? Quotas.Digest(descriptor, operation) : null;
        // Refused, never counted under one shared "nothing": leaving the member out isn't a way past its count.
        if (quota.By == QuotaBy.Member && value is null)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"{descriptor.Name} is counted by its {quota.Member}, which wasn't sent.");
        }
        // Read in the call's own transaction, outside what a read may let through uncounted: a limit that can't be read is no
        // limit to count against.
        var limit = services.GetService<IQuotaLimits>() is { } limits && await limits.LimitAsync(quota, context, ct) is { } decided ? decided : quota.Limit;
        TimeSpan? wait;
        try
        {
            wait = await unit.TakeQuotaAsync(quota, limit, principal.Subject, value, ct);
        }
        // As a member that isn't sent: no way past the count, whatever a read declares.
        catch (NoParentToCountException)
        {
            return Error.Forbidden(LeveeErrors.ParentElsewhere, $"{descriptor.Name} is counted by its parent's quota {quota.Name}, and it runs under no parent.");
        }
        catch (Exception e) when (descriptor.ReadOnly && quota.WhenUncounted == Uncounted.Allow && e is not OperationCanceledException)
        {
            LogUncounted(log, e, descriptor.Name, quota.Name);
            Telemetry.Quota(quota.Name, descriptor.Name, "uncounted", log);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Telemetry.Quota(quota.Name, descriptor.Name, "failed", log);
            throw;
        }
        Telemetry.Quota(quota.Name, descriptor.Name, wait is null ? "counted" : "exceeded", log);
        return wait is { } until
            ? Error.Unavailable(LeveeErrors.QuotaExceeded, $"{descriptor.Name}'s quota {quota.Name} allows {limit} calls in {quota.WindowSeconds} seconds; try again once this window ends.", until)
            : null;
    }

    private static bool IsKey(string key) => key.Length is > 0 and <= 255 && !key.Any(char.IsControl);

    /// <summary>
    /// The call in a unit of work of its own; or, a kept read's miss while another caller in this process fills the same key,
    /// that fill waited for once this call's own unit and scope are let go, holding no connection or transaction meanwhile. What
    /// the fill kept answers it as a hit would; a fill that kept nothing (refused, cancelled, failed, or not to be kept) leaves
    /// it to run itself, checked again from its scope on and counted against its quota once in all.
    /// </summary>
    private async Task<Result<object?>> RunCoreAsync(OperationDescriptor descriptor, IOperation operation, string? input, Principal principal, WorkScope scope,
        Func<Result<WorkScope>> rescope, JsonElement? wire, JsonElement sent, string? key, StepKey? step, Func<IServiceProvider, CancellationToken, Task>? enlist, Observation observed,
        CancellationToken ct, JobRun? job = null, ChildKey? child = null)
    {
        // Nothing under a fill waits on one, a check's sends and what's detached from them included: so no fill waits on itself.
        var turn = new Turn { MayWait = !observed.InCall && !Filling.Value };
        try
        {
            var result = await RunTurnAsync(descriptor, operation, input, principal, scope, wire, sent, key, step, enlist, observed, turn, ct, job, child);
            if (turn.Unapproved is { } unapproved)
            {
                return await Approvals.PendingAsync(scopes, unapproved, ct);
            }
            if (turn.Waits is not { } fill)
            {
                return result;
            }
            if (await fill.WaitAsync(ct) is { } kept
                && Answer(descriptor, kept, wire is not null, observed, new ProviderCaller(principal, scope, descriptor.Name, observed.Entry, observed.Credential)) is { } answered)
            {
                return answered;
            }
            // The same call: refused, not moved, where its caller is now scoped elsewhere.
            var again = rescope();
            if (!again.IsSuccess || again.Value != scope)
            {
                return again.IsSuccess ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name}'s caller is now scoped elsewhere than when it was asked for.") : again.Error;
            }
            turn = new Turn { Charged = turn.Charged, CountedAt = turn.CountedAt };
            return await RunTurnAsync(descriptor, operation, input, principal, scope, wire, sent, key, step, enlist, observed, turn, ct, job, child);
        }
        finally
        {
            turn.Leads?.End();
        }
    }

    private async Task<Result<object?>> RunTurnAsync(OperationDescriptor descriptor, IOperation operation, string? input, Principal principal, WorkScope scope,
        JsonElement? wire, JsonElement sent, string? key, StepKey? step, Func<IServiceProvider, CancellationToken, Task>? enlist, Observation observed,
        Turn turn, CancellationToken ct, JobRun? job = null, ChildKey? child = null)
    {
        if (await AuthorizeAsync(descriptor, operation, principal, scope, observed, ct) is { } denied)
        {
            return denied;
        }

        await using var services = OwnedScope.Of(scopes, log, descriptor.Name);
        // Held before its unit opens, so a job a test holds keeps no transaction or lock while it waits.
        if (job is not null && services.ServiceProvider.GetService<IJobGate>() is { } gate)
        {
            await gate.BeforeAsync(descriptor, scope, ct);
        }
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        try
        {
            // A write that ends its partition holds it from every other as it opens, never by taking more later.
            scope = descriptor.EndsPartition ? scope with { Ending = descriptor.Name } : scope;
            await using var unit = await OpenAsync(factory, scope, principal, observed, ct, await JoinOfAsync(descriptor, operation, principal, services.ServiceProvider, ct));
            var roles = Held(unit);
            if (RoleRefuses(descriptor, principal, scope, roles) is { } unentitled)
            {
                return unentitled;
            }
            var (moved, turned, entered) = await GuestTurnAsync(principal, scope, unit, observed, services.ServiceProvider, ct);
            // Disposed before the unit: its rollback releases the turn's lock only once every write in the turn has ended.
            await using var ending = new GuestTurn.Ending(turned, entered);
            if (moved is not null)
            {
                return moved;
            }
            // First, before anything else reads or writes: a read commits nothing a stale run could leave, and Postgres takes
            // no row lock in a read-only transaction.
            if (enlist is not null && !scope.ReadOnly)
            {
                await enlist(services.ServiceProvider, ct);
            }
            // Before the handler can send anything billed: a superseded attempt, or a discard delivered since, sends nothing.
            if (job?.Open is { } open)
            {
                await open(services.ServiceProvider, ct);
            }
            // Named before its admissions read, so what they read of the root is seen as it's read, tracked or not.
            if (operation is IVersionedOperation named)
            {
                unit.Name(named);
            }
            if (ReadVersioned.Is(operation.GetType()))
            {
                unit.NameRead(operation);
            }
            // What the job's run holds, it holds for what its handler sends too.
            var sender = observed.SentBy;
            var context = new OperationContext(principal, descriptor, scope, Now())
            {
                Held = roles,
                Declared = catalog.Words,
                SentBy = sender,
                ReadFrom = observed.ReadFrom,
                Unit = unit,
                Deadline = job is not null ? job.Deadline : sender?.Deadline,
                Job = job is not null ? job.Link : sender?.Job ?? (Runs.TryGetValue(principal, out var running) ? running.Link : null),
                Discarding = job?.Discarding ?? sender?.Discarding ?? false,
                GuestTurn = turned,
                FillsAcrossScopes = descriptor.Cached?.AcrossScopes == true,
                AdmittedFor = observed.AdmittedFor,
                HeldTo = ReadHold.Both(observed.Within is { } within ? new ReadHold(within) : null, observed.PartOf?.HeldTo),
                // The request's own: no send, job or process carries what the entry point proved.
                Proven = sender is null && observed.PartOf is null && job is null ? observed.Http?.Person : null,
            };
            services.ServiceProvider.GetRequiredService<CurrentOperation>().Context = context;
            // A client staff connected writes only while its connection holds, held from here to the write's commit: a
            // revocation of its consent or grant commits before this reads them, and it's refused, or after its write.
            var connected = scope.ReadOnly ? null : StaffDelegation.Of(principal);
            var standing = connected is null ? null : services.ServiceProvider.GetService<IStaffStanding>();
            if (connected is not null && (standing is null || !await standing.HoldsAsync(principal.Subject, connected, ct)))
            {
                return Approvals.Ended(descriptor.Name);
            }
            // Its generation before anything reads: what an admission loads stays tracked, and a handler handed it would
            // otherwise keep it under a generation a write since has moved.
            var keeping = await KeepingAsync(descriptor, operation, context, unit, services.ServiceProvider, ct);
            // Where it's counted, whether or not what it reads may be kept.
            var target = keeping?.Target;
            var caller = new ProviderCaller(principal, scope, descriptor.Name, observed.Entry, observed.Credential);
            foreach (var admission in services.ServiceProvider.GetServices<IAdmission>())
            {
                if (await AdmitObservedAsync(admission, operation, context, observed, ct) is { } refused)
                {
                    observed.Refused(Refuser.Admission, admission.GetType(), refused);
                    return refused;
                }
            }
            // What its admissions read beyond its partition, its handler may answer from; and a held read's answer, kept or filled
            // without its hold, may hold what the hold refuses: nothing kept under its key, nor another's fill, is its answer.
            // A poll's read under its claimed consent, too: a page kept under another consent would be this one's.
            if (context.ReadsBeyondItsPartition || context.HeldTo is not null || PolledConsent.Current is not null)
            {
                keeping = null;
            }
            // A read's call counts once its admissions let it through, a kept answer's and a waiter's too, and once whichever runs it.
            if (scope.ReadOnly && !turn.Charged && descriptor.Quota is { } readQuota)
            {
                (turn.Charged, turn.CountedAt) = (true, target);
                if (await QuotaAsync(descriptor, readQuota, operation, principal, unit, context, services.ServiceProvider, ct) is { } spent)
                {
                    return spent;
                }
            }
            // Counted in one database, so run there: one chosen anew for its own run, or one it can't tell, would hold an uncounted call.
            if (turn.CountedAt is { } countedAt && target != countedAt)
            {
                return Error.Unavailable(LeveeErrors.StoreUnavailable, $"{descriptor.Name} was counted in one database and would run in another; try again.");
            }
            if (keeping is { } held)
            {
                // A source's filter's read takes what's kept and keeps nothing, leading or joining no fill: what a lookup that failed
                // below it answers would be the next delivery's, or another caller's.
                var filtering = AmbientOperation.Filtering is not null;
                // Before the store is asked, so concurrent misses meet here whatever it answers. A read counted under its parent
                // doesn't wait: its count is the parent its own transaction pins, which a later one may not.
                var fill = filtering ? null : _fills.GetOrAdd(held.Key, static (key, fills) => new Fill(key, fills), _fills);
                if (fill?.Lead() == true)
                {
                    turn.Leads = fill;
                    Filling.Value = true;
                }
                else if (fill is not null && turn.MayWait && descriptor.Quota?.By != QuotaBy.Parent)
                {
                    // Ended as a hit's is, before it waits: what it holds, it lets go.
                    await unit.CommitAsync(ct);
                    turn.Waits = fill;
                    return Error.Uninitialized;
                }
                // After the policy and admissions allowed this call, so a kept result is answered only to whom the read would be.
                if (await held.Store.GetAsync(held.Key, ct) is { } hit && Answer(descriptor, hit, wire is not null, observed, caller) is { } answered)
                {
                    // Found now, kept its seconds from whenever it was filled: none who comes after is handed it past them.
                    turn.Leads?.Close();
                    await unit.CommitAsync(ct);
                    turn.Leads?.Keep(hit);
                    return answered;
                }
                observed.ReadCache(hit: false);
                if (filtering)
                {
                    keeping = null;
                }
            }
            // In its unit, so the approval is spent with its write alone.
            ApprovalAsked? approved = null;
            if (descriptor.Destructive)
            {
                var (spend, asked) = await Approvals.ConsumedAsync(services.ServiceProvider, descriptor, operation, principal, scope, context.SentBy, ct);
                if (spend == ApprovalSpend.CallerEnded)
                {
                    return Approvals.Ended(descriptor.Name);
                }
                if (spend == ApprovalSpend.Unapproved)
                {
                    turn.Unapproved = asked;
                    return Error.Forbidden(LeveeErrors.ApprovalRequired, $"{descriptor.Name} needs a person's approval of this very call.");
                }
                approved = asked;
            }
            var seal = step?.Step.Run.Seal ?? child?.Seal;
            // A step's write is answered again to its rerun, so a secret it answers is kept only as its steps' results are: sealed.
            if (step is not null && seal is null && LeveeJson.FindSecret(descriptor.ResultType, LeveeJson.Options) is { } secret)
            {
                throw new InvalidOperationException(ProcessChecks.StepWriteSecretUnsealed.Format(descriptor.Name, step.Step.Name, secret));
            }
            // After the admissions, so a refused caller learns nothing of what a key did; before the handler, so a repeat never runs it.
            // A step's key, the caller's own part of it, is kept until the process's job has completed, however long its reruns take.
            // A destructive call keeps no answer under a key: each is approved as itself, and runs again harmlessly, as it declares.
            var claimed = descriptor.Destructive ? null
                : step is not null
                ? new IdempotencyKey(principal.Subject, descriptor.Name, step.Key, step.Input, Lifetime: null, Replayable: true)
                : child is not null ? child.Claim
                : observed.Once is { } once && !scope.ReadOnly
                    ? once.Key(principal)
                : key is not null && !scope.ReadOnly
                    ? new IdempotencyKey(principal.Subject, descriptor.Name, key, KeptHash(scope, operation, descriptor.InputType, sent), options.IdempotencyKeyLifetime,
                        Replayable: Declared.KeptByKey(descriptor.Effects, descriptor.Streams, replayable: !DeclaresSecret(descriptor)))
                    : null;
            if (claimed is not null)
            {
                var replayed = Error.Conflict(LeveeErrors.IdempotencyReplayed,
                    $"{descriptor.Name} was done already with this idempotency key, and its result isn't kept: it carries a secret, shown once.");
                var claim = await unit.ClaimAsync(claimed, ct);
                observed.Claimed(claim);
                // Read again once its key is claimed: a repeat may have waited on the first call's write past its connection's
                // deadline, and is then answered as any call past it, never with what the first was given.
                if (connected is not null && !standing!.Still(principal.Subject, connected))
                {
                    return Approvals.Ended(descriptor.Name);
                }
                switch (claim)
                {
                    case IdempotencyClaim.Mismatch:
                        return Error.Conflict(LeveeErrors.IdempotencyMismatch, $"{descriptor.Name} was sent with this idempotency key and other input: a key names one request.");
                    case IdempotencyClaim.Replayed:
                        return replayed;
                    case IdempotencyClaim.Kept kept:
                        // Done already: its first answer, the wire it was kept as, and nothing written or audited again. One whose
                        // contract declares a secret was answered Replayed, without what was kept being read. Read back however
                        // it's sent: one the contract can't read now is a bug, never handed on as it was kept.
                        var first = Parse(seal is null ? kept.Result : seal.Open(kept.Result));
                        var answer = Read(descriptor, first);
                        return Result<object?>.Success(wire is not null ? first : answer);
                }
            }
            // What its handler sends that commits on its own is kept under keys of this one's, so a retry finds each.
            if (claimed is not null)
            {
                context.Keyed = observed.Keyed = new KeyedSend(claimed, scope, seal, observed.Once?.Alone == true);
            }
            // A founder's retry under its key is answered above; a member founding again, with no key or a fresh one, is taken.
            if (descriptor.Joins == Join.Found && unit.Joined == Joined.AlreadyMember)
            {
                return Error.Conflict(LeveeErrors.Taken, "The partition has its members already.");
            }
            // A write's call counts in its own transaction, after every answer its key gives: a repeat isn't counted, and a rollback gives it back.
            if (!scope.ReadOnly && descriptor.Quota is { } writeQuota && await QuotaAsync(descriptor, writeQuota, operation, principal, unit, context, services.ServiceProvider, ct) is { } exceeded)
            {
                return exceeded;
            }
            // Held to the versions it names from here, a fresh request's alone: a key's repeat answers what it did, whose own write
            // may have moved one. What an admission read of a root is held as it was read; what loads after, as it loads.
            if (operation is IVersionedOperation || ReadVersioned.Is(operation.GetType()))
            {
                unit.Expect();
            }
            if (operation is IVersionedOperation)
            {
                await unit.HoldNamedAsync(ct);
            }
            if (descriptor.Idempotency == Idempotency.Conflicts && !scope.ReadOnly)
            {
                unit.HoldConflicts(descriptor.Name, context.Minted);
            }
            var handle = descriptor.HandlerOf(services.ServiceProvider);
            // Read again as its handler starts: what it waited on since its standing was held or its approval spent (its
            // admissions, quota, versions, its handler's making) may have outlasted what its caller came through; the write,
            // and a spend, roll back with the unit.
            if (connected is not null && !standing!.Still(principal.Subject, connected)
                || approved is not null && services.ServiceProvider.GetService<IApprovals>() is { } approvals && !approvals.Stands(approved))
            {
                return Approvals.Ended(descriptor.Name);
            }
            observed.Ran();
            Result<object?> result = Error.Uninitialized;
            var handling = observed.Dev is null ? 0 : DevCapture.Mark();
            var handled = false;
            using (AmbientOperation.Enter(context, caller))
            {
                try
                {
                    result = await handle(operation, context, ct);
                    handled = true;
                }
                // A failure no result could carry (a vendor's stream that broke off as the handler read it): held as one returned.
                catch (OperationFailedException e)
                {
                    result = e.Error;
                    handled = true;
                }
                finally
                {
                    observed.Dev?.Step(DevStepName.Handler, handling, !handled ? "threw"
                        : result.IsSuccess ? null : $"failed: {Telemetry.Bounded(result.Error.Code, descriptor, catalog)}");
                }
            }
            if (!result.IsSuccess && ReferenceEquals(result.Error, Error.Uninitialized))
            {
                throw new InvalidOperationException($"{descriptor.Name}'s handler returned default(Result<T>): neither a value nor an error.");
            }
            if (context.Refused is { } callersRefusal)
            {
                result = callersRefusal;
            }
            if (!result.IsSuccess)
            {
                return HeldToContract(descriptor, result.Error);
            }
            // Written once and read back, before the commit: a result its own contract can't read is a bug the write rolls back
            // with. A keyed write's first answer and every replay are that one wire, however the handler's result enumerates or
            // its converters write; so is the answer whose facts are kept (its audit record, its event, its outcome), so what's
            // kept is what the caller got, a sequence that enumerates once included.
            var typed = result.Value;
            string? unmarked = null;
            JsonElement? keep = null;
            if (wire is null && claimed is null && keeping is null && !(descriptor.Audited || observed.Drained || KeepsResults))
            {
                ContractWire.Check(descriptor, result.Value);
            }
            else
            {
                var written = ContractWire.WriteResult(descriptor, result.Value);
                var copy = Read(descriptor, written);
                if (claimed is not null)
                {
                    unit.Keep(claimed, !claimed.Replayable ? null : seal is null ? written.GetRawText() : seal.Seal(written.GetRawText()));
                }
                typed = copy;
                keep = keeping is null ? null : written;
                // Written once: what nothing in its shape marks is kept as the wire wrote it, not written again for the audit.
                unmarked = LeveeJson.FindMarked(descriptor.ResultType, LeveeJson.Options) is null ? written.GetRawText() : null;
                result = Result<object?>.Success(wire is not null ? written : copy);
            }
            if (descriptor.Audited)
            {
                observed.Dev?.Step(DevStepName.Audit, DevCapture.Mark(), "written with the commit");
                observed.Result = unmarked ?? RedactResult(descriptor, typed);
                unit.Audit(new AuditEntry(context.Now, scope.Key, principal.Subject, descriptor.Name, input ?? Redact(operation))
                {
                    Result = observed.Result,
                    SubjectKind = KindOf(principal),
                    Entry = observed.Entry,
                    Credential = observed.Credential,
                    Client = StaffDelegation.ClientOf(principal),
                    Http = observed.Http,
                    TraceId = observed.TraceId,
                    AppVersion = options.AppVersion,
                    Events = context.Tracked,
                    Published = EventFacts.PublishedOf(descriptor),
                });
            }
            else if (observed.Drained || KeepsResults)
            {
                observed.Result = SafeRedactResult(descriptor, typed);
                observed.Tracked = context.Tracked;
            }
            if (job?.Committing is { } committing)
            {
                await committing(services.ServiceProvider, ct);
            }
            // Every write in its turn ended before it commits, releasing the turn's lock.
            if (turned is not null)
            {
                await turned.CloseAsync();
            }
            await unit.CommitAsync(ct);
            // A read it sent elsewhere (another partition, every scope) is under a generation its key doesn't hold.
            if (keeping is { } keeper && keep is { } keptResult && !context.ReadsBeyondItsPartition)
            {
                var kept = new KeptRead(keptResult, context.BilledSends).Write();
                turn.Leads?.Keep(kept);
                await KeepAsync(descriptor, keeper, kept);
            }
            return result;
        }
        catch (Exception e) when (factory.Classify(e, descriptor.Level) is { } error)
        {
            LogRefusedByStore(log, descriptor.Name, error.Code);
            return error.Code == LeveeErrors.UndeclaredWrite ? Error.Forbidden(error.Code, $"{descriptor.Name} tried to write, but its contract declares only reads.") : error;
        }
    }

    /// <summary>
    /// The operation's own result stands, committed or not: a recorder failing (to be built, to record, to be disposed) is its
    /// bug, not the caller's, and the caller waits on them all for no longer than <see cref="LeveeOptions.OutcomeTimeout"/>.
    /// </summary>
    private async Task RecordOutcomeAsync(OperationOutcome outcome, CancellationToken ct)
    {
        // Not disposed when the recorders outlast it: they may still hold its token.
        var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(options.OutcomeTimeout);
        // On the pool, the scope and every recorder in it: one that blocks before its first await is bounded too. As no call's,
        // since a recorder keeps what it keeps by dispatching an operation of its own, after this one's unit of work ended.
        var recording = AmbientOperation.Detached(() => RecordAllAsync(outcome, bounded.Token));
        try
        {
            await recording.WaitAsync(options.OutcomeTimeout, CancellationToken.None);
            bounded.Dispose();
        }
        catch (TimeoutException e)
        {
            LogOutcomeFailed(log, e, outcome.Operation.Name, $"the recorders, past {options.OutcomeTimeout}");
        }
    }

    private async Task RecordAllAsync(OperationOutcome outcome, CancellationToken ct)
    {
        var recorder = "the recorders' scope";
        try
        {
            await using var services = OwnedScope.Of(scopes, log, outcome.Operation.Name);
            foreach (var each in services.ServiceProvider.GetServices<IOperationOutcome>())
            {
                recorder = each.GetType().Name;
                try
                {
                    await each.RecordAsync(outcome, ct);
                }
                catch (Exception e)
                {
                    LogOutcomeFailed(log, e, outcome.Operation.Name, recorder);
                }
            }
        }
        catch (Exception e)
        {
            LogOutcomeFailed(log, e, outcome.Operation.Name, recorder);
        }
    }

    // A source's filter's lookup is of a delivery not kept: what failed to serialize may say what it held, so only its type is said.
    private void Unredactable(Exception e, string type)
    {
        if (AmbientOperation.Filtering is not null)
        {
            LogUnredactableFiltering(log, type, e.GetType().Name);
        }
        else
        {
            LogUnredactable(log, e, type);
        }
    }

    /// <summary>The input as the audit keeps it: every [Secret] and [Personal] value replaced, at any depth.</summary>
    private static string Redact(IOperation operation) => LeveeJson.Redact(operation, operation.GetType(), LeveeJson.Options);

    /// <summary>The result as the audit keeps it, redacted as an input is: a [Secret] it issues is never kept.</summary>
    private static string RedactResult(OperationDescriptor descriptor, object? result) =>
        result is null ? "null" : LeveeJson.Redact(result, descriptor.ResultType, LeveeJson.Options);

    /// <summary>A read's result for an observed event: one that can't be redacted is logged and left out, and the read stands.</summary>
    private string? SafeRedactResult(OperationDescriptor descriptor, object? result)
    {
        try
        {
            return RedactResult(descriptor, result);
        }
        catch (Exception e)
        {
            Unredactable(e, descriptor.ResultType.Name);
            return null;
        }
    }

    /// <summary>
    /// The input for an outcome, which is told after the commit: an input that can't be serialized (a getter that throws) is a
    /// bug, logged, and the outcome is still told. The audit's own redaction fails the operation instead, before it commits.
    /// </summary>
    private string SafeRedact(IOperation operation)
    {
        try
        {
            return Redact(operation);
        }
        catch (Exception e)
        {
            Unredactable(e, operation.GetType().Name);
            return "\"[unredactable]\"";
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation} ran uncounted: its quota {Quota}'s count couldn't be taken, and it declares WhenUncounted = Allow")]
    private static partial void LogUncounted(ILogger logger, Exception exception, string operation, string quota);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Denied {Operation}: {Reason}")]
    private static partial void LogDenied(ILogger logger, string operation, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording how {Operation} ended failed in {Recorder}")]
    private static partial void LogOutcomeFailed(ILogger logger, Exception exception, string operation, string recorder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s input was refused by its own type")]
    private static partial void LogInputRefused(ILogger logger, Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Input}, the input of an operation, couldn't be serialized for its outcome")]
    private static partial void LogUnredactable(ILogger logger, Exception exception, string input);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Input}, sent by a source's filter, couldn't be serialized for its outcome, throwing {Exception}")]
    private static partial void LogUnredactableFiltering(ILogger logger, string input, string exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed unexpectedly (trace {Trace})")]
    private static partial void LogUnexpected(ILogger logger, Exception exception, string operation, string trace);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed unexpectedly in a source's filter, throwing {Exception} (trace {Trace})")]
    private static partial void LogUnexpectedFiltering(ILogger logger, string operation, string trace, string exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed with {Code}, which its contract doesn't declare: add it to [Operation(Errors = ...)]")]
    private static partial void LogUndeclaredError(ILogger logger, string operation, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation} was refused by the store: {Reason}")]
    private static partial void LogRefusedByStore(ILogger logger, string operation, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s kept result couldn't be read as its contract, so it was read again")]
    private static partial void LogKeptUnreadable(ILogger logger, Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s kept result couldn't be read as its contract in a source's filter, throwing {Exception}, so it was read again")]
    private static partial void LogKeptUnreadableFiltering(ILogger logger, string operation, string exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s result isn't kept: its caller, a {Principal}, can't be written as JSON, which is what tells one caller's result from another's")]
    private static partial void LogCallerUnkeyed(ILogger logger, string operation, string principal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s result couldn't be kept; the read stands")]
    private static partial void LogKeepFailed(ILogger logger, Exception exception, string operation);
}

/// <summary>
/// The key a process's step sends a write under, in the step that sent it, for the operation and the scope its row is under,
/// and the hash of the write's canonical input, which it's compared by.
/// </summary>
internal sealed record StepKey(ProcessStep Step, string Operation, string Scope, string Key, byte[] Input);

/// <summary>The claim a once-send takes, kept for good, and the partition it's held to.</summary>
internal sealed record SentOnce(string Once, string Partition, bool Alone = false)
{
    public IdempotencyKey Key(Principal principal) =>
        new(principal.Subject, OnceSent.Operation, Once, System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Once)), Lifetime: null, Replayable: true);

    /// <summary>The claim taken for nothing: its key, under a hash no send's input has, so every send under it is a mismatch.</summary>
    public static IdempotencyKey Burn(string once, Principal principal) =>
        new(principal.Subject, OnceSent.Operation, once, System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("burned\n" + once)),
            Lifetime: null, Replayable: false);
}

/// <summary>What holds a once-send to its own transaction.</summary>
internal static class OnceChecks
{
    public static readonly RunTimeCheck AloneSendsWrite = new("Sign-in",
        "{0} moves a guest's work, and sent {1}, a write that would commit on its own: a move is one transaction, so a refusal of it is "
        + "known to have left nothing. Fix: make {1}'s change in {0}'s handler, through its ports, or enqueue a job for it there.");
}

/// <summary>What a once-send's claim holds (<see cref="Dispatcher.SentOnceStateAsync"/>).</summary>
internal enum SentOnceState
{
    Absent,
    Committed,
    Burned,
}

/// <summary>What a once-send came to (<see cref="Dispatcher.SendOnceAsync"/>), read from its claim, never from an answer.</summary>
internal abstract record OnceSent
{
    /// <summary>The claims' operation: a space, which no operation's name holds, so no caller's key shares one.</summary>
    public const string Operation = "levee once";

    private OnceSent()
    {
    }

    /// <summary>This send committed.</summary>
    public sealed record Done : OnceSent;

    /// <summary>One under the same claim committed before, so this one ran nothing.</summary>
    public sealed record DoneBefore : OnceSent;

    /// <summary>The claim was burned before (<see cref="Dispatcher.BurnOnceAsync"/>), so this one ran nothing.</summary>
    public sealed record Burned : OnceSent;

    /// <summary>Nothing committed under the claim: what the send answered.</summary>
    public sealed record Failed(Error Error) : OnceSent;
}

/// <summary>A send's key of its parent's, and the seal what it keeps is sealed with, as its parent's is.</summary>
internal sealed record ChildKey(IdempotencyKey Claim, ResultSeal? Seal);

/// <summary>
/// A write claimed under a key (a caller's, a process step's, or its own parent's), as the writes its handler sends see it:
/// each one commits on its own, so a retry of this one after it rolled back would send them again. Each is kept under a key
/// of this one's instead, by what it is and its place among this one's sends of it (the second send of an operation is
/// another child), never by its input, which a retry builds anew (an id, a time). Matched by place, not by intent: a retry
/// whose sends branch differently is answered, in that place, what an earlier attempt's send committed.
/// </summary>
internal sealed class KeyedSend(IdempotencyKey claimed, WorkScope scope, ResultSeal? seal, bool alone = false)
{
    /// <summary>Held to its own transaction (<see cref="SentOnce.Alone"/>): no write of its handler's may commit on its own.</summary>
    public bool Alone => alone;

    private readonly Dictionary<string, int> _sent = new(StringComparer.Ordinal);

    private volatile bool _sentAny;

    /// <summary>Whether its handler sent any write, under a key of this one's or one of its own: each commits on its own.</summary>
    public bool SentAny => _sentAny;

    public void Sending() => _sentAny = true;

    /// <summary>
    /// The key the next send of <paramref name="child"/> is claimed under: the parent's owner (a process's or a delivery's
    /// prefix, which their sweeps release by) and a hash of the parent's whole key, where it ran and holding whom, the child and its place.
    /// It holds a unit separator, which no caller's key may, so none can name it. Kept as long as the parent's is, sealed as
    /// its are, and never refused for its input: the place is the identity.
    /// </summary>
    public ChildKey ChildOf(OperationDescriptor child, Principal principal, bool carriesSecret)
    {
        int place;
        lock (_sent)
        {
            place = _sent[child.Name] = _sent.GetValueOrDefault(child.Name) + 1;
        }
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        // Its reach of holders only where it holds one or every one, so a child of a parent holding none keeps the key it had before holders.
        string[] held = scope.Holder is { } holder ? ["holder", holder] : scope.EveryHolder ? ["every holder"] : [];
        string[] parts = [claimed.Subject, claimed.Operation, claimed.Key, scope.Key ?? "", scope.Platform ? "platform" : scope.Unscoped ? "unscoped" : "scoped",
            .. held, child.Name, place.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        foreach (var part in parts)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(part);
            // Each part's length first, so no two splits of the same bytes hash alike.
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        var key = $"{Owner(claimed.Key)}child{ProcessRun.Separator}{Convert.ToHexStringLower(hash.GetHashAndReset())}";
        return new ChildKey(new IdempotencyKey(principal.Subject, child.Name, key, System.Text.Encoding.UTF8.GetBytes(key), claimed.Lifetime,
            Replayable: seal is not null || Declared.KeptByKey(child.Effects, child.Streams, replayable: !carriesSecret)), seal);
    }

    /// <summary>What a key begins with that a sweep releases it by: a process's (<c>process␟table␟job␟</c>) or a delivery's (<c>inbound␟receipt␟</c>); none for a caller's.</summary>
    private static string Owner(string key)
    {
        var parts = key.Split(ProcessRun.Separator);
        return parts switch
        {
            ["process", _, _, _, ..] => string.Join(ProcessRun.Separator, parts[..3]) + ProcessRun.Separator,
            ["inbound", _, _, ..] => string.Join(ProcessRun.Separator, parts[..2]) + ProcessRun.Separator,
            _ => "",
        };
    }
}

/// <summary>A stream a projection opened: its items, and who it was opened for, where, for its rechecks.</summary>
internal sealed record OpenedSubscription(IAsyncEnumerable<StreamEvent> Items, OperationDescriptor Descriptor, IOperation Subscription, string Subject,
    WorkScope Scope)
{
    /// <summary>Where its opener held its holder (its scope's key, the holder); null where it held none.</summary>
    public (string? Scope, string Holder)? Held { get; init; }

    /// <summary>What it was authorized as, whose position to resume past a projection sets before it's read (<see cref="ResumeAfter"/>).</summary>
    public required SubscriptionContext Context { get; init; }

    /// <summary>Whether its handler resumes (<see cref="IResumableSubscriptionHandler{TSubscription, TItem}"/>).</summary>
    public bool Resumes { get; init; }

    /// <summary>The canonical digest of its input as the wire carried it, which a resumable stream's positions are bound to.</summary>
    public string Input { get; init; } = "";

    /// <summary>The caller's roles where it reads as it opened, which a resumable stream's recheck holds it to.</summary>
    public HeldRoles? View { get; init; }

    /// <summary>Resumes past <paramref name="position"/>, the handler's own, its binding already checked: before it's read.</summary>
    public void ResumeAfter(string position) => Context.ResumeAfter = position;
}

/// <summary>One of a projected stream's events: an item as JSON, where it starts following (neither), or what a resumable one says.</summary>
internal readonly record struct StreamEvent(JsonElement Item, StreamMark? Mark)
{
    /// <summary>Where the handler starts following what changes, not an item.</summary>
    public bool IsFollowing => Mark is null && Item.ValueKind == JsonValueKind.Undefined;
}
