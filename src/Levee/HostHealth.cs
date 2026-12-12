namespace Levee;

/// <summary>
/// When the Host finished starting, as its lifetime said: what a readiness check's grace is counted from, however late its
/// first probe comes. Marked by each package that registers a check needing it; unmarked, no grace has passed.
/// </summary>
internal sealed class HostStarted
{
    private long _ticks = long.MinValue;

    public DateTimeOffset? At => Interlocked.Read(ref _ticks) is var ticks && ticks == long.MinValue ? null : new DateTimeOffset(ticks, TimeSpan.Zero);

    public void Mark(DateTimeOffset now) => Interlocked.CompareExchange(ref _ticks, now.UtcTicks, long.MinValue);

    /// <summary>Whether the Host has been started for <paramref name="grace"/> or longer at <paramref name="now"/>.</summary>
    public bool Past(TimeSpan grace, DateTimeOffset now) => At is { } at && now - at >= grace;
}

/// <summary>What every readiness check of Levee's is registered with, among the app's own.</summary>
internal static class LeveeHealthChecks
{
    /// <summary>Beyond it a check is answered Unhealthy, ASP.NET's own timeout: a probe never waits on a database that doesn't answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <paramref name="name"/>, or it with a number after it where a check of that name (the app's, another of Levee's) is
    /// registered: ASP.NET refuses two of one name, whatever their case.
    /// </summary>
    public static string Unique(IEnumerable<string> registered, string name)
    {
        var taken = new HashSet<string>(registered, StringComparer.OrdinalIgnoreCase);
        var unique = name;
        for (var n = 2; taken.Contains(unique); n++)
        {
            unique = $"{name} ({n})";
        }
        return unique;
    }
}
