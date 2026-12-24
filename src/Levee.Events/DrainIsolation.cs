namespace Levee.Events;

/// <summary>What a rejection is counted by on <c>levee.events.rejected</c> (<c>levee.rejected_by</c>): a few values, never the reason.</summary>
internal static class RejectedBy
{
    /// <summary>The drain said it will never take it (<see cref="ProductEventsRejectedException"/>).</summary>
    public const string Drain = "drain";

    /// <summary>The drain failed on it alone with a refusal: sending it again can't help.</summary>
    public const string Refused = "refused";

    /// <summary>It failed alone at the drain's cap on attempts, while the batch's other events were taken.</summary>
    public const string Attempts = "attempts";

    /// <summary>A type-filtered drain can't place it.</summary>
    public const string Unplaceable = "unplaceable";
}

/// <summary>
/// A failed delivery, read for whether sending it again can help, and the batch sent an event at a time to find the event its
/// drain fails on: what's taken alone goes, what's refused alone is rejected, and what fails alone otherwise is told back.
/// </summary>
internal static class DrainIsolation
{
    /// <summary>
    /// The refusal <paramref name="failure"/> carries, on it or what it wraps: an operation's error that sending it again can't
    /// help (not <see cref="Error.Transient"/>); null for anything else, which is transient. An effect that may have acted is no
    /// refusal: it's an operator's to settle, and sent alone it would go under a key its receiver hasn't seen.
    /// </summary>
    public static Error? Refusal(Exception failure) => failure switch
    {
        OperationFailedException { Error: { Transient: false, Code: not LeveeErrors.EffectMayHaveActed } error } => error,
        OperationFailedException => null,
        AggregateException { InnerExceptions.Count: > 0 } all => all.InnerExceptions.Select(Refusal).ToList() is var each && each.All(r => r is not null) ? each[0] : null,
        { InnerException: { } inner } => Refusal(inner),
        _ => null,
    };

    /// <summary>Whether <paramref name="failure"/>, or anything it wraps, says an effect may have acted: never sent another way than it was.</summary>
    public static bool Ambiguous(Exception failure) => failure switch
    {
        OperationFailedException { Error.Code: LeveeErrors.EffectMayHaveActed } => true,
        AggregateException all => all.InnerExceptions.Any(Ambiguous),
        { InnerException: { } inner } => Ambiguous(inner),
        _ => false,
    };

    /// <summary>A failure as a rejection's reason and a count's record keep it: its code, or its type, and its message, bounded.</summary>
    public static string Told(Exception failure)
    {
        var told = Refusal(failure) is { } refused ? $"{refused.Code}: {refused.Message}"
            : failure is OperationFailedException failed ? $"{failed.Error.Code}: {failed.Error.Message}"
            : $"{failure.GetType().Name}: {failure.Message}";
        return told.Length <= 1000 ? told : told[..1000];
    }

    /// <summary>How many of the batch were taken alone, and each that failed alone with what it failed with.</summary>
    public sealed record Alone(int Taken, IReadOnlyList<(ProductEvent Event, Exception Failure)> Failing);

    /// <summary>
    /// <paramref name="events"/> sent one at a time, in order, each a batch of its own (<see cref="EventBatch.Alone"/>), the
    /// refused rejected through <paramref name="reject"/> (the event, why, <see cref="RejectedBy"/>). The run's cancellation is thrown.
    /// </summary>
    public static async Task<Alone> SendAloneAsync(IEventDrain sink, string drain, ProductEventSource source, IReadOnlyList<ProductEvent> events,
        Func<ProductEvent, string, string, Task> reject, CancellationToken ct)
    {
        var taken = 0;
        var failing = new List<(ProductEvent, Exception)>();
        foreach (var each in events)
        {
            Exception failure;
            try
            {
                await sink.DeliverAsync(new EventBatch(drain, source, [each]) { Alone = true }, ct);
                taken++;
                continue;
            }
            catch (ProductEventsRejectedException rejected) when (rejected.EventIds.Contains(each.EventId))
            {
                await reject(each, rejected.Message, RejectedBy.Drain);
                continue;
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                failure = e;
            }
            if (Refusal(failure) is not null)
            {
                await reject(each, Told(failure), RejectedBy.Refused);
            }
            else
            {
                failing.Add((each, failure));
            }
        }
        return new(taken, failing);
    }
}
