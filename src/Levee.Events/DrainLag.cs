using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Levee.Events;

/// <summary>A drain's lag as its last read of the audit found it.</summary>
internal sealed class DrainLag(string drain)
{
    private static readonly ConcurrentDictionary<string, DrainLag> Lags = new(StringComparer.Ordinal);
    private static int _gauges;

    public string Drain { get; } = drain;

    public double Seconds { get; set; }

    public bool Held { get; set; }

    /// <summary>
    /// A drain's lag, read by two gauges for as long as the process runs: <c>levee.events.lag</c>, the age in seconds of its
    /// next undelivered committed event, and <c>levee.events.held</c>, 1 while what it could deliver next is held back by a
    /// transaction still running, 0 otherwise: only ever 1 on an installation not yet upgraded to read by passes (0.11.0).
    /// </summary>
    public static DrainLag Of(string drain, ILogger log)
    {
        var lag = Lags.GetOrAdd(drain, d => new DrainLag(d));
        if (Interlocked.Exchange(ref _gauges, 1) == 0)
        {
            try
            {
                Telemetry.Meter.CreateObservableGauge("levee.events.lag", () => Lags.Values.Select(l =>
                    new Measurement<double>(l.Seconds, new KeyValuePair<string, object?>("levee.drain", l.Drain))), "s",
                    "How old each drain's next undelivered committed event is: 0 when it's caught up.");
                Telemetry.Meter.CreateObservableGauge("levee.events.held", () => Lags.Values.Select(l =>
                    new Measurement<int>(l.Held ? 1 : 0, new KeyValuePair<string, object?>("levee.drain", l.Drain))), "{drain}",
                    "1 while a drain's next committed event is held back by a transaction still running, 0 otherwise: only before 0.11.0's upgrade.");
            }
            catch (Exception e)
            {
                Telemetry.LogListenerFailed(log, e, "levee.events.lag");
            }
        }
        return lag;
    }
}
