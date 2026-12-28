namespace Levee.Events;

/// <summary>What a drain's registration and its runs are refused with, each with its fix.</summary>
internal static class DrainChecks
{
    private const string Area = "Product events";

    public static readonly RunTimeCheck AdminUninstalled = new(Area,
        "{0} administers the drains, and the installed events module is from before 0.18.0, which has no staff functions. Fix: as the owner, run "
        + "LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs, then the grants, before the Hosts start.");

    public static readonly StartupCheck FilterIgnored = new(Area,
        "The drain {0} takes On<{1}>(), but {2} is no product event: it's [ProductEvent(Ignore = true)], or an internal read that isn't marked "
        + "[ProductEvent]. Fix: take it out of the drain's filter, or mark {1} [ProductEvent] without Ignore.");

    public static readonly StartupCheck FilterNamesNoEvent = new(Area,
        "The drain {0} takes On<{1}>(), which is neither an operation in the catalog nor a [ProductEvent] record, so it's never an event. "
        + "Fix: name an operation's type or a declared event's ([ProductEvent] public sealed record {1}(...) in Contracts).");

    public static readonly StartupCheck NoConnection = new(Area,
        "The drain {0} has no connection to the database, so it can't read the audit. Fix: name its login, d.Login = \"drain\" (Postgres:Logins:drain), "
        + "a role of its own the Tool grants as the drain's, " + Granted + "; " + Fixture + ".");

    private const string Fixture = "in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each "
        + "drain's role the app declares, as the Tool does (LeveePostgresOptions.DrainRole for a drain kept on a connection string), its login "
        + "(Postgres:Logins:drain) in the LeveePostgres.Settings the fixture copies into the Host";

    private const string Granted = "LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins";

    public static readonly StartupCheck Ungranted = new(Area,
        "The drain {0} connects as {1}, which lacks what the drains' grants give it ({2}), so it couldn't place its cursor or read every scope's audit. "
        + "Its role's name is the app's, so its grants are the owner's deploy step, after Levee's grants: no module's install makes them. "
        + "Fix: in the Tool, make the role with the app's, LeveeSchema.Roles(<yourAppRole>, <yourJobsRole>, \"{1}\"), and grant the drains the app declares, "
        + Granted + ", after LeveeSchema.Grants(<yourAppRole>) on every deploy, on the database the drain connects to, in schema {3} "
        + "(a drain kept on a connection string: LeveeSchema.DrainGrants(\"{1}\", \"{3}\"), which dotnet levee db drain {1} prints); "
        + "the role is one of its own, never the app's runtime role or the jobs role, which the drains' grants refuse; " + Fixture + ".");

    public static readonly StartupCheck Narrowed = new(Area,
        "The drain {0} connects as {1}, and a restrictive policy applies to it on the audit ({2}): it narrows every read of the drain's, so the drain "
        + "would pass events it can't see and never deliver them. Fix: as the owner, drop the policy, or name only the roles it's meant for, "
        + "alter policy <yourPolicy> on <yourTable> to <yourRoles>, never {1} nor PUBLIC.");

    public static readonly StartupCheck NotItsOwn = new(Area,
        "The drain {0} connects as {1}, {2}, and a drain reads every scope's audit, which no other connection of the app's may: the drains' "
        + "grants refuse that role. Fix: set the drain's login (Postgres:Logins:drain) to a role of its own, made with the app's roles and granted "
        + "after Levee's grants, " + Granted + "; " + Fixture + ".");

    public static readonly StartupCheck Uninstalled = new(Area,
        "The drain {0} reads Levee's schema {1}, where {2} isn't there, so it couldn't place its cursor or read the audit; no grant makes it. "
        + "Fix: point the drain at the schema Levee's modules are installed in (o.Schema on its DrainOptions, \"public\" unless set), or, as the "
        + "owner, run LeveeSchema.Modules(LeveeComposition.Modules) there after the app's migrations, then the drains' grants, " + Granted + ".");

    public static readonly StartupCheck SourceUnmade = new(Area,
        "The drain {0}'s data source can't be made, so it couldn't place its cursor or read the audit: {1} "
        + "Fix: set the drain's login (Postgres:Logins:drain, read by LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, \"drain\")) as that says; "
        + Fixture + ".");

    public static readonly StartupCheck Unreached = new(Area,
        "The drain {0} couldn't connect to the database as its role: {1} Fix: set the drain's login (Postgres:Logins:drain) to the drains' role, "
        + "made by the owner's deploy with the app's roles; " + Fixture + ".");

    public static readonly StartupCheck TwoConnections = new(Area,
        "The drain {0} is given more than one of d.Login, d.ConnectionString and d.DataSource, so which it reads the audit on is unclear. Fix: keep "
        + "d.Login = \"drain\" and remove the others.");

    public static readonly StartupCheck IntervalUnderASecond = new(Area,
        "The drain {0} runs every {1}, and Oxbow schedules at most once a second. Fix: set o.Interval to a second or more.");

    public static readonly StartupCheck AttemptsUnderOne = new(Area,
        "The drain {0} caps a batch's attempts at {1}, so no batch would ever be tried once before its events are sent alone and rejected. "
        + "Fix: set o.Attempts to 1 or more, or leave it null, a transient failure retried however long.");

    public static readonly StartupCheck BatchUnderOne = new(Area,
        "The drain {0} reads batches of {1}, so a read past its cursor finds nothing however much is waiting, and the drain takes that for caught up. "
        + "Fix: set o.BatchSize to 1 or more (500 unless set).");

    public static readonly StartupCheck WakePool = new(Area,
        "The drain {0} wakes on commit, and this process works its queue on a jobs data source that pools {1} connections: Oxbow's LISTEN "
        + "and the drains' wakes each hold one for as long as the Host runs, leaving too few to fetch, complete and enqueue jobs with. "
        + "Fix: let the jobs login pool {2} or more, Postgres:Logins:<YourJobsLogin>:MaxConnections at least {3} (one is kept beside), or "
        + "a Maximum Pool Size of {2} or more on the data source AddLeveeOxbow is handed.");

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
