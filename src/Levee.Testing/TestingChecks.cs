
namespace Levee.Testing;

/// <summary>
/// What <see cref="LeveePostgres.StartAsync"/> refuses in its options, before the app's role connects; and what a faked
/// vendor's wire refuses a test, a credential never in its message.
/// </summary>
internal static class TestingChecks
{
    private const string Area = "Testing";

    internal static readonly RunTimeCheck RefusalInternal = new(Area,
        "LeveeRefusals.Of(LeveeErrors.Internal) would make a bug's answer without its trace. Fix: LeveeRefusals.Internal(), or "
        + "LeveeRefusals.Internal(\"<yourTrace>\") where the test reads the trace back.");

    internal static readonly RunTimeCheck RefusalUnknown = new(Area,
        "LeveeRefusals.Of(\"{0}\") names no code of Levee's an operation fails with, so it has no kind Levee answers it as. Fix: a code of "
        + "LeveeErrors (LeveeErrors.ProviderUnavailable); the app's own codes are its own to make, Error.Forbidden(\"{0}\", \"<your message>\").");

    internal static readonly RunTimeCheck JobsWithoutTables = new(Area,
        "Jobs is set, but Oxbow's tables aren't there after Migrate. Fix: leave JobsSchema on, or install them in the app's migrations "
        + "(OxbowSchema.GetMigrations, then what dotnet levee db jobs-guard prints).");

    internal static readonly RunTimeCheck JobsWithoutGuard = new(Area,
        "Jobs is set, but Oxbow's tables aren't held to who enqueues after Migrate. Fix: in the migration that installs them, after "
        + "OxbowSchema.GetMigrations, what dotnet levee db jobs-guard prints.");

    internal static readonly RunTimeCheck JobsBehind = new(Area, OxbowSql.Behind + " " + OxbowSql.BehindFix);

    internal static readonly RunTimeCheck SharedNamedDatabase = new(Area,
        "Shared gives each start a database of its own, named by Levee.Testing, and Database names it \"{0}\". Fix: where the app's "
        + "owner SQL needs that name, leave Shared off, for a container of the fixture's own; otherwise leave Database unset and name "
        + "the database as current_database(): do $$ begin execute format('grant connect on database %I to {1}', current_database()); end $$.");

    internal static readonly RunTimeCheck DrainRoleTaken = new(Area,
        "The drains' role would be {0}, which LeveePostgresOptions.{1} names too, and a drain reads every scope's audit, which no other "
        + "connection of the app's may. Fix: a role of its own for the drains, LeveePostgresOptions.DrainRole = \"<yourDrainRole>\".");

    internal static readonly RunTimeCheck PostgresTooOld = new(Area,
        "{0} runs Postgres {1}, and Levee's schema needs 16 or later. Fix: name an image on Postgres 16 or later (postgres:17-alpine; with pgvector, "
        + "pgvector/pgvector:pg17) where the fixture's comes from: its LeveePostgresOptions.Image where it sets one, else the app's <LeveeDevPostgresImage>, "
        + "which dotnet levee dev runs too.");

    internal static readonly RunTimeCheck WireUnanswered = new(Area,
        "{0}'s wire was sent {1} with no answer left for it: a test answers each send it means, and a retry is a send. "
        + "Fix: queue its answer before the call (wire.Answers(...), Unreachable(), TimesOut()), one per attempt, or the last answer for every attempt after it "
        + "(.EveryTime()); or, if the test didn't mean it, find what sent it.");

    internal static readonly RunTimeCheck WireEveryTimeOfNothing = new(Area,
        "{0}'s wire was told to give its last answer every time, and has none queued. Fix: queue the answer first, wire.Answers(...).EveryTime().");

    internal static readonly RunTimeCheck WireAfterEveryTime = new(Area,
        "{0}'s wire gives its last answer every time (EveryTime()), so an answer queued after it would come before that answer's repeats, not after. "
        + "Fix: queue every other answer first, and EveryTime() on the last.");

    internal static readonly RunTimeCheck InboundUncomposed = new(Area,
        "The inbound source {0} was driven by a test in a Host that doesn't compose Levee's inbound module, so nothing would poll or hold it. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it in the test's database with Modules = LeveeComposition.Modules on LeveePostgresOptions.");

