using Microsoft.Extensions.DependencyInjection;

namespace Levee.Testing;

/// <summary>
/// Every observed product event the Host built (<c>usage</c>, <c>provider.attempt</c>, an operation's, a stream's), as Levee
/// built it, whatever the app's drains take: what a test asserts attribution on without widening the app's own drain. One per
/// Host, shared by every test on it, so a test reads its own tenant's (<see cref="ProductEvent.Scope"/>).
/// </summary>
public sealed class ObservedEventCapture
{
    private readonly Tap _tap = new();

    internal ObservedEventCapture()
    {
    }

    internal IObservedTap Hook => _tap;

    /// <summary>Every event captured, oldest first.</summary>
    public IReadOnlyList<ProductEvent> Events => _tap.Snapshot();

    /// <summary>Those of <paramref name="kind"/> (<c>usage</c>, <c>provider.attempt</c>, <c>operation</c>, ...), oldest first.</summary>
    public IReadOnlyList<ProductEvent> OfKind(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        return [.. _tap.Snapshot().Where(e => e.Kind == kind)];
    }

    /// <summary>
    /// The first event of <paramref name="kind"/> that <paramref name="match"/> takes, captured already or once it is: an
    /// observed event is published as its call ends, which a test's own await may not have waited for.
    /// </summary>
    public Task<ProductEvent> WaitForAsync(string kind, Func<ProductEvent, bool> match, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(match);
        return _tap.WaitAsync(e => e.Kind == kind && match(e), ct);
    }

    private sealed class Tap : IObservedTap
    {
        private readonly Lock _lock = new();
        private readonly List<ProductEvent> _events = [];
        private readonly List<(Func<ProductEvent, bool> Match, TaskCompletionSource<ProductEvent> Found)> _waiting = [];

        public void Publish(ProductEvent observed)
        {
            List<(TaskCompletionSource<ProductEvent> Found, Exception? Thrown)> answered = [];
            lock (_lock)
            {
                _events.Add(observed);
                for (var i = _waiting.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (!_waiting[i].Match(observed))
                        {
                            continue;
                        }
                        answered.Add((_waiting[i].Found, null));
                    }
                    catch (Exception e)
                    {
                        // The test's predicate fails its own wait, as it would scanning what's captured; the call that published goes on.
                        answered.Add((_waiting[i].Found, e));
                    }
                    _waiting.RemoveAt(i);
                }
            }
            foreach (var (found, thrown) in answered)
            {
                if (thrown is null)
                {
                    found.TrySetResult(observed);
                }
                else
                {
                    found.TrySetException(thrown);
                }
            }
        }

        public ProductEvent[] Snapshot()
        {
            lock (_lock)
            {
                return [.. _events];
            }
        }

        public async Task<ProductEvent> WaitAsync(Func<ProductEvent, bool> match, CancellationToken ct)
        {
            var waiter = (match, new TaskCompletionSource<ProductEvent>(TaskCreationOptions.RunContinuationsAsynchronously));
            // Scanned and registered under one lock, so an event published meanwhile is either seen here or completes the wait.
            lock (_lock)
            {
                if (_events.FirstOrDefault(match) is { } already)
                {
                    return already;
                }
                _waiting.Add(waiter);
            }
            try
            {
                return await waiter.Item2.Task.WaitAsync(ct);
            }
            finally
            {
                lock (_lock)
                {
                    _waiting.Remove(waiter);
                }
            }
        }
    }
}

public static class ObservedEventCaptureServiceCollectionExtensions
{
    /// <summary>
    /// Captures every observed product event of the Host <paramref name="services"/> composes, and returns the capture to
    /// assert; it holds nothing up and changes nothing a drain receives.
    /// </summary>
    public static ObservedEventCapture AddLeveeObservedEvents(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(d => d.ServiceType == typeof(ObservedEventCapture))?.ImplementationInstance is ObservedEventCapture added)
        {
            return added;
        }
        var capture = new ObservedEventCapture();
        services.AddSingleton(capture);
        services.AddSingleton(capture.Hook);
        return capture;
    }
}
