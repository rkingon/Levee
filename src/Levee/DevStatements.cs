using System.Collections.Concurrent;
using System.Diagnostics;

namespace Levee;

/// <summary>
/// Each statement a captured call runs, the app's through EF and Levee's own on Npgsql alike, read from Npgsql's own spans:
/// Npgsql traces every command it sends (its source <c>Npgsql</c>, the text as <c>db.query.text</c>, rows as
/// <c>db.npgsql.rows</c>), so nothing of EF's or of the unit of work's is wrapped. Listened to only while a dev sink lives.
/// The role each ran as is the login its connection signed in as, known only for a data source Levee built in Development
/// (<see cref="Named"/>), by the name Npgsql tags the span with (<c>db.npgsql.data_source</c>): Levee sets no role at run
/// time, so that login is the role a statement runs as unless the statement itself sets another.
/// </summary>
/// <remarks>
/// A span is asked for (<see cref="ActivitySamplingResult.AllData"/>, never recorded) only while a captured call runs where
/// the command starts. That span is shared: any other listener of <c>Npgsql</c> is told it started and stopped and can read
/// its tags, the command's raw text included, and one that asks for recording can export it. Levee's request alone never
/// records it. While a sink lives, Npgsql sees a listener and builds a batch's text before asking. Dev only, in a Host
/// <c>dotnet levee dev</c> runs. A statement is bound to its call as its span starts, not as it stops: a reader disposed
/// elsewhere (another call's code, after its call ended) stops it there.
/// </remarks>
internal static class DevStatements
{
    internal const string Source = "Npgsql";

    private const string Bound = "levee.dev.call";

    /// <summary>About the most data sources' names kept (not held exactly under concurrent builds): a process builds a few, two a login.</summary>
    private const int MostSources = 1024;

    private static readonly ConcurrentDictionary<string, string?> Logins = new(StringComparer.Ordinal);

    private static readonly Lock Gate = new();
    private static ActivityListener? _listener;

    public static void Listen()
    {
        lock (Gate)
        {
            if (_listener is not null)
            {
                return;
            }
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == Source,
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) =>
                    DevCapture.Current is null ? ActivitySamplingResult.None : ActivitySamplingResult.AllData,
                SampleUsingParentId = static (ref ActivityCreationOptions<string> _) =>
                    DevCapture.Current is null ? ActivitySamplingResult.None : ActivitySamplingResult.AllData,
                ActivityStarted = Started,
                ActivityStopped = Ran,
            };
            ActivitySource.AddActivityListener(_listener);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _listener?.Dispose();
            _listener = null;
        }
    }

    internal static void Started(Activity span)
    {
        if (span.Source.Name == Source && DevCapture.Current is { } call)
        {
            span.SetCustomProperty(Bound, call);
        }
    }

    internal static void Ran(Activity span)
    {
        // A physical connection's opening is no statement: only a command carries its text.
        if (span.Source.Name != Source || span.GetCustomProperty(Bound) is not DevCapture call || span.GetTagItem("db.query.text") is not string text)
        {
            return;
        }
        try
        {
            var rows = span.GetTagItem("db.npgsql.rows") switch
            {
                int n and >= 0 => n,
                long n and >= 0 and <= int.MaxValue => (int)n,
                _ => (int?)null,
            };
            call.Sql(DevSqlText.Strip(text), span.Duration.TotalMilliseconds, rows, RoleOf(span.GetTagItem("db.npgsql.data_source") as string));
        }
        catch (Exception)
        {
            // A statement that can't be read is left out: the command it traced has already run.
        }
    }

    /// <summary>
    /// A data source Levee built: the name Npgsql tags its commands' spans with, and the login its connections sign in as.
    /// Two of one name signing in as different logins (an app naming both alike) name neither.
    /// </summary>
    internal static void Named(string name, string? login)
    {
        if (Logins.Count < MostSources || Logins.ContainsKey(name))
        {
            Logins.AddOrUpdate(name, login, (_, known) => known == login ? known : null);
        }
    }

    /// <summary>
    /// The login a data source of this name signs in as; null for a name no data source Levee built has, or one that says two.
    /// Npgsql tags a span with the name alone, so one the app built under a name Levee's has is said as that one's login.
    /// </summary>
    internal static string? RoleOf(string? source) => source is not null && Logins.TryGetValue(source, out var login) ? login : null;
}
