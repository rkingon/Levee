using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    public async Task<Result<IAsyncEnumerable<TItem>>> SubscribeAsync<TItem>(ISubscription<TItem> subscription, Principal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        UnfilteredStream(subscription.GetType().Name);
        if (catalog.Find(subscription.GetType()) is not { } descriptor)
        {
            return Unknown(subscription);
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
        var view = new System.Runtime.CompilerServices.StrongBox<HeldRoles?>();
        var opened = await OpenAsync(descriptor, subscription.Value, principal, scoped, observed, ct, view);
        if (!opened.IsSuccess)
        {
            return opened.Error;
        }
        var end = Ends.TryGetValue(opened.Value, out var streamed) ? streamed : throw new InvalidOperationException("Only a stream the dispatcher opened is projected.");
        return new OpenedSubscription(Wire(Marked(opened.Value), descriptor, CancellationToken.None), descriptor, subscription.Value, subject, scoped.Value)
        {
            Held = HeldPlace(principal),
            Context = end.Context!,
            Resumes = Resumes(descriptor),
            View = view.Value,
            // As it was received, never read and written again: a converter that writes something new each time can't make
            // the same stream another.
            Input = Convert.ToHexString(Hash(scoped.Value, input)),
        };
    }

    /// <summary>
    /// What a position a resumable stream hands its reader is bound to, as a digest: the stream's name, who opened it (its subject,
    /// the client acting for it, its credential's access words, the holder it held and where), the scope it reads in, the caller's roles
    /// there, and its input as the wire carried it. A reader resuming as anyone else, elsewhere or with another input, reads whole.
    /// </summary>
    internal static string ResumeBinding(OpenedSubscription opened, Principal caller)
    {
        var facts = JsonSerializer.Serialize(new object?[]
        {
            opened.Descriptor.Name, opened.Subject, StaffDelegation.ClientOf(caller),
            CredentialLimits.Of(caller)?.Order(StringComparer.Ordinal).ToArray(), opened.Held?.Scope, opened.Held?.Holder,
            opened.Scope.Key, opened.Scope.Parent, opened.Scope.Platform, opened.View?.Bound, opened.Input,
        });
        return Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(facts)));
    }

    /// <summary>Whether a subscription is handled by a handler that resumes (<see cref="IResumableSubscriptionHandler{TSubscription, TItem}"/>).</summary>
    internal bool Resumes(OperationDescriptor descriptor)
    {
        if (descriptor.ResumableHandler is not { } handler)
        {
            return false;
        }
        using var services = scopes.CreateScope();
        return services.ServiceProvider.GetService<Microsoft.Extensions.DependencyInjection.IServiceProviderIsService>()?.IsService(handler) == true;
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
        // The stream's handler sends as its opener, whatever scope the stream itself is in: a held caller's holder, and the
        // scope it holds it in, are what it opened as.
        if (HeldPlace(now) != opened.Held)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, "The stream's caller now holds another holder, or holds it elsewhere: open it again.");
        }
        var scope = ScopeOf(opened.Descriptor, opened.Subscription, now, opened.Scope.Key);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        // What the caller is now may be one that couldn't open it.
        if ((HeldToParent(opened.Descriptor, now, "is kept open") ?? StreamsUnderParent(opened.Descriptor, now)) is { } held)
        {
            return held;
        }
        observed.Scoped(opened.Scope);
        try
        {
            var view = new System.Runtime.CompilerServices.StrongBox<HeldRoles?>();
            var refused = await AuthorizeAsync(opened.Descriptor, opened.Subscription, now, opened.Scope, observed, ct)
                ?? await AdmitAsync(opened.Descriptor, opened.Subscription, now, opened.Scope, observed, ct, view);
            // What a resumable stream sent was read as the roles it opened with, and a position it hands out is bound to them: a
            // caller who now holds other roles there opens it again, and is told to discard what it holds.
            return refused ?? (opened.Resumes && !Equals(view.Value, opened.View)
                ? Error.Unavailable(LeveeErrors.ViewChanged, "The stream's caller now holds other roles where it reads: open it again.")
                : null);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            return Unexpected(e, opened.Descriptor);
        }
    }

    /// <summary>Where a held caller holds its holder, its scope's key and the holder; null for a caller holding none.</summary>
    private static (string? Scope, string Holder)? HeldPlace(Principal principal) =>
        HeldBy(principal) is { } holder ? ((principal as IScopedPrincipal)?.ScopeKey, holder) : null;

    private async Task<Result<IAsyncEnumerable<JsonElement>>> SubscribeFoundAsync(Entry entry, Result<OperationDescriptor> found, JsonElement input,
        Principal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        UnfilteredStream(found.IsSuccess ? found.Value.Name : "an unknown stream");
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
        await foreach (var each in Wire(items, descriptor, ct))
        {
            if (each.Mark is null)
            {
                yield return each.Item;
            }
        }
    }

    /// <summary>A stream's items as JSON, beside where it follows (a JSON element of no value) and what a resumable one says (<see cref="StreamMark"/>).</summary>
    private async IAsyncEnumerable<StreamEvent> Wire(IAsyncEnumerable<object?> items, OperationDescriptor descriptor,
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
            if (item is StreamMark mark)
            {
                yield return new StreamEvent(default, mark);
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
            yield return new StreamEvent(json, null);
        }
    }

    private static async IAsyncEnumerable<TItem> Items<TItem>(IAsyncEnumerable<object?> items,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in items.WithCancellation(ct))
        {
            if (item is not StreamMark)
            {
                yield return (TItem)item!;
            }
        }
    }

    /// <summary>Refused before anything of it is looked at: a source's filter decides on reads that answer once.</summary>
    private static void UnfilteredStream(string name)
    {
        if (AmbientOperation.Filtering is { } filtering)
        {
            throw filtering.Refuse(InboundChecks.FilterStreams.Format(filtering.Source, name));
        }
    }

    /// <summary>Scoped and authorized now; its items come from a DI scope of its own that lives as long as they're read.</summary>
    private Task<Result<IAsyncEnumerable<object?>>> OpenAsync(OperationDescriptor descriptor, IOperation subscription, Principal principal,
        Observation observed, CancellationToken ct) =>
        OpenAsync(descriptor, subscription, principal, Confine(ScopeOf(descriptor, subscription, principal), descriptor, principal), observed, ct);

    private async Task<Result<IAsyncEnumerable<object?>>> OpenAsync(OperationDescriptor descriptor, IOperation subscription, Principal principal,
        Result<WorkScope> scoped, Observation observed, CancellationToken ct, System.Runtime.CompilerServices.StrongBox<HeldRoles?>? view = null)
    {
        observed.Input = SafeRedact(subscription);
        if (scoped.IsSuccess)
        {
            observed.Scoped(scoped.Value);
            // What it watches and admits is of its scope, whether or not it's ever read.
            ReadsIn(observed.PartOf, scoped.Value);
        }
        Error? denied;
        try
        {
            HoldFromSharedFill(descriptor, observed.SentBy, "opened");
            HoldToSender(descriptor, observed);
            HoldToDelivery(descriptor, observed, principal);
            denied = !scoped.IsSuccess ? scoped.Error
                : HeldToParent(descriptor, principal, "is opened") ?? StreamsUnderParent(descriptor, principal) ?? HeldAway(observed.PartOf, descriptor, scoped.Value, "opened from")
                ?? await AuthorizeAsync(descriptor, subscription, principal, scoped.Value, observed, ct);
            if (denied is null && scoped.IsSuccess)
            {
                denied = await AdmitAsync(descriptor, subscription, principal, scoped.Value, observed, ct, view);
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
        var end = new StreamEnd { Context = context };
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

        /// <summary>What the stream was authorized as, which each of its enumerations reads as it begins.</summary>
        public SubscriptionContext? Context { get; init; }

        public Error? Error { get; set; }

        /// <summary>Takes the failure unless the stream had one already; never catches it.</summary>
        public bool Failed(Func<Error> failure)
        {
            Error ??= failure();
            return false;
        }
    }

    private async IAsyncEnumerable<object?> Stream(OperationDescriptor descriptor, IOperation subscription, SubscriptionContext authorized, StreamFacts facts,
        StreamEnd end, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        // Each enumeration's own: whose read it's part of is its reader's alone, however many read one opened stream.
        var context = new SubscriptionContext(authorized.Principal, authorized.Descriptor, authorized.Scope) { ResumeAfter = authorized.ResumeAfter };
        var opened = time.GetTimestamp();
        // This enumeration's own end once a pull of it was refused, which another of the same stream doesn't end with.
        Error? ended = null;
        await using var closed = new Closing(() => Close(context, facts, opened, ended ?? end.Error));
        await using var services = OwnedScope.Of(scopes, log, descriptor.Name);
        var current = services.ServiceProvider.GetRequiredService<CurrentSubscription>();
        current.Context = context;
        current.Follow = end.Follow;
        var caller = new ProviderCaller(context.Principal, context.Scope, context.Descriptor.Name, facts.Entry, facts.Credential);
        // The subscription is current wherever its handler's code runs (built, each pull, disposed) and only there: between
        // pulls it's the reader's code that runs.
        IAsyncEnumerator<object?> items;
        using (AmbientOperation.Enter(context, caller))
        {
            items = descriptor.SubscribeAsync(services.ServiceProvider, subscription, context, ct).GetAsyncEnumerator(ct);
        }
        var pulled = false;
        // The hold every pull so far was read under, while they agree: what it read for a reader held to none, or to another
        // partition, a held reader isn't handed.
        ReadHold? pulledHeldTo = null;
        try
        {
            while (true)
            {
                bool more;
                var reader = Running;
                ReadsIn(reader, context.Scope);
                var away = HeldAway(reader, descriptor, context.Scope, "read from")
                    ?? (reader is { Scope.Consenting: true } consenting
                        ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} was read from {consenting.Descriptor.Name}, which consents for {consenting.Scope.Holder} and reads nothing of anyone's on.")
                        : null);
                if (away is null && pulled && reader?.HeldTo is { } heldTo && pulledHeldTo != heldTo)
                {
                    away = Error.Forbidden(LeveeErrors.ScopeViolation,
                        $"{descriptor.Name}, read from a read held to {heldTo}, was read before for a reader held to {pulledHeldTo?.ToString() ?? "none"}.");
                }
                if (away is not null)
                {
                    ended = away;
                    throw new OperationFailedException(away);
                }
                try
                {
                    // Its reader's, before the stream's own is entered: one opened elsewhere and read inside a fill is refused too. Read
                    // by another stream, or by an admission, it's part of what that one is part of.
                    HoldFromSharedFill(descriptor, AmbientOperation.Current as OperationContext, "read");
                    // What its handler read for an earlier reader (a batch it holds) may be what this one is handed.
                    if (pulled && !ReferenceEquals(reader, context.Reader))
                    {
                        reader?.ReadsBeyondEveryPartition();
                    }
                    pulledHeldTo = pulled && pulledHeldTo != reader?.HeldTo ? null : reader?.HeldTo;
                    (context.Reader, pulled) = (reader, true);
                    using (AmbientOperation.Enter(context, caller))
                    {
                        more = await items.MoveNextAsync();
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    end.Error = Error.Unavailable(LeveeErrors.Cancelled, $"{descriptor.Name} was cancelled by its reader.");
                    throw;
                }
                // A failure no result could carry (a vendor's stream that broke off as it was read): the stream ends with its error,
                // held to its contract as a returned one is.
                catch (OperationFailedException e)
                {
                    end.Error = ReferenceEquals(e.Error, Error.Uninitialized)
                        ? Unexpected(new InvalidOperationException($"{descriptor.Name}'s stream failed with default(Result<T>)'s error: neither a value nor an error."), descriptor)
                        : HeldToContract(descriptor, e.Error);
                    if (ReferenceEquals(end.Error, e.Error))
                    {
                        throw;
                    }
                    throw new OperationFailedException(end.Error, e);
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
                    if (item is not StreamMark)
                    {
                        ContractWire.Check(descriptor, item);
                    }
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
            // Its cleanup is part of whatever ends it (a refused pull, a disposal), held as that is and as its last pull was: a
            // held request never has it read another partition, nor an unheld one lift the hold it was read under. Ended under
            // a fill kept across scopes, it takes that one's hold alone: none of a fill's ancestry is carried into a stream. What
            // that cleanup reads is then no read's the fill is part of, so none of them keeps its result.
            if (Running is { } ending && !ReferenceEquals(ending, context.Reader))
            {
                var held = ReadHold.Both(context.Reader?.HeldTo, ending.HeldTo);
                var partOf = ending;
                if (ending.AcrossScopesFill is not null)
                {
                    ending.ReadsBeyondEveryPartition();
                    partOf = context.Reader;
                }
                context.Reader = held == partOf?.HeldTo
                    ? partOf
                    : new OperationContext(ending.Principal, ending.Descriptor, ending.Scope, ending.Now) { ReadFrom = partOf, HeldTo = held };
            }
            using (AmbientOperation.Enter(context, caller))
            {
                try
                {
                    try
                    {
                        await items.DisposeAsync();
                    }
                    // A handler whose cleanup throws is a bug of its stream's, however the stream had ended until then: told so,
                    // and left to propagate.
                    catch (Exception e) when (CleanupFailed(e))
                    {
                    }
                }
                finally
                {
                    // Its services' cleanup is its handler's too (a scoped dependency's may send), so it runs here, under the same
                    // hold; the scope's own disposal as the stream ends finds them disposed.
                    await services.DisposeAsync();
                }
            }
        }

        bool CleanupFailed(Exception e)
        {
            if (ended is null)
            {
                return end.Failed(() => Unexpected(e, descriptor));
            }
            ended = Unexpected(e, descriptor);
            return false;
        }
    }

    /// <summary>
    /// A stream carries no fill's ancestry into what it runs (its sends, the reads it keeps), so none is opened or read under a
    /// read kept across scopes.
    /// </summary>
    private static void HoldFromSharedFill(OperationDescriptor descriptor, OperationContext? reader, string how)
    {
        if (reader?.AcrossScopesFill is { } fill)
        {
            throw new InvalidOperationException(SendChecks.StreamUnderSharedFill.Format(descriptor.Name, how, fill.Descriptor.Name));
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
}
