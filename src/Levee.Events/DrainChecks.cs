namespace Levee.Events;

/// <summary>What a drain's registration and its runs are refused with, each with its fix.</summary>
internal static class DrainChecks
{
    private const string Area = "Product events";

    public static readonly StartupCheck FilterIgnored = new(Area,
        "The drain {0} takes On<{1}>(), but {2} is no product event: it's [ProductEvent(Ignore = true)], or an internal read that isn't marked "
        + "[ProductEvent]. Fix: take it out of the drain's filter, or mark {1} [ProductEvent] without Ignore.");

    public static readonly StartupCheck FilterNamesNoEvent = new(Area,
        "The drain {0} takes On<{1}>(), which is neither an operation in the catalog nor a [ProductEvent] record, so it's never an event. "
        + "Fix: name an operation's type or a declared event's ([ProductEvent] public sealed record {1}(...) in Contracts).");

    public static readonly StartupCheck NoConnection = new(Area,
        "The drain {0} has no connection to the database, so it can't read the audit. Fix: set o.DataSource = sp => "
        + "LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, \"drain\"), the drain role's (Postgres:Logins:drain), a role of its "
        + "own granted LeveeSchema.DrainGrants(role) (dotnet levee db drain <role>).");

    public static readonly StartupCheck TwoConnections = new(Area,
        "The drain {0} is given both o.ConnectionString and o.DataSource, so which it reads the audit on is unclear. Fix: keep "
        + "o.DataSource (LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, \"drain\")) and remove o.ConnectionString.");

    public static readonly StartupCheck IntervalUnderASecond = new(Area,
        "The drain {0} runs every {1}, and Oxbow schedules at most once a second. Fix: set o.Interval to a second or more.");

    public static readonly StartupCheck BatchUnderOne = new(Area,
        "The drain {0} reads batches of {1}, so a read past its cursor finds nothing however much is waiting, and the drain takes that for caught up. "
        + "Fix: set o.BatchSize to 1 or more (500 unless set).");

    public static readonly StartupCheck NameTaken = new(Area,
        "A drain named {0} is registered already: each drain's cursor is its name's. Fix: name each drain apart.");

    public static readonly RunTimeCheck NotRegisteredHere = new(Area,
        "No drain named {0} is registered here: a job for it was enqueued by a process that registers it. Fix: declare every drain in the "
        + "composition every process shares (o.Events(e => e.Drain(...)) in AddLeveeOperations).");

    public static readonly RunTimeCheck Unplaceable = new(Area,
        "The drain {0} filters by type, and {1} is neither an operation in the catalog nor an event the app declares (renamed or removed), so "
        + "its filter can't place it: recorded in levee_event_rejected and counted, never left out unseen. Fix: keep the operation's name, or "
        + "the event's [ProductEvent(\"...\")] name, while its records may still be drained; once it's back, run what {2} prints as the "
        + "database's owner, and the drain's next run delivers it.");

    public static readonly RunTimeCheck ReplayNotGranted = new(Area,
        "The drain {0}'s role may not run levee_event_replay_take and levee_event_replay_settle, so what the owner asks of its rejected events "
        + "again waits, and the rest is drained as before. Fix: as the database's owner, run what dotnet levee db drain <your-drain-role> prints "
        + "(LeveeSchema.DrainGrants), after the schema's upgrade.");

    public static readonly RunTimeCheck NoCursor = new(Area,
        "The drain {0} has no cursor row in levee_event_cursor, though its run placed one: something removed it. Fix: leave the drains' cursors "
        + "to their runs; to rewind one, update its row as the owner, never delete it.");

    /// <summary>Why a drain's filter names something that's never an event, each with its fix; empty when everything it names is one.</summary>
    public static IEnumerable<string> FilterProblems(string drain, DrainFilter filter, OperationCatalog catalog)
    {
        foreach (var type in filter.Types)
        {
            if (catalog.Find(type) is { } operation)
            {
                if (EventFacts.EventOf(operation) is null)
                {
                    yield return DrainChecks.FilterIgnored.Format(drain, type.Name, operation.Name);
                }
            }
            else if (!EventFacts.Declared(type))
            {
                yield return DrainChecks.FilterNamesNoEvent.Format(drain, type.Name);
            }
        }
    }
}
