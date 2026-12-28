using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Levee.Inbound;

internal sealed partial class InboundAcceptor
{
    // Per source, its filters running and the reads they sent, each until it actually ends: what a filter that blocks holds.
    private readonly ConcurrentDictionary<string, StrongBox<int>> _filtering = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a verified delivery is kept: false only when its source's filter declined it within its timeout, every read it
    /// sent answered and none still running. Run detached in a scope of its own, so a filter that blocks or ignores its token
    /// holds the answer no longer than the timeout; every other end keeps it, said by source, why and exception type alone.
    /// The request's own cancellation isn't one: it throws, as it does wherever the acceptor is cancelled.
    /// </summary>
    private async Task<bool> KeepsAsync(InboundSource source, string connection, Connected found, InboundEnvelope envelope, CancellationToken ct)
    {
        var units = _filtering.GetOrAdd(source.Name, static _ => new StrongBox<int>());
        if (!InboundFiltering.Take(units, source.Options.FiltersAtOnce))
        {
            ct.ThrowIfCancellationRequested();
            return Unfiltered(source, "saturated", null);
        }
        var timeout = source.Options.FilterTimeout;
        var began = Stopwatch.GetTimestamp();
        var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(timeout);
        var filtering = new InboundFiltering(source.Name, units, source.Options.FiltersAtOnce);
        (bool? Keeps, Exception? Threw, bool Unfinished, bool Failed) ended = default;
        var filter = AmbientOperation.Detached(async () =>
        {
            try
            {
                // First, around its scope's services as they're made and disposed: nothing of the filter's runs unrestricted.
                using (AmbientOperation.Filters(filtering))
                {
                    await using var services = OwnedScope.Of(scopes, log, $"{source.Name}'s filter");
                    // Its own copy, as a delivery's attempt takes: a Connect that hands every delivery one principal would share its holds.
                    var caller = found.Caller with { };
                    Dispatcher.BindToDelivery(caller, found.Binding);
                    using (AmbientOperation.Deliver(caller, $"{source.Type.Name}.KeepsAsync"))
                    {
                        var arrival = new InboundArrival(dispatcher, caller, filtering, connection, found.Binding, envelope, found.Root?.Name);
                        var keeps = await source.FilterAsync(services.ServiceProvider, envelope.Body, arrival, bounded.Token);
                        // As it returned, before its scope is disposed: running first, since a read that ends fails the filter before
                        // it stops running, so none is missed in between.
                        var unfinished = filtering.Sending;
                        ended = (keeps, null, unfinished, filtering.Failed);
                    }
                }
            }
            catch (Exception e)
            {
                ended = (null, e, false, false);
            }
            finally
            {
                Interlocked.Decrement(ref units.Value);
            }
        });
        try
        {
            await filter.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            return Unfiltered(source, "timed_out", null);
        }
        ct.ThrowIfCancellationRequested();
        // Its own clock, not the timers': a pool too busy to run them on time doesn't let an overdue decline through.
        var late = bounded.IsCancellationRequested || Stopwatch.GetElapsedTime(began) >= timeout;
        if (ended.Unfinished)
        {
            // Decided already: a read the filter left running is let go, and its unit with it, rather than run on to no one.
            bounded.Cancel();
        }
        else
        {
            bounded.Dispose();
        }
        // Each end that isn't a decision is said so, even under a true: a lookup that's down is seen, whatever the filter made of it.
        return ended switch
        {
            { Threw: { } threw } => Unfiltered(source, late ? "timed_out" : "threw", threw),
            _ when late => Unfiltered(source, "timed_out", null),
            { Keeps: null } => Unfiltered(source, "unreadable", null),
            { Unfinished: true } => Unfiltered(source, "unfinished", null),
            { Failed: true } => Unfiltered(source, "read_failed", null),
            { Keeps: var keeps } => keeps.Value,
        };
    }

    private bool Unfiltered(InboundSource source, string reason, Exception? threw)
    {
        LogUnfiltered(log, source.Name, reason, threw?.GetType().Name ?? "nothing");
        Telemetry.Unfiltered(source.Name, reason, log);
        return true;
    }

    // Never the exception itself, nor its message: either may carry what the delivery said, and the delivery isn't kept yet.
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s filter didn't decide ({Reason}, throwing {Exception}); its delivery is kept")]
    private static partial void LogUnfiltered(ILogger logger, string source, string reason, string exception);
}