    internal static readonly RunTimeCheck SocketHoldUnstarted = new(Area,
        "{0} was held through a fake vendor socket before the Host it's registered in started, so there's no Host to hold it in. "
        + "Fix: start the Host first (a WebApplicationFactory's Services or CreateClient()), then <yourSocket>.HoldAsync(\"{0}\", <yourConnection>, ct).");

    internal static readonly RunTimeCheck SocketHoldUnknown = new(Area,
        "No inbound source {0} holds a socket in this Host; those that do: {1}. Fix: name one registered with o.HeldBy<YourSocketPort>(<YourTerm>, \"<your-socket-queue>\"), "
        + "<yourSocket>.HoldAsync(\"<your-source>\", <yourConnection>, ct).");

    internal static readonly RunTimeCheck WirePollUnstarted = new(Area,
        "{1} was polled through {0}'s wire before the Host it's faked in started, so there's no Host to poll in. "
        + "Fix: start the Host first (a WebApplicationFactory's Services or CreateClient()), then <yourWire>.PollAsync(\"{1}\", <yourConnection>, ct).");

    internal static readonly RunTimeCheck WirePollUnknown = new(Area,
        "No source named {0} is polled in this Host; those that are: {1}. "
        + "Fix: name the source as its AddLeveeInbound<TSource, TRecord>(\"<your-source>\", ...) does, one with o.PolledBy<TPoll>(every) or o.PollFrom<TRoot>(...).");

    internal static readonly RunTimeCheck WireUnregistered = new(Area,
        "No typed provider client names '{0}', whose wire is faked; {1}. "
        + "Fix: fake the wire of the provider its [Provider(\"name\")] names, composed as the app composes it.");

    internal static readonly RunTimeCheck WireAmbiguous = new(Area,
        "'{0}', whose wire is faked, is the provider of {1}: a fake of one would leave the other sending to the vendor itself. "
        + "Fix: give each typed client a provider name of its own, [Provider(\"name\")], the name its calls are logged under.");

    internal static readonly RunTimeCheck WireTwice = new(Area,
        "{0}'s wire is faked twice. Fix: fake it once, and queue every answer on the VendorWire AddLeveeVendorWire returned.");

    internal static readonly RunTimeCheck WireCredentialRead = new(Area,
        "{0} isn't what {1}'s request set: it's what authenticated it (a handler of the provider's, or its credential), which is never read, so no assertion prints it. "
        + "Fix: compare it, Assert.True(sent.Carries({2})).");

    internal static readonly RunTimeCheck WireEndpointUnresolved = new(Area,
        "{0}'s wire is faked, and it sends to tenants' endpoints, whose every host is resolved as it connects: the test hasn't said what {1} "
        + "resolves to. Fix: services.AddLeveeEndpointResolver().Resolves(\"{1}\", \"<your-public-address>\"), beside the faked wire.");

    internal static readonly RunTimeCheck ResolverUnanswered = new(Area,
        "{0} was resolved for a tenant's endpoint, and the test's resolver has no answer for it. "
        + "Fix: resolver.Resolves(\"{0}\", \"<your-address>\"), an address the endpoint's host would answer.");

    internal static readonly RunTimeCheck ClockBackward = new(Area,
        "RunningClock.{0} would move the clock back {1}, and a clock the Host reads only moves ahead: a due time or a stamp it already "
        + "took would come after what it caused. Fix: move it ahead, clock.Advance(<yourWait>), a TimeSpan of zero or more, or "
        + "clock.AdvanceTo(<yourTime>), a time after clock.GetUtcNow().");

    internal static readonly RunTimeCheck ClockPastRange = new(Area,
        "RunningClock.{0} would move the clock {1} ahead, past what its timestamps hold. Fix: move it ahead as far as the test's waits "
        + "need, clock.Advance(<yourWait>).");

    internal static readonly RunTimeCheck ClockMovedInCallback = new(Area,
        "RunningClock.{0} was called from a timer's callback, and callbacks run one at a time, in due order: one that moves the clock "
        + "would fire the timers it passes inside itself, its own among them. Fix: move the clock from the test, once the callback has "
        + "returned (await what it completes, then clock.Advance(<yourWait>)).");
}
