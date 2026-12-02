using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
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
[Brief("A record that outlives the operation's rollback (an attempt kept when what it tried fails)",
    Shape = "An internal operation of its own, sent through the Dispatcher by a Composition class that implements an interface of Application's the handler takes, as a SystemPrincipal it makes there, with who caused it (context.Principal.Subject) a field of the record's input: it commits in a unit of work of its own, whether or not the operation that called it does. A billed vendor send's record is Levee's (Billed = true), never this.",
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
            return Error.NotFound(LeveeErrors.UnknownOperation, $"{operation.GetType().Name} isn't in the catalog.");
        }
        using var observed = Observe(Call.Send, descriptor, principal, entry: null);
        var result = await RunAsync(descriptor, operation, principal, wire: null, pinned: null, idempotencyKey, observed, ct);
        return result.IsSuccess ? Result<TResult>.Success((TResult)result.Value!) : result.Error;
    }

    /// <summary>
    /// An operation by name, its input and result as JSON, in-process: internal operations included (jobs run them).
    /// <paramref name="entry"/> is the entry point sending it, as every internal send names its own.
    /// </summary>
    internal Task<Result<JsonElement>> SendJsonAsync(Entry entry, string name, JsonElement input, Principal principal, CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: false), input, principal, pinned: null, key: null, enqueuedBy: default, ct);

    /// <summary>
    /// As <see cref="SendJsonAsync(Entry, string, JsonElement, Principal, CancellationToken)"/>, for work asked for earlier (a job),
    /// in the caller's scope as it was then, its span linked to <paramref name="enqueuedBy"/>, the one that asked.
    /// </summary>
    internal Task<Result<JsonElement>> SendJsonAsync(Entry entry, string name, JsonElement input, Principal principal, string? pinned, ActivityContext enqueuedBy,
        CancellationToken ct) =>
        SendFoundAsync(entry, Find(name, fromClient: false), input, principal, pinned, key: null, enqueuedBy, ct);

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

    public async Task<Result<IAsyncEnumerable<TItem>>> SubscribeAsync<TItem>(ISubscription<TItem> subscription, Principal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (catalog.Find(subscription.GetType()) is not { } descriptor)
        {
            return Error.NotFound(LeveeErrors.UnknownOperation, $"{subscription.GetType().Name} isn't in the catalog.");
        }
        using var observed = Observe(Call.Open, descriptor, principal, entry: null);
        // Taken once, as a typed send's input is: what its scope, admissions, outcome and handler read is the same.
        var snapshot = Snapshot(descriptor, subscription);
        if (!snapshot.IsSuccess)
        {
            // Refused as a typed send's input is, and told as one.
            await RecordOutcomeAsync(new OperationOutcome(descriptor, SafeRedact(subscription), null, principal, snapshot.Error), ct);
            observed.End(snapshot.Error);
            return snapshot.Error;
        }
        var opened = await OpenAsync(descriptor, snapshot.Value.Read, principal, observed, ct);
        return opened.IsSuccess ? Result<IAsyncEnumerable<TItem>>.Success(Items<TItem>(opened.Value, CancellationToken.None)) : opened.Error;
    }

    /// <summary>A subscription by name, its input and items as JSON, in-process.</summary>
    internal Task<Result<IAsyncEnumerable<JsonElement>>> SubscribeJsonAsync(Entry entry, string name, JsonElement input, Principal principal, CancellationToken ct) =>
        SubscribeFoundAsync(entry, Find(name, fromClient: false), input, principal, ct);

    /// <summary>As <see cref="SubscribeJsonAsync"/>, for a client. Internal subscriptions aren't there.</summary>
    internal Task<Result<IAsyncEnumerable<JsonElement>>> SubscribeFromClientAsync(Entry entry, string name, JsonElement input, Principal principal, CancellationToken ct) =>
        SubscribeFoundAsync(entry, Find(name, fromClient: true), input, principal, ct);

    /// <summary>
    /// As <see cref="SubscribeFromClientAsync"/>, remembering who it opened for and in which scope, so a projection's recheck
    /// (<see cref="RecheckAsync"/>) asks about that same stream, not about where its caller is now.
    /// </summary>
    internal async Task<Result<OpenedSubscription>> OpenFromClientAsync(Entry entry, string name, JsonElement input, Principal principal, CancellationToken ct,
        HttpArrival? http = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var found = Find(name, fromClient: true);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var descriptor = found.Value;
        using var observed = Observe(Call.Open, descriptor, principal, entry, http: http);
        var subscription = ReadInput(descriptor, input, observed);
        if (!subscription.IsSuccess)
        {
            return subscription.Error;
        }
        var subject = principal.Subject;
        var scoped = Confine(ScopeOf(descriptor, subscription.Value, principal), descriptor, principal);
        var opened = await OpenAsync(descriptor, subscription.Value, principal, scoped, observed, ct);
        return opened.IsSuccess
            ? new OpenedSubscription(Json(Marked(opened.Value), descriptor, CancellationToken.None), descriptor, subscription.Value, subject, scoped.Value)
            : opened.Error;
    }

    /// <summary>
    /// Whether the stream may go on: <paramref name="now"/> is the same subject, in the scope it opened in, and the access
    /// policy and admissions still allow that scope.
    /// </summary>
    internal async Task<Error?> RecheckAsync(OpenedSubscription opened, Principal? now, CancellationToken ct)
    {
        using var observed = Observe(Call.Recheck, opened.Descriptor, now, Entry.App);
        Error? refused;
        try
        {
            refused = await RecheckCoreAsync(opened, now, observed, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            observed.End(Error.Unavailable(LeveeErrors.Cancelled, $"{opened.Descriptor.Name}'s recheck was cancelled by its caller."));
            throw;
        }
        observed.End(refused);
        return refused;
    }

    private async Task<Error?> RecheckCoreAsync(OpenedSubscription opened, Principal? now, Observation observed, CancellationToken ct)
    {
        if (now is null)
        {
            return Error.Unauthenticated("The caller's credentials no longer hold.");
        }
        if (now.Subject != opened.Subject)
        {
            return Error.Unauthenticated("The stream's caller changed: open it again.");
        }
        var scope = ScopeOf(opened.Descriptor, opened.Subscription, now, opened.Scope.Key);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        observed.Scoped(opened.Scope);
        try
        {
            return await AuthorizeAsync(opened.Descriptor, opened.Subscription, now, opened.Scope, observed, ct)
                ?? await AdmitAsync(opened.Descriptor, opened.Subscription, now, opened.Scope, observed, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            return Unexpected(e, opened.Descriptor);
        }
    }

    /// <summary>
    /// Observed from the moment its contract is found, so what's refused before it runs (its input, its scope) is a call too.
    /// <paramref name="entry"/> is the entry point that sent it; null for the public sends, whose entry is what sent them: a
    /// handler, a check, a process's run, or else the app's own code.
    /// </summary>
    private Observation Observe(Call call, OperationDescriptor descriptor, Principal? principal, Entry? entry, ActivityContext enqueuedBy = default,
        HttpArrival? http = null)
    {
        var sender = SenderOf(principal);
        var sentBy = AmbientOperation.Current as OperationContext;
        var observed = Observation.Start(call, descriptor, principal, sender, entry ?? EntryOf(sender), CredentialOf(principal), http, catalog, time, log, Events,
            enqueuedBy);
        observed.SentBy = sentBy;
        return observed;
    }

    // How each job's or process's run was established: its enqueuer's, kept with it, whoever the run is restored as.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, StrongBox<CredentialKind?>> Credited = [];

    /// <summary>
    /// Records <paramref name="principal"/> as established the way its enqueuer was: a job's or a process's run, whose own
    /// principal (a <see cref="JobPrincipal"/>, or the app's restored by <see cref="IJobPrincipals"/>) doesn't decide it.
    /// </summary>
    internal static void Credit(Principal principal, CredentialKind? credential) => Credited.AddOrUpdate(principal, new StrongBox<CredentialKind?>(credential));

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

    /// <summary>Where observed product events go, when the app drains them (<c>AddLeveeEvents</c>); null when it doesn't.</summary>
    internal ObservedEvents? Events { get; set; }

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
    /// its handler runs (see <see cref="Sender.Exceeds"/>).
    /// </summary>
    private static void HoldToSender(OperationDescriptor descriptor, Observation observed)
    {
        if (observed.SentFrom?.Exceeds(descriptor) is { } exceeds)
        {
            throw new InvalidOperationException(exceeds);
        }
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

    private async Task<Result<IAsyncEnumerable<JsonElement>>> SubscribeFoundAsync(Entry entry, Result<OperationDescriptor> found, JsonElement input,
        Principal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var descriptor = found.Value;
        using var observed = Observe(Call.Open, descriptor, principal, entry);
        var subscription = ReadInput(descriptor, input, observed);
        if (!subscription.IsSuccess)
        {
            return subscription.Error;
        }
        var opened = await OpenAsync(descriptor, subscription.Value, principal, observed, ct);
        return opened.IsSuccess ? Result<IAsyncEnumerable<JsonElement>>.Success(Json(opened.Value, descriptor, CancellationToken.None)) : opened.Error;
    }

    /// <summary>A stream's items, and <see cref="Following"/> where its handler starts following what changes, for a projection to say.</summary>
    private static IAsyncEnumerable<object?> Marked(IAsyncEnumerable<object?> items)
    {
        var end = Ends.TryGetValue(items, out var opened) ? opened : throw new InvalidOperationException("Only a stream the dispatcher opened is marked.");
        var marked = Marking(items, end.Follow, CancellationToken.None);
        // The same stream's end, which a wrapper reading it sets when it can't write an item.
        Ends.AddOrUpdate(marked, end);
        return marked;
    }

    private static async IAsyncEnumerable<object?> Marking(IAsyncEnumerable<object?> items, SubscriptionFollowing follow,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var told = false;
        var reading = items.GetAsyncEnumerator(ct);
        Task<bool>? next = null;
        try
        {
            while (true)
            {
                // Awaited as the stream's reader, outside it: the handler's own code stays where its subscription is current.
                next = reading.MoveNextAsync().AsTask();
                if (!told && !next.IsCompleted)
                {
                    await Task.WhenAny(next, follow.Following);
                    if (!next.IsCompleted)
                    {
                        told = true;
                        yield return Following;
                    }
                }
                if (!await next)
                {
                    yield break;
                }
                next = null;
                if (!told && follow.Follows)
                {
                    told = true;
                    yield return Following;
                }
                yield return reading.Current;
            }
        }
        finally
        {
            // A reader that stops at the marker leaves the stream mid-read: it ends (cancelled with its reader) before it's disposed.
            if (next is { IsCompleted: false })
            {
                try
                {
                    await next;
                }
                catch (Exception e) when (e is OperationCanceledException or OperationFailedException)
                {
                }
            }
            await reading.DisposeAsync();
        }
    }

    /// <summary>What <see cref="Marked"/> yields where the handler starts following, which no item is.</summary>
    private static readonly object Following = new();

    // Each wrapper passes its reader's cancellation through, or a stream stopped by its reader would leave its handler running.
    private async IAsyncEnumerable<JsonElement> Json(IAsyncEnumerable<object?> items, OperationDescriptor descriptor,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in items.WithCancellation(ct))
        {
            // As a JSON element of no value (OpenedSubscription.IsFollowing), which no item is.
            if (item == Following)
            {
                yield return default;
                continue;
            }
            JsonElement json;
            try
            {
                json = ContractWire.WriteResult(descriptor, item);
                // Read back as a result sent as JSON is: one its own contract can't read is the handler's bug, told here.
                _ = Read(descriptor, json);
            }
            catch (Exception e)
            {
                // An item that can't be written ends the stream as a handler's bug would: logged, and told as one last error. The
                // write is synchronous, so a cancellation thrown here is the converter's own, not the reader's.
                var failed = Unexpected(e, descriptor);
                if (Ends.TryGetValue(items, out var end))
                {
                    end.Error ??= failed;
                }
                throw new OperationFailedException(failed, e);
            }
            yield return json;
        }
    }

    private static async IAsyncEnumerable<TItem> Items<TItem>(IAsyncEnumerable<object?> items,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in items.WithCancellation(ct))
        {
            yield return (TItem)item!;
        }
    }

    /// <summary>Scoped and authorized now; its items come from a DI scope of its own that lives as long as they're read.</summary>
    private Task<Result<IAsyncEnumerable<object?>>> OpenAsync(OperationDescriptor descriptor, IOperation subscription, Principal principal,
        Observation observed, CancellationToken ct) =>
        OpenAsync(descriptor, subscription, principal, Confine(ScopeOf(descriptor, subscription, principal), descriptor, principal), observed, ct);

    private async Task<Result<IAsyncEnumerable<object?>>> OpenAsync(OperationDescriptor descriptor, IOperation subscription, Principal principal,
        Result<WorkScope> scoped, Observation observed, CancellationToken ct)
    {
        observed.Input = SafeRedact(subscription);
        if (scoped.IsSuccess)
        {
            observed.Scoped(scoped.Value);
        }
        Error? denied;
        try
        {
            HoldToSender(descriptor, observed);
            denied = scoped.IsSuccess ? await AuthorizeAsync(descriptor, subscription, principal, scoped.Value, observed, ct) : scoped.Error;
            if (denied is null && scoped.IsSuccess)
            {
                denied = await AdmitAsync(descriptor, subscription, principal, scoped.Value, observed, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var cancelled = Error.Unavailable(LeveeErrors.Cancelled, $"{descriptor.Name} was cancelled by its caller as it opened.");
            await RecordOutcomeAsync(new OperationOutcome(descriptor, SafeRedact(subscription), scoped.IsSuccess ? scoped.Value : null, principal, cancelled),
                CancellationToken.None);
            observed.End(cancelled);
            throw;
        }
        catch (Exception e)
        {
            // A policy or an admission that throws is a bug, answered as one, the same as in an operation.
            denied = Unexpected(e, descriptor);
        }
        await RecordOutcomeAsync(new OperationOutcome(descriptor, SafeRedact(subscription), scoped.IsSuccess ? scoped.Value : null, principal, denied), ct);
        observed.End(denied);
        return denied is null
            ? Result<IAsyncEnumerable<object?>>.Success(Streaming(descriptor, subscription, new SubscriptionContext(principal, descriptor, scoped.Value),
                observed))
            : denied;
    }

    /// <summary>
    /// A handler that throws mid-stream ends it with <see cref="OperationFailedException"/>, logged like a failed operation. However
    /// it ends, its close is observed.
    /// </summary>
    private IAsyncEnumerable<object?> Streaming(OperationDescriptor descriptor, IOperation subscription, SubscriptionContext context, Observation opened)
    {
        var end = new StreamEnd();
        var items = Stream(descriptor, subscription, context, new StreamFacts(opened.Entry, opened.TraceId, opened.Credential, opened.Http), end, CancellationToken.None);
        Ends.AddOrUpdate(items, end);
        return items;
    }

    // How each stream ended, as its reader's wrapper saw it too: an item it couldn't write ends the stream there, past the
    // stream's own code.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAsyncEnumerable<object?>, StreamEnd> Ends = [];

    private sealed class StreamEnd
    {
        public SubscriptionFollowing Follow { get; } = new();

        public Error? Error { get; set; }

        /// <summary>Takes the failure unless the stream had one already; never catches it.</summary>
        public bool Failed(Func<Error> failure)
        {
            Error ??= failure();
            return false;
        }
    }

    private async IAsyncEnumerable<object?> Stream(OperationDescriptor descriptor, IOperation subscription, SubscriptionContext context, StreamFacts facts,
        StreamEnd end, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var opened = time.GetTimestamp();
        await using var closed = new Closing(() => Close(context, facts, opened, end.Error));
        await using var services = OwnedScope.Of(scopes, log, descriptor.Name);
        var current = services.ServiceProvider.GetRequiredService<CurrentSubscription>();
        current.Context = context;
        current.Follow = end.Follow;
        // The subscription is current wherever its handler's code runs (built, each pull, disposed) and only there: between
        // pulls it's the reader's code that runs.
        IAsyncEnumerator<object?> items;
        using (AmbientOperation.Enter(context))
        {
            items = descriptor.SubscribeAsync(services.ServiceProvider, subscription, context, ct).GetAsyncEnumerator(ct);
        }
        try
        {
            while (true)
            {
                bool more;
                try
                {
                    using (AmbientOperation.Enter(context))
                    {
                        more = await items.MoveNextAsync();
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    end.Error = Error.Unavailable(LeveeErrors.Cancelled, $"{descriptor.Name} was cancelled by its reader.");
                    throw;
                }
                catch (Exception e)
                {
                    end.Error = Unexpected(e, descriptor);
                    throw new OperationFailedException(end.Error, e);
                }
                if (!more)
                {
                    yield break;
                }
                var item = items.Current;
                try
                {
                    ContractWire.Check(descriptor, item);
                }
                catch (InvalidOperationException e)
                {
                    end.Error = Unexpected(e, descriptor);
                    throw new OperationFailedException(end.Error, e);
                }
                yield return item;
            }
        }
        finally
        {
            using (AmbientOperation.Enter(context))
            {
                try
                {
                    await items.DisposeAsync();
                }
                // A handler whose cleanup throws is a bug of its stream's, however the stream had ended until then: told so, and
                // left to propagate.
                catch (Exception e) when (end.Failed(() => Unexpected(e, descriptor)))
                {
                }
            }
        }
    }

    private void Close(SubscriptionContext context, StreamFacts facts, long opened, Error? ended)
    {
        if (Events is not { } events)
        {
            return;
        }
        try
        {
            var open = time.GetElapsedTime(opened);
            if (ObservedFacts.Closed(context, facts, time.GetUtcNow() - open, open, ended, events.AppVersion) is { } close)
            {
                events.Publish(close);
            }
        }
        catch (Exception e)
        {
            Telemetry.ObservedFailed(log, e, context.Descriptor.Name);
        }
    }

    /// <summary>Runs as an iterator is disposed, however it ends: a stream's close.</summary>
    private sealed class Closing(Action close) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            close();
            return ValueTask.CompletedTask;
        }
    }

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

    private Error Unexpected(Exception exception, OperationDescriptor descriptor)
    {
        var trace = Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString();
        LogUnexpected(log, exception, descriptor.Name, trace);
        return Error.Internal(trace, repeats: RepeatedBugException.In(exception));
    }

    private async Task<Result<JsonElement>> SendFoundAsync(Entry entry, Result<OperationDescriptor> found, JsonElement input, Principal principal,
        string? pinned, string? key, ActivityContext enqueuedBy, CancellationToken ct, HttpArrival? http = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var descriptor = found.Value;
        using var observed = Observe(Call.Send, descriptor, principal, entry, enqueuedBy, http);
        var operation = ReadInput(descriptor, input, observed);
        if (!operation.IsSuccess)
        {
            return operation.Error;
        }
        var result = await RunAsync(descriptor, operation.Value, principal, input, pinned, key, observed, ct);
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
    /// would hide a job from it: the runtime role reads none of the table.
    /// </summary>
    internal async Task SweepProcessKeysAsync(string jobs, CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, "processes' keys");
        await using var unit = await services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(null, ReadOnly: false), Sweeper, Unwitnessed.Instance, ct);
        await unit.SweepProcessKeysAsync(jobs, ct);
        await unit.CommitAsync(ct);
    }

    private static Result<WorkScope> Confine(Result<WorkScope> scoped, OperationDescriptor descriptor, Principal principal) =>
        scoped.IsSuccess && Confined.TryGetValue(principal, out var to) && (scoped.Value.Key != to.Key || scoped.Value.Unscoped != to.Unscoped)
            ? Error.Forbidden(LeveeErrors.ScopeViolation,
                $"{descriptor.Name} would run {(scoped.Value.Key is { } key ? $"in {key}" : scoped.Value.Unscoped ? "in no one's scope" : "across every scope")}, "
                + "outside the scope its process was started in.")
            : scoped;

    // wire: the input as it was received, for an operation sent as JSON, which is answered as JSON; null for one sent typed.
    private async Task<Result<object?>> RunAsync(OperationDescriptor descriptor, IOperation operation, Principal principal,
        JsonElement? wire, string? pinned, string? key, Observation observed, CancellationToken ct)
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
        var scoped = Confine(ScopeOf(descriptor, operation, principal, pinned), descriptor, principal);
        if (scoped.IsSuccess)
        {
            observed.Scoped(scoped.Value);
            if (observed.SentBy is { } sender && !ReadCacheKeys.Covers(sender.Scope, scoped.Value))
            {
                sender.ReadsBeyondItsPartition = true;
            }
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
            // A write the run sends in a step: kept under the step's key, of what it is, the caller's own key, if any, part of it.
            if (refused is null && scoped.IsSuccess && !descriptor.ReadOnly && run is not null && ProcessStep.Current is { } current
                && ReferenceEquals(current.Run, run))
            {
                step = current.KeyOf(descriptor.Name, scoped.Value, key, StepInput(descriptor, current, scoped.Value, operation, run.Seal));
            }
            // Twice in one run of a step, the second would only be answered as the first: a loop that sends the same write is a bug.
            if (step is not null && !(taken = step.Step.Take(step)))
            {
                throw new InvalidOperationException(ProcessChecks.StepSentTwice.Format(step.Step.Name, descriptor.Name));
            }
            result = refused ?? (scoped.IsSuccess
                ? await RunCoreAsync(descriptor, operation, input, principal, scoped.Value, wire, sent, key, step, run?.Enlist, observed, ct)
                : scoped.Error);
        }
        catch (AttemptSuperseded)
        {
            // Rolled back with the transaction the lock failed; the process's run ends, and its rescuer's goes on.
            var superseded = Error.Unavailable(LeveeErrors.Cancelled, $"{descriptor.Name} was sent by a process whose attempt was superseded.");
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

    /// <summary>
    /// Whether <paramref name="principal"/> may run <paramref name="operation"/>, without running it: its scope, then the
    /// access policy. What every call is checked by first, and what a job's enqueue is checked by, as its caller. Asked alone
    /// it's no call (the job is one when it runs), so it isn't observed; but its policy runs as no operation, as every call's
    /// does, even when a handler asks (enqueuing).
    /// </summary>
    /// <returns>Null to allow; the refusal otherwise.</returns>
    internal async Task<Error?> AuthorizeAsync(IOperation operation, Principal principal, CancellationToken ct)
    {
        using var alone = AmbientOperation.Suspend();
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(principal);
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Error.NotFound(LeveeErrors.UnknownOperation, $"{operation.GetType().Name} isn't in the catalog.");
        }
        var scope = ScopeOf(descriptor, operation, principal);
        return scope.IsSuccess ? await AuthorizeAsync(descriptor, operation, principal, scope.Value, observed: null, ct) : scope.Error;
    }

    /// <summary>As <see cref="AuthorizeAsync(IOperation, Principal, CancellationToken)"/>, with the scope it authorized: what a job stores to run in.</summary>
    internal async Task<Result<WorkScope>> AuthorizeScopeAsync(IOperation operation, Principal principal, CancellationToken ct)
    {
        using var alone = AmbientOperation.Suspend();
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Error.NotFound(LeveeErrors.UnknownOperation, $"{operation.GetType().Name} isn't in the catalog.");
        }
        // A confined process's enqueue is held to its scope as its own steps are.
        var scope = Confine(ScopeOf(descriptor, operation, principal), descriptor, principal);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        return await AuthorizeAsync(descriptor, operation, principal, scope.Value, observed: null, ct) is { } denied ? denied : scope.Value;
    }

    /// <summary>As <see cref="AuthorizeAsync(IOperation, Principal, CancellationToken)"/>, by name and JSON, for a client.</summary>
    internal async Task<Error?> AuthorizeFromClientAsync(string name, JsonElement input, Principal principal, CancellationToken ct)
    {
        using var alone = AmbientOperation.Suspend();
        ArgumentNullException.ThrowIfNull(principal);
        var found = Find(name, fromClient: true);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var operation = ContractWire.ReadInput(found.Value, input, e => LogInputRefused(log, e, found.Value.Name));
        if (!operation.IsSuccess)
        {
            return operation.Error;
        }
        var scope = ScopeOf(found.Value, operation.Value, principal);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        try
        {
            return await AuthorizeAsync(found.Value, operation.Value, principal, scope.Value, observed: null, ct)
                ?? await AdmitAsync(found.Value, operation.Value, principal, scope.Value, observed: null, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            return Unexpected(e, found.Value);
        }
    }

    private bool? _listsByCaller;

    /// <summary>
    /// Whether the app's policy answers <see cref="IAccessPolicy.ListsAsync"/>. A projection lists by caller only then, so one
    /// whose policy doesn't lists as it always did, without resolving a caller it never needed.
    /// </summary>
    internal bool ListsByCaller => _listsByCaller ??= Answers(access);

    private static bool Answers(IAccessPolicy policy)
    {
        var map = policy.GetType().GetInterfaceMap(typeof(IAccessPolicy));
        var at = Array.FindIndex(map.InterfaceMethods, m => m.Name == nameof(IAccessPolicy.ListsAsync));
        return map.TargetMethods[at].DeclaringType != typeof(IAccessPolicy);
    }

    /// <summary>
    /// Which of <paramref name="operations"/> the access policy lists to <paramref name="principal"/>, in their order. A
    /// policy that throws fails the listing, as it fails a call: answered internal, never as every operation.
    /// </summary>
    internal async Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(Principal principal, IEnumerable<OperationDescriptor> operations,
        CancellationToken ct)
    {
        using var alone = AmbientOperation.Suspend();
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(operations);
        List<OperationDescriptor> listed = [];
        foreach (var operation in operations)
        {
            bool lists;
            try
            {
                using (AmbientOperation.Check())
                {
                    lists = await access.ListsAsync(principal, operation, ct);
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                return Unexpected(e, operation);
            }
            if (lists)
            {
                listed.Add(operation);
            }
        }
        return Result<IReadOnlyList<OperationDescriptor>>.Success(listed);
    }

    /// <summary>
    /// The admissions alone, in a read-only unit of work of their own: what a subscription, which holds no transaction while it
    /// streams, is admitted by as it opens and each time a projection checks it again.
    /// </summary>
    private async Task<Error?> AdmitAsync(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope, Observation? observed,
        CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, descriptor.Name);
        var admissions = services.ServiceProvider.GetServices<IAdmission>().ToList();
        if (admissions.Count == 0)
        {
            return null;
        }
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        try
        {
            var reading = scope with { ReadOnly = true };
            await using var unit = await factory.BeginAsync(reading, principal, (ITransactionWitness?)observed ?? Unwitnessed.Instance, ct);
            var context = new OperationContext(principal, descriptor, reading, Now());
            services.ServiceProvider.GetRequiredService<CurrentOperation>().Context = context;
            foreach (var admission in admissions)
            {
                if (await AdmitOneAsync(admission, operation, context, ct) is { } refused)
                {
                    observed?.Refused(Refuser.Admission, admission.GetType(), refused);
                    return refused;
                }
            }
            return null;
        }
        catch (Exception e) when (factory.Classify(e) is { } error)
        {
            return error;
        }
    }

    /// <summary>One admission's decision, in a check's holder of its own: what it left running acts for no call once it returns.</summary>
    private static async Task<Error?> AdmitOneAsync(IAdmission admission, IOperation operation, OperationContext context, CancellationToken ct)
    {
        using (AmbientOperation.Check())
        {
            return await admission.AdmitAsync(operation, context, ct);
        }
    }

    /// <summary>The operation's one time. Postgres keeps microseconds; Linux's clock ticks in 100ns, so an unrounded time wouldn't read back equal.</summary>
    private DateTimeOffset Now()
    {
        var now = time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private async Task<Error?> AuthorizeAsync(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope,
        Observation? observed, CancellationToken ct)
    {
        Error? denied;
        using (AmbientOperation.Check())
        {
            denied = await access.AuthorizeAsync(new AccessRequest(principal, descriptor, operation, scope), ct);
        }
        if (denied is not null)
        {
            LogDenied(log, descriptor.Name, denied.Code);
            observed?.Refused(Refuser.AccessPolicy, access.GetType(), denied);
        }
        return denied;
    }

    /// <summary>
    /// Where the operation runs, as it declares: its input's scope, its caller's, or every scope (platform). A scope it needs
    /// and lacks is a refusal, never the platform's by default.
    /// </summary>
    /// <summary>A scope key the app computes (a getter that parses an id) may throw: a bug, answered as one.</summary>
    // pinned: the caller's scope as it was when the work was asked for (a job's enqueue, a stream's opening). A caller-scoped
    // operation whose caller is now scoped elsewhere is refused, not moved there.
    private Result<WorkScope> ScopeOf(OperationDescriptor descriptor, IOperation operation, Principal principal, string? pinned = null)
    {
        try
        {
            // Read once: every decision in the call is about the same scope, however the principal computes it.
            var caller = (principal as IScopedPrincipal)?.ScopeKey;
            if (pinned is not null && descriptor.CallerScoped && caller != pinned)
            {
                return Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name}'s caller is now scoped elsewhere than when it was asked for.");
            }
            var scoped = Scoping(descriptor, operation, caller);
            return principal is AnonymousPrincipal && (scoped is { IsSuccess: false, Error.Code: LeveeErrors.CallerUnscoped })
                ? Error.Unauthenticated($"{descriptor.Name} runs in its caller's own scope: sign in first.")
                // Every tenant's rows are never what anyone may do, whatever the policy grants: that's Unscoped, which sees none.
                : principal is AnonymousPrincipal && scoped is { IsSuccess: true, Value.Platform: true }
                    ? Error.Unauthenticated($"{descriptor.Name} runs across every scope: sign in first.")
                    : scoped;
        }
        catch (Exception e)
        {
            return Unexpected(e, descriptor);
        }
    }

    private static Result<WorkScope> Scoping(OperationDescriptor descriptor, IOperation operation, string? caller) =>
        (descriptor.Platform || descriptor.Unscoped, descriptor.CallerScoped, operation) switch
        {
            (true, false, not IScopedOperation) when !(descriptor.Platform && descriptor.Unscoped) =>
                new WorkScope(null, descriptor.ReadOnly) { Unscoped = descriptor.Unscoped },
            (false, true, not IScopedOperation) => caller is { } key && !string.IsNullOrWhiteSpace(key)
                ? new WorkScope(key, descriptor.ReadOnly)
                : Error.Forbidden(LeveeErrors.CallerUnscoped, $"{descriptor.Name} runs in its caller's scope, and this caller has none."),
            (false, false, IScopedOperation { ScopeKey: { } key }) when !string.IsNullOrWhiteSpace(key) => new WorkScope(key, descriptor.ReadOnly),
            (false, false, IScopedOperation) => Error.Validation(LeveeErrors.ScopeMissing, $"{descriptor.Name} needs its scope."),
            _ => Error.Forbidden(LeveeErrors.ScopeUndeclared, $"{descriptor.Name} must declare one scope: its input's, its caller's, none, or the platform's."),
        };

    private static bool IsKey(string key) => key.Length is > 0 and <= 255 && !key.Any(char.IsControl);

    private async Task<Result<object?>> RunCoreAsync(OperationDescriptor descriptor, IOperation operation, string? input, Principal principal, WorkScope scope,
        JsonElement? wire, JsonElement sent, string? key, StepKey? step, Func<IServiceProvider, CancellationToken, Task>? enlist, Observation observed,
        CancellationToken ct)
    {
        if (await AuthorizeAsync(descriptor, operation, principal, scope, observed, ct) is { } denied)
        {
            return denied;
        }

        await using var services = OwnedScope.Of(scopes, log, descriptor.Name);
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        try
        {
            await using var unit = await factory.BeginAsync(scope, principal, observed, ct);
            // First, before anything else reads or writes: a read commits nothing a stale run could leave, and Postgres takes
            // no row lock in a read-only transaction.
            if (enlist is not null && !scope.ReadOnly)
            {
                await enlist(services.ServiceProvider, ct);
            }
            // Named before its admissions read, so what they read of the root is seen as it's read, tracked or not.
            if (operation is IVersionedOperation named)
            {
                unit.Name(named);
            }
            var context = new OperationContext(principal, descriptor, scope, Now()) { Unit = unit };
            services.ServiceProvider.GetRequiredService<CurrentOperation>().Context = context;
            // Its generation before anything reads: what an admission loads stays tracked, and a handler handed it would
            // otherwise keep it under a generation a write since has moved.
            var keeping = await KeepingAsync(descriptor, operation, scope, principal, unit, services.ServiceProvider, ct);
            foreach (var admission in services.ServiceProvider.GetServices<IAdmission>())
            {
                if (await AdmitOneAsync(admission, operation, context, ct) is { } refused)
                {
                    observed.Refused(Refuser.Admission, admission.GetType(), refused);
                    return refused;
                }
            }
            // After the policy and admissions allowed this call, so a kept result is answered only to whom the read would be.
            if (keeping is { } held && await AnsweredAsync(descriptor, held, wire is not null, observed, ct) is { } answered)
            {
                await unit.CommitAsync(ct);
                return answered;
            }
            var seal = step?.Step.Run.Seal;
            // A step's write is answered again to its rerun, so a secret it answers is kept only as its steps' results are: sealed.
            if (step is not null && seal is null && LeveeJson.FindSecret(descriptor.ResultType, LeveeJson.Options) is { } secret)
            {
                throw new InvalidOperationException(ProcessChecks.StepWriteSecretUnsealed.Format(descriptor.Name, step.Step.Name, secret));
            }
            // After the admissions, so a refused caller learns nothing of what a key did; before the handler, so a repeat never runs it.
            // A step's key, the caller's own part of it, is kept until the process's job has completed, however long its reruns take.
            var claimed = step is not null
                ? new IdempotencyKey(principal.Subject, descriptor.Name, step.Key, step.Input, Lifetime: null, Replayable: true)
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
            // Held to the version its caller saw from here, a fresh request's alone: a key's repeat answers what it did, whose own
            // write moved that version. What an admission read of the root is held as it was read; what loads after, as it loads.
            if (operation is IVersionedOperation)
            {
                unit.Expect();
            }
            var handle = descriptor.HandlerOf(services.ServiceProvider);
            observed.Ran();
            Result<object?> result;
            using (AmbientOperation.Enter(context))
            {
                result = await handle(operation, context, ct);
            }
            if (!result.IsSuccess && ReferenceEquals(result.Error, Error.Uninitialized))
            {
                throw new InvalidOperationException($"{descriptor.Name}'s handler returned default(Result<T>): neither a value nor an error.");
            }
            if (!result.IsSuccess)
            {
                if (!descriptor.Declares(result.Error.Code))
                {
                    if (options.RefuseUndeclaredErrors)
                    {
                        // A test switch: the answer names what to declare, where production would only log it.
                        var undeclared = Unexpected(new InvalidOperationException($"{descriptor.Name} failed with {result.Error.Code}, which its contract doesn't declare."), descriptor);
                        return undeclared with
                        {
                            Message = $"{descriptor.Name} failed with '{result.Error.Code}', which it doesn't declare: add it to [Operation(..., Errors = [...])]. ({undeclared.Trace})",
                        };
                    }
                    LogUndeclaredError(log, descriptor.Name, result.Error.Code);
                }
                return result;
            }
            // Written once and read back, before the commit: a result its own contract can't read is a bug the write rolls back
            // with. A keyed write's first answer and every replay are that one wire, however the handler's result enumerates or
            // its converters write; so is the answer whose facts are kept (its audit record, its event, its outcome), so what's
            // kept is what the caller got, a sequence that enumerates once included.
            var typed = result.Value;
            string? unmarked = null;
            string? keep = null;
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
                keep = keeping is null ? null : written.GetRawText();
                // Written once: what nothing in its shape marks is kept as the wire wrote it, not written again for the audit.
                unmarked = LeveeJson.FindMarked(descriptor.ResultType, LeveeJson.Options) is null ? written.GetRawText() : null;
                result = Result<object?>.Success(wire is not null ? written : copy);
            }
            if (descriptor.Audited)
            {
                observed.Result = unmarked ?? RedactResult(descriptor, typed);
                unit.Audit(new AuditEntry(context.Now, scope.Key, principal.Subject, descriptor.Name, input ?? Redact(operation))
                {
                    Result = observed.Result,
                    SubjectKind = principal.Kind,
                    Entry = observed.Entry,
                    Credential = observed.Credential,
                    Http = observed.Http,
                    TraceId = observed.TraceId,
                    AppVersion = options.AppVersion,
                    Events = context.Tracked,
                });
            }
            else if (observed.Drained || KeepsResults)
            {
                observed.Result = SafeRedactResult(descriptor, typed);
                observed.Tracked = context.Tracked;
            }
            await unit.CommitAsync(ct);
            // A read it sent elsewhere (another partition, every scope) is under a generation its key doesn't hold.
            if (keeping is { } keeper && keep is not null && !context.ReadsBeyondItsPartition)
            {
                await KeepAsync(descriptor, keeper, keep);
            }
            return result;
        }
        catch (Exception e) when (factory.Classify(e) is { } error)
        {
            LogRefusedByStore(log, descriptor.Name, error.Code);
            return error.Code == LeveeErrors.UndeclaredWrite
                ? Error.Forbidden(error.Code, $"{descriptor.Name} tried to write, but its contract declares only reads.")
                : error;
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

    /// <summary>A <see cref="CachedAttribute"/> read's store and key in this transaction, or null where its result isn't kept here.</summary>
    private async Task<Keeping?> KeepingAsync(OperationDescriptor descriptor, IOperation operation, WorkScope scope, Principal principal, IUnitOfWork unit,
        IServiceProvider services, CancellationToken ct)
    {
        // A secret only its value's own type declares (behind an interface) is past what start refused (LEVEE121): its key would
        // hold the secret's digest.
        if (descriptor.Cached is not { } cached || !scope.ReadOnly || scope.Platform || services.GetService<IReadCache>() is not { } store
            || LeveeJson.FindSecretIn(operation, descriptor.InputType, LeveeJson.Options) is not null
            || await unit.ReadGenerationAsync(ct) is not { } generation)
        {
            return null;
        }
        if (ReadCacheKeys.Of(descriptor, cached, operation, scope, principal, generation, () => descriptor.HandlerType(services), options.AppVersion) is not { } key)
        {
            LogCallerUnkeyed(log, descriptor.Name, principal.GetType().Name);
            return null;
        }
        return new Keeping(store, cached, key);
    }

    /// <summary>
    /// The result kept under the read's key, as its caller is answered: the wire it was kept as, or read back typed. One its
    /// contract can't read (a store holding another build's under a key that collided) is a miss, logged.
    /// </summary>
    private async Task<Result<object?>?> AnsweredAsync(OperationDescriptor descriptor, Keeping keeping, bool asWire, Observation observed, CancellationToken ct)
    {
        if (await keeping.Store.GetAsync(keeping.Key, ct) is not { } hit)
        {
            observed.ReadCache(hit: false);
            return null;
        }
        object? typed;
        JsonElement kept;
        try
        {
            kept = Parse(hit);
            typed = Read(descriptor, kept);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            LogKeptUnreadable(log, e, descriptor.Name);
            observed.ReadCache(hit: false);
            return null;
        }
        observed.ReadCache(hit: true);
        if (observed.Drained || KeepsResults)
        {
            observed.Result = SafeRedactResult(descriptor, typed);
        }
        return Result<object?>.Success(asWire ? kept : typed);
    }

    /// <summary>Keeps a read's result once its transaction ended: a store that refuses it is logged, and the read stands.</summary>
    private async Task KeepAsync(OperationDescriptor descriptor, Keeping keeping, string result)
    {
        try
        {
            await keeping.Store.SetAsync(keeping.Key, result, TimeSpan.FromSeconds(keeping.Cached.Seconds), ReadCacheKeys.HoldsPersonal(descriptor.ResultType),
                CancellationToken.None);
        }
        catch (Exception e)
        {
            LogKeepFailed(log, e, descriptor.Name);
        }
    }

    private sealed record Keeping(IReadCache Store, CachedAttribute Cached, string Key);

    private static JsonElement Parse(string wire)
    {
        using var document = JsonDocument.Parse(wire);
        return document.RootElement.Clone();
    }

    /// <summary>A result Levee wrote itself, read back: one its own contract can't read is a bug.</summary>
    private static object? Read(OperationDescriptor descriptor, JsonElement wire) =>
        ContractWire.ReadResult(descriptor, wire, problem => throw new InvalidOperationException(problem)).Value;

    /// <summary>A result its contract says may carry a secret, at any depth or in any subtype it declares: never kept, never replayed.</summary>
    private static bool DeclaresSecret(OperationDescriptor descriptor) => LeveeJson.FindSecret(descriptor.ResultType, LeveeJson.Options) is not null;

    /// <summary>
    /// Where it was asked (its scope's kind), and the input as the wire carried it (as it was received, or written once from
    /// a typed send), its objects' members in one order (a dictionary's entries in any order are the same input; a member
    /// sent twice was refused as it was read), its arrays' as they are: what a key's repeat is compared by. Never read and
    /// written again, so a converter that writes something new each time can't make a repeat another request.
    /// </summary>
    // byValue: each number written by its value, whoever wrote it (a value object's own converter), as the canonical form's are.
    // keyed: the run's keyed hash, in place of SHA-256, where what's hashed holds a secret.
    internal static byte[] Hash(WorkScope scope, JsonElement input, bool byValue = false, Func<byte[], byte[]>? keyed = null)
    {
        // From the element, not a JsonObject: members that differ only in case ("ABC", "abc") are two members on the wire.
        void Write(Utf8JsonWriter writer, JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var member in element.EnumerateObject().OrderBy(m => m.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(member.Name);
                        Write(writer, member.Value);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in element.EnumerateArray())
                    {
                        Write(writer, item);
                    }
                    writer.WriteEndArray();
                    break;
                case JsonValueKind.Number when byValue:
                    writer.WriteRawValue(element.TryGetDecimal(out var number)
                        ? number == 0 ? "0" : number.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)
                        : element.GetDouble() is var real && real == 0 ? "0" : element.GetDouble().ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default:
                    element.WriteTo(writer);
                    break;
            }
        }
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            // Where it was asked, by kind: a platform's and an unscoped request share an empty scope key, and aren't one request.
            writer.WriteStartArray();
            writer.WriteStringValue(scope.Platform ? "platform" : scope.Unscoped ? "unscoped" : "scoped");
            // No input at all reads as an empty object, so it's that.
            if (input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }
            else
            {
                Write(writer, input);
            }
            writer.WriteEndArray();
        }
        return keyed is null ? System.Security.Cryptography.SHA256.HashData(buffer.WrittenSpan) : keyed(buffer.WrittenSpan.ToArray());
    }

    /// <summary>
    /// What a key's repeat is compared by, as the key keeps it: <see cref="Hash"/> of the wire, each value a [Secret] is at
    /// written as its marker, so no digest of a secret is kept to try values against, and a repeat that differs only in a
    /// secret is the same request. Where a secret's place isn't in the wire (left to its default), the input as written.
    /// </summary>
    private static byte[] KeptHash(WorkScope scope, IOperation operation, Type type, JsonElement sent) =>
        LeveeJson.WithoutSecrets(operation, type) is not { } unsecret ? Hash(scope, sent)
        : Unsecret(sent, unsecret) is { } masked ? Hash(scope, masked)
        : Hash(scope, unsecret, byValue: true);

    /// <summary>
    /// <paramref name="sent"/> as it was received, each value <paramref name="unsecret"/> holds a marker at written as that
    /// marker, members matched case-blind as they're read; null unless every marker found its place.
    /// </summary>
    private static JsonElement? Unsecret(JsonElement sent, JsonElement unsecret)
    {
        const string Marker = "[secret]";
        var placed = 0;
        void Write(Utf8JsonWriter writer, JsonElement value, JsonElement? marked)
        {
            if (marked is { ValueKind: JsonValueKind.String } mark && mark.ValueEquals(Marker))
            {
                writer.WriteStringValue(Marker);
                placed++;
                return;
            }
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var member in value.EnumerateObject())
                    {
                        writer.WritePropertyName(member.Name);
                        Write(writer, member.Value, marked is { ValueKind: JsonValueKind.Object } holder ? Member(holder, member.Name) : null);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    var at = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        Write(writer, item, marked is { ValueKind: JsonValueKind.Array } items && at < items.GetArrayLength() ? items[at] : null);
                        at++;
                    }
                    writer.WriteEndArray();
                    break;
                default:
                    value.WriteTo(writer);
                    break;
            }
        }
        static JsonElement? Member(JsonElement holder, string name)
        {
            foreach (var member in holder.EnumerateObject())
            {
                if (string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return member.Value;
                }
            }
            return null;
        }
        static int Markers(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => element.ValueEquals(Marker) ? 1 : 0,
            JsonValueKind.Object => element.EnumerateObject().Sum(m => Markers(m.Value)),
            JsonValueKind.Array => element.EnumerateArray().Sum(Markers),
            _ => 0,
        };
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, sent, unsecret);
        }
        if (placed != Markers(unsecret))
        {
            return null;
        }
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// What a process's step's write is: its input read as it was read, written canonically (<see cref="LeveeJson.Canonical"/>),
    /// so an equal value however it was written, and a member added since with its default, is the same write.
    /// </summary>
    internal static byte[] StepHash(WorkScope scope, object input, Type type) =>
        Hash(scope, JsonSerializer.SerializeToElement(input, type, LeveeJson.Canonical), byValue: true);

    /// <summary>
    /// What a step's write is keyed by: <see cref="StepHash"/>, or, where its input carries a [Secret], the run's keyed hash
    /// of it, so two writes that differ only in a secret stay two and no digest of one is kept to try values against.
    /// </summary>
    private static byte[] StepInput(OperationDescriptor descriptor, ProcessStep step, WorkScope scope, IOperation operation, ResultSeal? seal)
    {
        if (LeveeJson.FindSecretIn(operation, descriptor.InputType, LeveeJson.Options) is not { } secret)
        {
            return StepHash(scope, operation, descriptor.InputType);
        }
        return seal is null
            ? throw new InvalidOperationException(ProcessChecks.StepWriteSecretInputUnsealed.Format(descriptor.Name, step.Name, secret))
            : Hash(scope, JsonSerializer.SerializeToElement(operation, descriptor.InputType, LeveeJson.Canonical), byValue: true, seal.Key);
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
            LogUnredactable(log, e, descriptor.ResultType.Name);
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
            LogUnredactable(log, e, operation.GetType().Name);
            return "\"[unredactable]\"";
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Denied {Operation}: {Reason}")]
    private static partial void LogDenied(ILogger logger, string operation, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording how {Operation} ended failed in {Recorder}")]
    private static partial void LogOutcomeFailed(ILogger logger, Exception exception, string operation, string recorder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s input was refused by its own type")]
    private static partial void LogInputRefused(ILogger logger, Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Input}, the input of an operation, couldn't be serialized for its outcome")]
    private static partial void LogUnredactable(ILogger logger, Exception exception, string input);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed unexpectedly (trace {Trace})")]
    private static partial void LogUnexpected(ILogger logger, Exception exception, string operation, string trace);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed with {Code}, which its contract doesn't declare: add it to [Operation(Errors = ...)]")]
    private static partial void LogUndeclaredError(ILogger logger, string operation, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation} was refused by the store: {Reason}")]
    private static partial void LogRefusedByStore(ILogger logger, string operation, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s kept result couldn't be read as its contract, so it was read again")]
    private static partial void LogKeptUnreadable(ILogger logger, Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s result isn't kept: its caller, a {Principal}, can't be written as JSON, which is what tells one caller's result from another's")]
    private static partial void LogCallerUnkeyed(ILogger logger, string operation, string principal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation}'s result couldn't be kept; the read stands")]
    private static partial void LogKeepFailed(ILogger logger, Exception exception, string operation);
}

/// <summary>An operation that failed where no result can carry it: a subscription whose handler threw mid-stream.</summary>
public sealed class OperationFailedException : Exception
{
    public OperationFailedException(Error error, Exception inner)
        : base($"{error.Code}: {error.Message}", inner) =>
        Error = error;

    /// <summary>A failure told from elsewhere (a stream's last event, over the wire), with no exception of this process behind it.</summary>
    internal OperationFailedException(Error error)
        : base($"{error.Code}: {error.Message}") =>
        Error = error;

    public Error Error { get; }
}

public sealed class LeveeOptions
{
    /// <summary>
    /// A handler failing with a code its operation doesn't declare is a bug, answered <c>internal</c>, rather than only
    /// logged. For tests, where every path an assertion takes is checked against the contract; production keeps the code.
    /// </summary>
    public bool RefuseUndeclaredErrors { get; set; }

    /// <summary>How often a projection streaming a subscription writes something, so an idle proxy doesn't close it.</summary>
    public TimeSpan SubscriptionKeepAlive { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How often a projection checks again that a subscription's caller may still read it (a revoked key, a lost
    /// membership), ending the stream when not: a subscription is authorized as it opens, and may outlive that.
    /// </summary>
    public TimeSpan SubscriptionRecheck { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long the <see cref="IOperationOutcome"/> recorders, together, have to record how an operation ended: built,
    /// recording and disposed. The caller waits for them, after the commit too, so past it they're cancelled, logged, and left
    /// running, unawaited.
    /// </summary>
    public TimeSpan OutcomeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a write's idempotency key holds, counted from just before its commit (what runs at COMMIT, a deferred
    /// constraint, runs inside it): a retry within it gets the first result back; one after it runs as a new request. A
    /// process's step's key isn't held to it: it's kept while the process's job's row is in Oxbow's table, in any state.
    /// </summary>
    public TimeSpan IdempotencyKeyLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// The release writing the audit and product events: the entry assembly's informational version by default, so a fact
    /// says which build made it, during a rolling deploy too.
    /// </summary>
    public string? AppVersion { get; set; } = EventFacts.EntryVersion();
}

/// <summary>
/// The key a process's step sends a write under, in the step that sent it, for the operation and the scope its row is under,
/// and the hash of the write's canonical input, which it's compared by.
/// </summary>
internal sealed record StepKey(ProcessStep Step, string Operation, string Scope, string Key, byte[] Input);

/// <summary>A stream a projection opened: its items, and who it was opened for, where, for its rechecks.</summary>
internal sealed record OpenedSubscription(IAsyncEnumerable<JsonElement> Items, OperationDescriptor Descriptor, IOperation Subscription, string Subject,
    WorkScope Scope)
{
    /// <summary>Whether one of <see cref="Items"/> is where the handler starts following what changes, not an item.</summary>
    public static bool IsFollowing(JsonElement item) => item.ValueKind == JsonValueKind.Undefined;
}
