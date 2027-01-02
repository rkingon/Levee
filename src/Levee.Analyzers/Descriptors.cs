using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

/// <summary>
/// Every message says what's wrong, then "Fix:" and the conventional shape, because the build output is the one place
/// every agent in every repo reads. <c>dotnet levee explain</c> has the long form.
/// </summary>
internal static class Descriptors
{
    private const string Category = "Levee";

    // The build's own version's docs, so a help link opens the rule as the build that raised it has it.
    private static readonly string Docs = typeof(Descriptors).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "LeveeDocs").Value;

    private static DiagnosticDescriptor Rule(string id, string title, string message, params string[] tags) =>
        new(id, title, $"{message} (dotnet levee explain {id})", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
            helpLinkUri: $"{Docs}rules/{id.ToLowerInvariant()}/", customTags: tags);

    /// <summary>A web's client registration, as a Fix writes it: a shared Web project has no catalog of its own to give.</summary>
    public static string WebClientRegistration(Compilation compilation) =>
        compilation.Options.OutputKind == OutputKind.DynamicallyLinkedLibrary
            ? "services.AddLeveeClient(catalog, http => http.BaseAddress = <YourPlatformUri>) in a method taking OperationCatalog catalog, each web passing its LeveeWebCatalog.Catalog"
            : "using Levee.Generated; then services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = <YourPlatformUri>)";

    public static readonly DiagnosticDescriptor NoRole = Rule(
        "LEVEE001", "Every Levee project declares its role",
        "This project uses Levee but {1} Fix: set <LeveeRole> in the project file to the layer it is, one of: {0}",
        WellKnownDiagnosticTags.CompilationEnd);

    /// <summary>The one Test role a project declared before tests were split by what they need: Levee.targets says the same before it compiles.</summary>
    public static readonly DiagnosticDescriptor TestRoleSplit = Rule(
        "LEVEE001", "Every Levee project declares its role",
        "This project's role is Test, which is split by what a test needs, each a project of its own. Fix: set <LeveeRole> to UnitTest for pure code run before every commit (no container, database, Host or browser), PipelineTest for operations sent through the Dispatcher on Postgres as the app's role, or BrowserTest for the app's pages in a browser",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor RoleReference = Rule(
        "LEVEE002", "A role references only what it may",
        "A {0} project may not reference {1} ({2}); it may reference only {3}. Fix: move the shared type inward (Kernel for ids and values, Contracts for what clients see); what the application needs from outside is a port in Application an Adapter implements; a Client or a Web sends its operations through the LeveeClient",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor TestingReference = Rule(
        "LEVEE002", "A role references only what it may",
        "A {0} project may not reference Levee.Testing, which runs code as an operation's handler would without the pipeline that holds one: it's a test's. Fix: remove the reference; a pipeline or browser test project (<LeveeRole>PipelineTest</LeveeRole>, <LeveeRole>BrowserTest</LeveeRole>) or what several share (TestSupport) takes it",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ProviderReference = Rule(
        "LEVEE002", "A role references only what it may",
        "A {0} project may not reference Levee.Http, the provider client: a vendor is reached by an adapter, behind a port, never by the core, a client or a web. Fix: remove the reference; declare a port in Application named for what the application needs from the vendor, implemented in an Adapter project over a typed provider client (an Infrastructure project when several adapters share the vendor); a Client or a Web sends the operation whose handler takes the port",
        WellKnownDiagnosticTags.CompilationEnd);

    /// <summary>Levee.AspNetCore and Levee.Mcp serve the catalog through an in-process Dispatcher: what references them is a Host.</summary>
    public static readonly DiagnosticDescriptor WebHosts = Rule(
        "LEVEE002", "A role references only what it may",
        "A Web project may not reference {0}, which projects the catalog through an in-process Dispatcher: a process that serves the operations holds the platform, so it's a Host, not a web. Fix: remove the reference; a web reaches the platform through Levee.Client ({1}); a process that serves /ops or MCP is a Host",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor WebData = Rule(
        "LEVEE008", "The core and a web reference only the packages they may",
        "A Web project may not reference {0}, which reaches the database or the queue: a web does no I/O of its own, and reaches the platform only through Levee.Client. Fix: remove the reference; send the operation that reads or writes it through the LeveeClient ({1}, a DelegatingHandler added to what that returns forwarding the browser's credentials), its handler reaching the data through the unit of work, the queue through IJobs",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor WebPackage = Rule(
        "LEVEE008", "The core and a web reference only the packages they may",
        "A Web project may not reference {0}: a web is ASP.NET Core, Microsoft.Extensions, OpenTelemetry and Levee.Client, and reaches the platform only through Levee.Client. Fix: a vendor capability a page needs is a port in Application an Adapter implements, and the web sends the operation whose handler takes it through the LeveeClient; a pure library (no I/O: Markdig, Humanizer) goes in <LeveeAllowedReferences>; a browser script (Stripe.js) is the page's, outside this rule",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ToolUses = Rule(
        "LEVEE002", "A role references only what it may",
        "{0} is {1}'s, a {2} project, which a Tool may not use: a Tool drives the application in-process, as the database's owner when it must, so it neither serves the app's public API nor calls the app over the wire. Fix: call only the Composition's registration on IServiceCollection (services.<YourRegistration>()), never its mapping (app.<YourMapping>()) or a Projection's, even where the Composition maps one; a process serving routes is a Host, one calling the app over the wire a Client");

    public static readonly DiagnosticDescriptor WallClock = Rule(
        "LEVEE003", "Time comes from TimeProvider",
        "{0} reads the wall clock. Fix: an operation's handler uses OperationContext.Now (the operation's one time) and OperationContext.NewId() for a new id; a subscription's handler reads time through the operations it sends; an adapter or a process takes a TimeProvider (or NodaTime's IClock) by constructor. Only Composition, a Host, a Tool or a Web uses TimeProvider.System");

    /// <summary>A web composes its process, so its clock is TimeProvider's; what it needs a time for is an id it renders.</summary>
    public static readonly DiagnosticDescriptor WebWallClock = Rule(
        "LEVEE003", "Time comes from TimeProvider",
        "{0} reads the wall clock in a web. Fix: a web's time is TimeProvider's: a new id is Guid.CreateVersion7(TimeProvider.System.GetUtcNow()), or Guid.CreateVersion7(<yourTimeProvider>.GetUtcNow()) with a TimeProvider taken by constructor for a test to fix; a form's id is rendered with the form (a hidden input) and kept across a 422, so a resubmit conflicts, never writes twice; what the platform records is timed by its handler's OperationContext.Now");

    public static readonly DiagnosticDescriptor HandlerClock = Rule(
        "LEVEE003", "Time comes from TimeProvider",
        "{0} is a handler holding a {1}, a clock of its own: whatever it wraps, in production it's the wall clock, not the operation's one time (a port that answers a time without being handed one is the wall clock too, whatever it wraps). Fix: take nothing for time, nor a port that tells it: use OperationContext.Now (and OperationContext.NewId() for a new id); a subscription's handler reads time through the operations it sends. A TimeProvider (or NodaTime's IClock) by constructor is an adapter's or a process's, never a handler's");

    public static readonly DiagnosticDescriptor HelperClock = Rule(
        "LEVEE003", "Time comes from TimeProvider",
        "{0} holds a {1} in Application, where only a process keeps a clock: every handler that takes {0} reads the wall clock through it, not its operation's one time. Fix: hand it the time, context.Now from the handler as an argument (a static helper: {0}.<YourMethod>(context.Now)); a process takes its own TimeProvider, an adapter's clock is the adapter's");

    public static readonly DiagnosticDescriptor Transaction = Rule(
        "LEVEE004", "Only the dispatcher saves and commits",
        "{0} saves or controls a transaction, but the dispatcher commits each operation once. Fix: change tracked state and return; take IFlush if a later query in the same operation must see pending writes; return an error, and the dispatcher rolls back");

    public static readonly DiagnosticDescriptor ScopeSetting = Rule(
        "LEVEE004", "Only the dispatcher saves and commits",
        "This SQL sets what row-level security trusts (levee.scope, levee.platform, levee.parent, the holder: levee.holder, levee.holders, and the caller a job names: levee.subject, levee.system, levee.caller_scope, levee.caller_holder), pins or holds a parent, claims across a parent's partitions, or writes the audit, an idempotency key, a job's end (levee_job_end_*, levee.job_end), a vendor's delivery (levee_inbound_*, levee.inbound), a billed send's record, a usage report, a once marker or an OAuth grant's ledger (levee_billed_send_*, levee_usage_record, levee_once_*, levee_oauth_*), a membership or an invitation, a partition's or a parent's (levee_membership_*, levee_invitation_*, levee_parent_membership_*, levee_parent_invitation_*, levee.joining), a tenant's role (levee_tenant_role_*), a tenant's webhooks (levee_webhook_*), an API key or a registered client (levee_api_key_*, levee_registered_client_*), a staff member's approval (levee_staff_approval_*), a partition's fence or ending (levee_partition_fence, levee_partition_end*, levee.ends, levee.beside_of), an account's ending (levee_subject_end, levee_identity_account_end), or staff's administration of what runs (levee.admin, levee_*admin_*), all the unit of work's alone. Fix: declare the operation's scope (IScopedOperation, CallerScoped, Level = ScopeLevel.Parent or Platform) and its holder (IHeldPrincipal, Holders = Holders.Any) for the dispatcher to set, read with current_setting; claim through IPartitionClaims; the dispatcher audits every write and keys its retries; Levee records a job's end (IDiscardedAs<TDiscard>), keeps a vendor's delivery (AddLeveeInbound) and records a provider's sends and grants (ProviderClient, AuthorizationCode) and an adapter's usage (IUsage); a person joins by their own write (Joins = Join.Found or Join.Invited); memberships, invitations and a tenant's roles change through IMemberships, IInvitations and ITenantRoles; a tenant's webhooks are managed through IWebhooks and sent by Levee's job; keys and clients are issued through IApiKeys and IRegisteredClients; an approval is spent by the destructive call it approves; a partition is ended by IMemberships.EndAsync in its write declaring EndsPartition = true; an account is ended by ICallerAccount.EndAsync in its person's own write; staff administer jobs, deliveries, the audit and the drains through Levee's admin operations");

    public static readonly DiagnosticDescriptor SignalByHand = Rule(
        "LEVEE022", "Change signals go only through IChangeSignals",
        "This SQL names levee_signals, the channel IChangeSignals raises change signals on, whose watchers trust the scope its payload names: a pg_notify, NOTIFY or LISTEN of the app's own reaches, or hears, any tenant's, where IChangeSignals sends one with the operation's transaction, in its scope. Fix: raise it with IChangeSignals.RaiseAsync in the operation; watch with IChangeSignals.WatchAsync in a subscription's handler");

    public static readonly DiagnosticDescriptor OxbowChannel = Rule(
        "LEVEE022", "Change signals go only through IChangeSignals",
        "This SQL notifies or listens on Oxbow's channels (oxbow_control, oxbow_insert, oxbow_leadership, oxbow_sequence), which its workers act on: a notification can prompt them to read another tenant's jobs or queue, and a listener hears every tenant's queue, where IJobs notifies Oxbow with the operation's transaction. Fix: enqueue through IJobs; raise what changed for a subscription with IChangeSignals.RaiseAsync, watched with IChangeSignals.WatchAsync");

    public static readonly DiagnosticDescriptor CancelByHand = Rule(
        "LEVEE022", "Change signals go only through IChangeSignals",
        "This SQL calls levee_oxbow_cancel_job, which IJobs.CancelAsync alone calls, from a write's handler. Fix: await jobs.CancelAsync(<yourJobId>, ct) in the handler of the write that makes the job pointless");

    public static readonly DiagnosticDescriptor ServiceLocation = Rule(
        "LEVEE005", "No service location outside hosts",
        "{0} locates services. Fix: take the dependency through the constructor; to choose an adapter by setting, declare [Port(SelectedBy = \"<YourSection>:<YourKey>\")]; to choose one at run time by name, take IAdapters<TPort>");

    public static readonly DiagnosticDescriptor Suppression = Rule(
        "LEVEE006", "Levee rules are suppressed only with a reason",
        "Suppressing {0}: {1}. Fix: follow the rule. While an app migrates onto Levee (<LeveeAllowSuppressions>true</LeveeAllowSuppressions>), a suppression beside the code with a reason (#pragma warning disable {0} // <your-reason>, or [SuppressMessage(\"Levee\", \"{0}\", Justification = \"<your-reason>\")]) builds, but dotnet levee check stays red until it's gone; what Levee can't express, report as Levee's gap",
        WellKnownDiagnosticTags.NotConfigurable, WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor AggregateState = Rule(
        "LEVEE007", "Aggregates change only through their own methods",
        "{0} can be changed from outside aggregate root {1}. Fix: make its setter private (or init), a collection IReadOnlyList<T> over a private List<T>, and change state through a method on {1} that enforces its invariants");

    /// <summary>Polly in a web, however it came (Microsoft.Extensions.Http.Resilience brings it): what it retries is a write.</summary>
    public static readonly DiagnosticDescriptor WebRetries = Rule(
        "LEVEE008", "The core and a web reference only the packages they may",
        "A Web project may not reference {0}, which retries HTTP calls: the LeveeClient already retries a transient failure itself, every attempt under the one idempotency key it keeps for the call, so the platform writes it once; a retry wrapped around it (a Polly pipeline, AddStandardResilienceHandler) sends the write again as a call of its own, under another key, and it's written twice. Fix: remove {0} (and Microsoft.Extensions.Http.Resilience, which brings it); the client's own retries are LeveeClientOptions.Retries and RetryWindow",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor PackageReference = Rule(
        "LEVEE008", "The core and a web reference only the packages they may",
        "A {0} project may not reference {1}: {2}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor Unanalyzed = Rule(
        "LEVEE009", "Everything that uses Levee is built with its analyzers",
        "{0} references Levee but was built without its generator and analyzers, so none of its rules ran there. Fix: reference Levee from {0} without ExcludeAssets or PrivateAssets naming analyzers",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor PortPlacement = Rule(
        "LEVEE010", "Ports are declared in Application",
        "Port {0} is declared in a {1} project. Fix: move it to Application; a port is what the application needs, named for the need, and adapters implement it");

    public static readonly DiagnosticDescriptor AdapterPlacement = Rule(
        "LEVEE011", "Adapters implement ports, in Adapter projects",
        "{0} {1}");

    public static readonly DiagnosticDescriptor CoreIo = Rule(
        "LEVEE012", "The core and a web do no I/O of their own",
        "{0} does I/O in a {1} project. Fix: declare a port in Application named for what the application needs (not the vendor or transport), take it in the handler's constructor, and implement it in an Adapter project");

    /// <summary>A web composes its process, so it isn't the core, but what it shows comes from the platform alone.</summary>
    public static readonly DiagnosticDescriptor WebIo = Rule(
        "LEVEE012", "The core and a web do no I/O of their own",
        "{0} does I/O of its own in a Web project, which reaches the platform only through Levee.Client. Fix: send the operation that does it through the LeveeClient the web registers ({1}, a DelegatingHandler added to what that returns forwarding the browser's credentials), its handler doing the I/O through a port an Adapter implements; a file the web serves as it is, the framework reads (MapStaticAssets)");

    /// <summary>Levee's own ports do I/O (a job's insert, a flush, a signal, the audit), so they're the application's alone.</summary>
    public static readonly DiagnosticDescriptor CoreIoPort = Rule(
        "LEVEE012", "The core and a web do no I/O of their own",
        "{0} is Levee's port to the database or the queue, taken in a {1} project, which decides from what it's handed. Fix: take {0} in the Application handler, handing the aggregate what it read (a value, a list), or decide there");

    /// <summary>A process's context isn't a service: Oxbow makes one per attempt and hands it to the process's run.</summary>
    public static readonly DiagnosticDescriptor CoreIoProcess = Rule(
        "LEVEE012", "The core and a web do no I/O of their own",
        "ProcessContext sends a process's operations through the dispatcher, taken in a {0} project, which decides from what it's handed. Fix: send from the process's RunAsync(input, context, ct) in Application, handing the aggregate what it read (a value, a list)");

    public static readonly DiagnosticDescriptor HostReach = Rule(
        "LEVEE013", "The Host reaches the application only through the dispatcher",
        "{0} is {1}'s, and a Host names nothing of Application's or Domain's and drives nothing of theirs or an adapter's. Fix: send an operation through the Dispatcher; owner work (migrations) is a Tool's; {2}");

    public static readonly DiagnosticDescriptor CompositionSurface = Rule(
        "LEVEE014", "Composition exposes only registration",
        "{0} is public in a Composition project. Fix: make it internal, exposing an extension method that registers or maps it (on IServiceCollection, an endpoint builder), taking and returning only framework, Kernel and Contracts types");

    public static readonly DiagnosticDescriptor CompositionDrives = Rule(
        "LEVEE015", "Composition wires the application, never drives it",
        "{0} calls into the application from Composition. Fix: construct, bind and register it here, and drive it by sending an operation through the Dispatcher; an adapter's own setup (its options, an HttpClient) is an [AdapterSetup] method in its Adapter project, which the generated registration calls");

    public static readonly DiagnosticDescriptor ApplicationExposed = Rule(
        "LEVEE016", "Application is reached only through operations",
        "{0} implements or derives from {1} from {2}, so whatever holds a {1} calls the application around the dispatcher. Fix: keep the logic in a handler, and implement {1} in Composition, sending operations through the Dispatcher as a principal it makes there");

    public static readonly DiagnosticDescriptor ToolProcess = Rule(
        "LEVEE017", "A Tool is a process",
        "This Tool project builds a library, but a Tool is a process, run as the database's owner, that nothing that ships references; a pipeline test may, to run its verbs in process. Fix: set <OutputType>Exe</OutputType>; code a Host or Composition needs belongs in another role",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor SideConnection = Rule(
        "LEVEE018", "Data is reached only through the operation's unit of work",
        "{0} opens a connection of its own, outside the operation's transaction: it isn't read-only when declared, isn't rolled back, isn't audited, and can set its own scope. Fix: use the unit of work's DbContext, its SqlQuery or ExecuteSql for SQL; a write that must outlive the operation is an internal operation a Composition class sends through the Dispatcher as the system, behind an interface the handler takes, the caller's subject in its input (LEVEE021); to hear what changed (LISTEN), raise and watch IChangeSignals; owner work is a Tool's");

    public static readonly DiagnosticDescriptor OperationConnection = Rule(
        "LEVEE018", "Data is reached only through the operation's unit of work",
        "{0} takes the operation's connection past the context the unit of work holds: SQL on it skips the aggregate rules and the versions the context holds its writes to. Fix: use the unit of work's DbContext, its SqlQuery or ExecuteSql for SQL; enqueue a job through IJobs, which joins the operation's transaction itself");

    public static readonly DiagnosticDescriptor SeparateContextReach = Rule(
        "LEVEE018", "Data is reached only through the operation's unit of work",
        "{0} reaches {1}, a separate bounded context's store ([SeparateContext]), from the app's own code: its data is outside every operation, unscoped and unaudited. Fix: leave {1} to the library it serves, named only as a registration's type argument in Composition or the Host (AddDbContext<{1}>, UseDbContext<{1}>), never a parameter, field, property or local, nor resolved from the container; what the app needs of it is an operation of its own, or a port its adapter serves through the unit of work");

    public static readonly DiagnosticDescriptor JobQueueReach = Rule(
        "LEVEE018", "Data is reached only through the operation's unit of work",
        "{0} reaches Oxbow's client ({1}), which reads, cancels and inserts any tenant's jobs as the jobs role, outside the operation's transaction and scope, where a job is an operation run through the pipeline as whoever enqueued it. Fix: enqueue through IJobs from the handler (EnqueueAsync an operation, StartAsync a process, CancelAsync a job), in its transaction; administering the queue is a Tool's");

    public static readonly DiagnosticDescriptor OwnerRun = Rule(
        "LEVEE018", "Data is reached only through the operation's unit of work",
        "{0} steps around what holds the app's data to its operations (the guard that keeps the app's context inside them, the scope row-level security reads), for work as the database's owner. Fix: move migrations and bootstrap into a Tool project; everything else sends an operation through the Dispatcher");

    public static readonly DiagnosticDescriptor AggregatePlacement = Rule(
        "LEVEE019", "Aggregate roots live in Domain",
        "{0} is an aggregate root in a {1} project, where nothing guards its state as LEVEE007 does in Domain, holding it to changing only through its own methods. Fix: move it to a Domain project");

    public static readonly DiagnosticDescriptor CatalogByHand = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0} builds part of the catalog or the composition by hand, where no rule checks what it claims (Platform, Internal, Effects, which adapter serves a port) and the dispatcher trusts it. Fix: declare the operation with [Operation(\"<your-area>.<your-verb>\")] and let the generated AddLeveeOperations (or AddLeveeTestOperations) register it");

    public static readonly DiagnosticDescriptor Unpublished = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0} reaches types of {1}, which a Levee before 0.0.1-alpha.4 built: it doesn't publish whether the members its reference assembly hides hold a [Secret], so whether a key keeps {0}'s answer can't be said, and the catalog would guess. Fix: rebuild {1} with Levee 0.0.1-alpha.4 (update its Levee package reference; for a package, take its release built on alpha.4)");

    public static readonly DiagnosticDescriptor SettingsByHand = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0} binds settings by hand, where nothing holds the record to its keys or checks them as the Host starts. Fix: mark the sealed record [Settings(\"<YourSection>\")] and let its project's generated registration bind it; whatever needs it takes it by constructor");

    public static readonly DiagnosticDescriptor StandInByHand = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0} registers a stand-in by hand, where nothing holds it to answering every action of its provider's, or to the provider it names. Fix: declare it beside the provider, [StandIn(typeof(<YourApi>))] internal sealed class <YourApi>StandIn : I<YourApi>StandIn, a member per action, and let its project's generated registration add it");

    public static readonly DiagnosticDescriptor StandInInputByHand = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0} reads what a platform's subscription was asked with by hand, which the generated dispatch reads for its stand-in's member. Fix: take it as the member's input parameter, as its generated interface declares it: <YourInput> input, StandInRequest request");

    public static readonly DiagnosticDescriptor ByName = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0}: a surface of the app's own that sends operations by name, beside Levee's, holds none of what Levee's does (the strict wire, the catalog's refusals, problem responses, rechecks). Fix: MapLeveeOperations (HTTP) and WithLeveeOperations (MCP) are the by-name surface; an API of the app's own design is a Projection project, its routes typed, each sending its operation through the Dispatcher");

    public static readonly DiagnosticDescriptor Reflected = Rule(
        "LEVEE020", "The catalog is the generator's",
        "{0} reflects into {1}, one of Levee's own types: what Levee keeps internal is its own, and what it makes public is called, not looked up. Fix: call the public API; by name, MapLeveeOperations (HTTP) and WithLeveeOperations (MCP) are the surface, and in-process code sends the operation it holds through Dispatcher.SendAsync");

    public static readonly DiagnosticDescriptor ProcessSends = Rule(
        "LEVEE021", "Who an operation runs as is decided where the app composes",
        "{0} is a process that holds the Dispatcher, so what it sends runs as whoever it names, in any scope, not as the caller that started it, in theirs. Fix: send each step through the ProcessContext RunAsync is given (context.SendAsync), which runs it as the process's starter, in their scope");

    public static readonly DiagnosticDescriptor PrincipalMade = Rule(
        "LEVEE021", "Who an operation runs as is decided where the app composes",
        "{0} makes a principal in a {1} project, deciding there who an operation runs as and so what it may reach. Fix: act as the caller your context names: OperationContext.Principal, SubscriptionContext.Principal, or a process's ProcessContext.SendAsync. Only the Host's or Composition's own code (a hosted service, a scheduled trigger, a Composition class implementing a shared interface) acts as the system, making the principal and sending through the Dispatcher there, never handing it to Application or an adapter");

    public static readonly DiagnosticDescriptor ProjectionCaller = Rule(
        "LEVEE021", "Who an operation runs as is decided where the app composes",
        "{0} in a Projection project, deciding there who its route's caller is, apart from where the app authenticates its callers. Fix: take the caller as a delegate the Host or Composition supplies, as MapLeveeOperations does: <YourMapExtension>(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal>> caller), each route sending dispatcher.SendAsync(op, await caller(http), ct); the delegate, in Composition, makes from what the request carries (a bearer token, a link's token) a principal scoped to what it opens (<YourLinkPrincipal> for a link), never an AnonymousPrincipal with the token in the input");

    public static readonly DiagnosticDescriptor HostPartCaller = Rule(
        "LEVEE021", "Who an operation runs as is decided where the app composes",
        "{0} in a Host part, deciding there who a request's caller is, apart from the Host's one mapping of who signed in. Fix: take the caller as a delegate the Host supplies, as MapLeveeOperations does: public static IEndpointRouteBuilder <YourMapping>(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller), mapping its routes with endpoints.MapLeveeApi(\"<your-prefix>\", caller), each route returning the operation it sends, so a credential the Host refuses is answered 401 before anything is sent; the Host maps it with the delegate it gives MapLeveeOperations");

    public static readonly DiagnosticDescriptor PrincipalHeld = Rule(
        "LEVEE021", "Who an operation runs as is decided where the app composes",
        "{0} holds a {1} in a {2} project, so what it sends runs as that principal, in any scope, not as its caller in theirs; whatever holds it (a process, a handler) escapes the caller too. Fix: act as the caller your context names: OperationContext.Principal, SubscriptionContext.Principal, or a process's ProcessContext.SendAsync; a helper that sends takes the principal as an argument, never holds it. Only the Host's or Composition's own code (a hosted service, a scheduled trigger, a Composition class implementing a shared interface) acts as the system, making the principal and sending through the Dispatcher there");

    public static readonly DiagnosticDescriptor RawHttp = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} in an {1} project sends HTTP around a typed provider client: its calls have no total timeout, retry whatever they send whatever it does at the vendor, aren't told per attempt, and fail as exceptions instead of Levee's errors. Fix: declare a typed provider client, a class marked [Provider(\"<your-vendor>\")] taking ProviderClient<itself>, each vendor action a method marked [ProviderAction(\"<your-action>\", Acts.Reads)], Acts.Idempotently or Acts.ByKey sending through it; register it in the adapter's registration, services.AddLeveeProvider<YourVendorClient>(http => http.BaseAddress = <YourVendorUri>), authentication a DelegatingHandler added to what that returns; the adapter takes the typed client");

    public static readonly DiagnosticDescriptor UndeclaredAction = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} sends through ProviderClient<{1}> outside one of {1}'s actions, so nothing declares what it does at the vendor: a send's action is the method it's in, named by the compiler, never passed by hand. Fix: send only from a method of {1} marked [ProviderAction(\"<your-action>\", Acts.Reads)], Acts.Idempotently or Acts.ByKey, calling {2} directly; the adapter calls that method");

    public static readonly DiagnosticDescriptor ActionTwice = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} declares more than one action {1}: a send finds its action by the name of the method it's in, and its calls are logged by the action's name. Fix: give each [ProviderAction] a method and a name of its own; an overload that's the same action calls the one marked");

    public static readonly DiagnosticDescriptor VendorBody = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} takes {1} as a vendor's body, and {1} isn't a record class of the vendor's written as an object: " + VendorBodies.Refusal);

    public static readonly DiagnosticDescriptor VendorForm = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} is sent as a vendor's form, and its member {1} is {2}, which isn't one value: " + VendorBodies.FormRefusal);

    public static readonly DiagnosticDescriptor VendorReadTransient = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0}'s read answers Error.Unavailable, which says the same call may succeed later, and every answer the read is handed came after Levee answered what's transient itself (a rate limit, a 408, a 5xx): a client's retry or a job's sends the same refusal again, and a billed action is billed for each. Fix: answer what the refusal is: input the vendor can't serve, Error.Validation(\"<your-area>.<your-reason>\", \"<your-message>\"); a credential it refused (a key revoked, a client disabled), reply.CredentialRefused(\"<your-reason>\"); an answer the platform didn't expect, reply.Unexpected(\"<your-reason>\"); a wait the vendor names, Error.Unavailable(\"<your-area>.<your-reason>\", \"<your-message>\", <yourRetryAfter>)");

    public static readonly DiagnosticDescriptor VendorEventTransient = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0}'s read of an event answers Error.Unavailable, which no operation declares, and an event comes after its stream's first byte, so nothing within the call sends it again: a vendor breaking its answer off is Levee's own failure, provider.unavailable, transient as a connection broken off is. Fix: the vendor breaking its stream off, saying so, <yourEvent>.BrokeOff(\"<your-reason>\"); an event the action doesn't read, <yourEvent>.Unexpected(\"<your-reason>\"); one the vendor documents as a refusal of the input, Error.Validation(\"<your-area>.<your-reason>\", \"<your-message>\")");

    public static readonly DiagnosticDescriptor KeyMissing = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} is held to its key, and the request it sends isn't written in the send with one: a request kept in a local, handed in or made elsewhere could carry none, and every send of it (Levee's retry, a job's, a process's next run, a run after a crash) would be a new act at the vendor. Fix: build the request in the send, its key on it, made of the action's own parameters: {1}.SendAsync(ProviderRequest.Post(\"<your-path>\", <yourBody>).WithIdempotencyKey(<yourSendId>), ct); if it changes nothing at the vendor, declare it [ProviderAction(\"{2}\", Acts.Reads)]");

    public static readonly DiagnosticDescriptor OnceUnprobed = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} acts once (Acts.Once), and sends without the read that says whether an earlier send of its key landed: a run after a lost answer would send it again blind, and the send is thrown. Fix: {1}.SendAsync(<yourRequest>, ct => <yourLandedRead>(<yourSendId>, ct), ct)");

    public static readonly DiagnosticDescriptor KeyDiscarded = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} puts an idempotency key on a request it doesn't send there: a keyed request is written in the send, so nothing between can drop it or send another (a ProviderRequest is never changed in place). Fix: write the request, its key on it, as the request SendAsync is passed: {1}.SendAsync(ProviderRequest.Post(\"<your-path>\", <yourBody>).WithIdempotencyKey({2}), ct)");

    public static readonly DiagnosticDescriptor KeyUnneeded = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} isn't held to a key, and sends an idempotency key, which it has no place for. Fix: if the vendor holds the action to the key, declare it [ProviderAction(\"{1}\", Acts.ByKey)]; otherwise send no key");

    public static readonly DiagnosticDescriptor DeleteReads = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} is declared to change nothing at the vendor (Acts.Reads), and sends a DELETE: Levee would let it be sent from anywhere, a read included, and repeated as harmless. Fix: where sending it again lands the same state (a delete by id), declare it [ProviderAction(\"{1}\", Acts.Idempotently)]; where the vendor holds it to an idempotency key, Acts.ByKey; where it holds it to none and a repeat removes something more, Acts.Once with its landed read; and send it from an operation declaring Effects.External");

    public static readonly DiagnosticDescriptor KeyPlacedTwice = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} names its key in more than one place, {1}: a key goes where the vendor reads it, once, and a vendor that read it in one place would take the other for a request's own. Fix: keep the one the vendor's reference documents for this endpoint, [ProviderAction(\"{2}\", Acts.ByKey, KeyHeader = \"<Your-Key-Header>\")], KeyQuery = \"<your_key_parameter>\" or KeyMember = \"<your_key_member>\"; with none, the key goes in Idempotency-Key");

    public static readonly DiagnosticDescriptor KeyFresh = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} sends an idempotency key made of {1}, which isn't what the action was handed: anything but its parameters (a local, a call, a field of its own class, a static, Guid.NewGuid()) may be made where it's sent, another each run, and every send a new act at the vendor. Fix: take the key as a parameter of the action, a send id naming the one send it's for ([SendId] string sendId, then WithIdempotencyKey(sendId), or SendAsync(<yourSdkCall>, sendId, ct) for an SDK's call): give each intended send its own stable key, made of what durably names it (an entity and its period, the event that calls for it) and kept in the input of the job that sends, so its every run sends the same one and the next send gets its own; the entity's id alone only for an action meant once per entity, ever; the key may also take the action's other parameters, their members, constants, and + or interpolation of those");

    public static readonly DiagnosticDescriptor KeyRewritten = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} sends an idempotency key made of its parameter {1}, which it {2}: a parameter the action writes (an assignment, ++, a deconstruction, passing it or a member of it by ref or out, a ref to it), or takes by ref, out or in, may no longer be what the operation was asked, another each run, and every send a new act at the vendor. Fix: take a key's parameters by value and never write them or their members in the action; compute anything in the caller, in a parameter's place, the key made of the parameters as handed (WithIdempotencyKey({1}), or SendAsync(<yourSdkCall>, {1}, ct) for an SDK's call)");

    public static readonly DiagnosticDescriptor KeyShared = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} sends an idempotency key made of {1}, which may read another each run: a member that can be set, a getter (computed, or over storage the build can't see), one an override can replace, an array's element, or one read through what another reference to the same object can change, every send a new act at the vendor. Fix: take the stable key as a parameter (string sendId), or read it through members that keep what they were made with: a record's positional members (public sealed record {2}(string {3})), get-only or init auto-properties, readonly fields, so {1} reads one (WithIdempotencyKey({1}), or SendAsync(<yourSdkCall>, {1}, ct) for an SDK's call)");

    public static readonly DiagnosticDescriptor KeyCulture = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} sends an idempotency key made of {1}, which the culture writes: a signed number, a decimal, a float, a date, an enum (a value no member names is written as a signed number), or any hole with a format is written one way on one worker and another on the next (Swedish writes -5 with U+2212, French writes 12,5), and every send a new act at the vendor. Fix: make the key of text, a Guid, a bool, a char or an unsigned integer, with no format in a hole; take anything else as a string the caller made (string <yourKeyPart>)");

    public static readonly DiagnosticDescriptor KeyUnmarked = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} sends an idempotency key made of {1}, which reads no parameter marked as a send id, so nothing holds its callers to carry one made where the send is decided. Fix: mark the parameter the key is made of, {2}, and the port's the adapter passes it from");

    public static readonly DiagnosticDescriptor TransportKept = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} keeps or uses the transport ProviderClient<{1}>.Transport() makes, which is its vendor's SDK's alone: kept, it's an HttpClient of the adapter's own, and whatever it sends is sent around the typed client's actions. Fix: hand it straight to the SDK: new <YourSdkClient>(<yourClient>.Transport()), or => <yourClient>.Transport() from the SDK's HTTP client factory");

    public static readonly DiagnosticDescriptor SdkKeyMissing = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} is held to its key, and makes its SDK call with none: every run of it (Levee's retry, a job's, a run after a crash) would be a new act at the vendor, or one keyed by a key the SDK made. Fix: hand Levee the send id, a [SendId] parameter, and the SDK the key its call is handed: {1}.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct); if it changes nothing at the vendor, declare it Acts.Reads");

    public static readonly DiagnosticDescriptor SdkOnce = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0} acts once (Acts.Once), and makes its SDK call without the read that says whether an earlier send of its key landed: a run after a lost answer would send it again blind, and the call is thrown. Fix: hand Levee the send id and that read: {1}.SendAsync<YourSdkResult>(async t => await <yourSdkCall>(t), <yourSendId>, ct => <yourLandedRead>(<yourSendId>, ct), ct), the read answering Landing<YourSdkResult>.Unknown where the vendor can't tell; if the SDK sends the vendor's idempotency key, declare it [ProviderAction(\"{2}\", Acts.ByKey)] instead: {1}.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct)");

    public static readonly DiagnosticDescriptor SdkReadTransient = Rule(
        "LEVEE023", "A vendor is called only through its typed provider client",
        "{0}'s SDK call answers Error.Unavailable, which says the same call may succeed later, and whatever its SDK read came after Levee answered what's transient itself (a rate limit, a 408, a 5xx, a refused credential): a client's retry or a job's sends the same refusal again, and a billed action is billed for each. Fix: answer what the refusal is: Error.Validation(\"<your-area>.<your-reason>\", \"<your-message>\") for input the vendor can't serve; Error.Unavailable(\"<your-area>.<your-reason>\", \"<your-message>\", <yourRetryAfter>) for a wait the vendor names",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor MissingHandler = Rule(
        "LEVEE101", "Every operation has a handler",
        "Operation {0} ({1}) has no handler. Fix: add internal sealed class {2}Handler : {3} in Application; dotnet levee generate operation scaffolds one");

    public static readonly DiagnosticDescriptor DuplicateHandler = Rule(
        "LEVEE102", "Every operation has one handler",
        "Operation {0} ({1}) has {2} handlers. Fix: keep one; if they do different things, they are different operations");

    public static readonly DiagnosticDescriptor DuplicateName = Rule(
        "LEVEE103", "Operation names are unique",
        "Operation name '{0}' is declared by {1}. Fix: rename one; a name is the wire contract, so keep the one clients already call");

    public static readonly DiagnosticDescriptor MalformedOperation = Rule(
        "LEVEE104", "Operations are declared whole", "{0}: {1}");

    public static readonly DiagnosticDescriptor WriteIdempotency = Rule(
        "LEVEE105", "Operations with effects declare their idempotency",
        "{0} declares effects {1} but not its idempotency, and a request is retried and a job runs at least once: a versioned edit's repeat is stale, and a create's is refused. Fix: an edit held to its caller's version (IVersionedOperation) is Idempotent; a create whose caller picks the id is Conflicts (the conventional create); another write whose repeat is harmless (set a status, upsert by key) is Idempotent. None only for a write that must never run twice, never a job or a process's: IJobs and a process refuse it");

    public static readonly DiagnosticDescriptor ExternalIdempotency = Rule(
        "LEVEE105", "Operations with effects declare their idempotency",
        "{0} acts outside the platform (Effects.External) and declares {1} for its idempotency, but what it does there no rollback undoes, and a request is retried, a job and a process run at least once. Fix: declare Idempotency = Idempotency.Idempotent: through Levee.Http every act at a vendor is harmless to repeat by construction (it only reads, is idempotent by what it is, or is held to the vendor's idempotency key from this operation's input); an effect reached another way is made so by the same means first");

    public static readonly DiagnosticDescriptor CheckActs = Rule(
        "LEVEE117", "A check decides, it doesn't act",
        "{0} is {1}, and it holds {2} ({3}): an access policy, a module's grant, an admission or a flag source decides whether a call runs, and what it would send, enqueue, cancel or call at a vendor runs for a call that may be refused, retried as a read, or never run, where the operation that does it declares those effects. Fix: decide from the request and what its ports read; send, enqueue, cancel jobs and call vendors from the handler of the operation that does it");

    public static readonly DiagnosticDescriptor CheckLooksUp = Rule(
        "LEVEE117", "A check decides, it doesn't act",
        "{0} is {1}, and it holds {2} ({3}), which resolves services by type as it runs: what it reaches the build can't follow, so it may be the dispatcher, the job queue or a vendor, for a call that may be refused, retried as a read, or never run. Fix: take what the check reads as its constructor's parameters (the app's DbContext, a port), each a type the build can follow");

    /// <summary>At a composition root, for a check of a project it references, reached through an adapter only the root sees.</summary>
    public static readonly DiagnosticDescriptor CheckActsThrough = Rule(
        "LEVEE117", "A check decides, it doesn't act",
        "{0} is {1}, and what it holds as {2} reaches, through a port's adapter its own project doesn't see, what acts or resolves services ({3}): an access policy, a module's grant, an admission or a flag source decides whether a call runs, and what it would do runs for a call that may be refused, retried as a read, or never run. Fix: the port's adapter reads, holding nothing that sends, enqueues or resolves services; what acts goes in the handler of the operation that does it",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ScopeUndeclared = Rule(
        "LEVEE106", "Every operation declares its scope",
        "{0} {1}. Fix: declare exactly one: IScopedOperation when its input names the tenant (or team, account) whose rows it touches; CallerScoped = true when the caller's credentials carry it (an API key issued to a tenant); Level = ScopeLevel.Parent when its caller is held to a parent (an organization's webhook) whose own rows it reads; Unscoped = true when it touches no tenant's rows (a health check, a public lookup); Platform = true only for an operator's, across every tenant's rows");

    public static readonly DiagnosticDescriptor UnboundPort = Rule(
        "LEVEE107", "Every port is bound",
        "Port {0} has no adapter among what this root references. Fix: reference the Adapter project that implements it, or write an [Adapter]; a port some deployments leave off gets a named null-object adapter (\"none\") its SelectedBy setting chooses");

    public static readonly DiagnosticDescriptor PortBinding = Rule(
        "LEVEE108", "Every port is bound one way", "Port {0}: {1}");

    public static readonly DiagnosticDescriptor OrphanAdapter = Rule(
        "LEVEE109", "Named adapters adapt a port",
        "{0} is marked [Adapter] but implements no port. Fix: implement the [Port] interface (or IRepository<T>) it serves, or remove [Adapter]");

    public static readonly DiagnosticDescriptor UndeclaredError = Rule(
        "LEVEE110", "Handlers fail only with the errors their operation declares",
        "The handler for {0} fails with '{1}', which {0} doesn't declare, so no client expects it. Fix: add it to {0}'s [Operation], Errors = [\"{1}\"] beside any it declares, or fail with a code it declares");

    public static readonly DiagnosticDescriptor UndeclaredRefusal = Rule(
        "LEVEE111", "Access policies and admissions refuse only with the codes they declare",
        "{0} refuses with '{1}', which it doesn't declare, so the catalog lists it for no client. Fix: add it to {0}'s [Refuses], [Refuses(\"{1}\")] beside any it declares");

    public static readonly DiagnosticDescriptor DuplicateProcess = Rule(
        "LEVEE112", "Every process input has one process",
        "Process input {0} is run by {1} processes ({2}), and a queued job names only its input, so which one runs is the container's registration order. Fix: keep one IProcess<{0}>; if they do different things, give each an input type of its own");

    public static readonly DiagnosticDescriptor StoredShape = Rule(
        "LEVEE115", "What a job keeps is in the contract language", "{0}: {1}");

    public static readonly DiagnosticDescriptor ScopeUnread = Rule(
        "LEVEE113", "An access policy decides by scope",
        "{0} authorizes without reading request.Scope.Key, but an input-scoped operation runs in whatever scope its input names, so a caller it grants in one tenant is granted every tenant's rows; asking only whether the scope is the platform's (Scope.Platform) doesn't tell one tenant from another; the database holds a caller held to a parent to its parent's partitions. Fix: grant a tenant's operation only where request.Scope.Key is what the caller may reach (request.Principal is <YourMember> m && request.Scope.Key == m.<YourTenant>); platform scope (request.Scope.Platform), a case of its own, only to the platform's operators; a caller held to a parent (an IParentScopedPrincipal) may be another");

    public static readonly DiagnosticDescriptor VersionedWrites = Rule(
        "LEVEE114", "A versioned operation writes",
        "{0} is held to the version its caller saw (IVersionedOperation) but declares no write, so there's no change the version could be held to. Fix: an IVersionedOperation names the version of the one aggregate it changes: declare Effects = Effects.Write, its handler loading the root, changing it through its own method, and saving");

    public static readonly DiagnosticDescriptor VersionedNamesRoot = Rule(
        "LEVEE114", "A versioned operation writes",
        "{0} is held to the version its caller saw (IVersionedOperation) but doesn't name the root it edits, so a stale edit can't be refused before its handler acts on it. Fix: implement IVersionedOperation<TId> over the root's id, as it implements ExpectedVersion: <YourRootId> IVersionedOperation<YourRootId>.RootId => <YourIdMember>; where <YourRootId> is the type the root is keyed by (a typed id in Kernel when two roots share a key type)");

    public static readonly DiagnosticDescriptor ReadVersionedWrites = Rule(
        "LEVEE114", "A versioned operation writes",
        "{0} is held to the version of a root it read (IReadVersionedOperation) but declares no write, so there's nothing to hold: a read answers what it read, and lands over nothing. Fix: an IReadVersionedOperation is the write derived from that read (a summary, a recompute): declare Effects = Effects.Write and its Idempotency; an operation only answering what it read implements none");

    public static readonly DiagnosticDescriptor ReadSecret = Rule(
        "LEVEE116", "A read answers no secret",
        "{0} only reads, but its {1}'s {2} is a [Secret], which is shown once: a read answers it every time it's sent, and a keyed write answering the same type is never replayed (idempotency.replayed). Fix: personal data (a name, a phone number, a complaint) is [property: Personal], kept out of the audit and outcomes but answered; a secret (an issued API key, a one-time token) is answered only by the write that makes it, in a result no read answers");

    public static readonly DiagnosticDescriptor AdapterSetup = Rule(
        "LEVEE118", "An adapter's setup is its registration's to call",
        "{0} is marked [AdapterSetup], but {1}: the project's generated registration calls it wherever the app composes, nothing else. Fix: declare it in the Adapter project whose adapter needs it, internal static void {2}(IServiceCollection services, IConfiguration configuration) (or returning the IServiceCollection)");

    public static readonly DiagnosticDescriptor AdapterSetupCalled = Rule(
        "LEVEE118", "An adapter's setup is its registration's to call",
        "{0} is marked [AdapterSetup], so its project's registration calls it wherever the app composes, and this call would set it up a second time. Fix: remove the call; AddLeveeOperations calls it once; a setup needing another's registrations takes them from what that one registers");

    public static readonly DiagnosticDescriptor EventImprovised = Rule(
        "LEVEE119", "A product event is declared, never improvised",
        "context.Track is handed {0}, {1}: an event is a type, so the catalog names it, dotnet levee diff holds its shape across a deploy and the audit redacts it, where a name and a bag of properties compile with a typo. Fix: declare it in Contracts, [ProductEvent] public sealed record {2}({3}), its members in the contract language, and track that: {4}.Track(new {2}({5})); an operation's own call is already its event, renamed or left out with [ProductEvent] on the operation");

    /// <summary>A <c>[ProductEvent]</c> declared wrong; the fix depends on what's wrong, so the generator supplies it.</summary>
    public static readonly DiagnosticDescriptor MalformedEvent = Rule(
        "LEVEE119", "A product event is declared, never improvised", "{0}: {1}");

    public static readonly DiagnosticDescriptor EventByName = Rule(
        "LEVEE119", "A product event is declared, never improvised",
        "ProductEvent.{0} is compared to \"{1}\", a name written by hand: a typo compiles, and renaming the operation or its [ProductEvent] passes the comparison by without a word. Fix: ask by type, {2}.Is<{3}>() (an operation, or a [ProductEvent] record), or select it on the drain, o.Filter.On<{3}>()");

    /// <summary>
    /// The tag of a rule Levee's Vite plugin raises over a web's scripts, not the compiler: its message is written to
    /// src/Levee.Web/ui/rules.json, which the plugin reads, so both say what <c>dotnet levee explain</c> says.
    /// </summary>
    public const string Vite = "LeveeVite";

    public static readonly DiagnosticDescriptor WebInteractive = Rule(
        "LEVEE025", "A web renders on the server, statically",
        "{0} makes this web interactive ({1}), where a Levee web renders every page on the server, statically, and its scripts are elements. Fix: render statically (no @rendermode, AddInteractive*Components, AddInteractive*RenderMode or blazor.web.js); what needs the browser is a light-DOM element around the server's markup (ui/src/elements/<your-tag>.ts, export default class <YourTag> extends LeveeElement), what changes after the first paint a fragment ([Fragment(\"/<your-route>\")] on a component) that <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"> fetches, or one marked Method = FragmentMethod.Post that <HxForm Post=\"@<YourFragment>.For(<YourRouteValues>)\"> posts to");

    public static readonly DiagnosticDescriptor WebStreamRendering = Rule(
        "LEVEE025", "A web renders on the server, statically",
        "{0} streams its render ([StreamRendering]): what it renders after its first await reaches the browser only as an update Blazor's script applies, and a Levee web loads none, so the page shows what it rendered before its data for good, a boosted navigation too. Fix: render {1} at once, its stream rendering gone, what it waits on the platform for a region that fetches itself once shown, around what shows meanwhile: <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"><p>Loading</p></HxRegion>, <YourFragment> a fragment loading it (@attribute [Fragment(\"/<your-route>\")], @inherits Fragment<YourData> and its LoadAsync, the markup reading Data)");

    public static readonly DiagnosticDescriptor WebViews = Rule(
        "LEVEE025", "A web renders on the server, statically",
        "{0} is a Razor Pages or MVC view in a Levee web, whose pages are Razor components. Fix: make it a component (Pages/{1}.razor beginning @page \"/<your-route>\"), mapped by app.MapLeveeWeb<App>(); what htmx swaps is a fragment, [Fragment(\"/<your-route>\")] on a component, which MapLeveeWeb maps too");

    public static readonly DiagnosticDescriptor WebScopedCss = Rule(
        "LEVEE026", "A web's styles are Tailwind's, linked in the head",
        "{0} is scoped CSS, which Tailwind never sees and the build bundles apart from the web's stylesheet. Fix: style it with Tailwind's classes over the theme's roles, in its markup (class=\"rounded-card bg-card text-card-foreground\"); what a class can't say goes in ui/src/main.css, under @layer components");

    public static readonly DiagnosticDescriptor WebScriptCss = Rule(
        "LEVEE026", "A web's styles are Tailwind's, linked in the head",
        "{0} imports {1}, a stylesheet, from a script: Vite injects it when the script runs, after the page painted without it. Fix: import it from ui/src/main.css (@import \"{2}\";), which <ViteAssets /> links in the head",
        Vite);

    public static readonly DiagnosticDescriptor WebTagWithoutElement = Rule(
        "LEVEE027", "Every element's tag has its file, and every element file its tag",
        "<{0}> is an element's tag (its prefix, {1}-, is this web's elements'), but there's no ui/src/elements/{0}.ts, in this web or a shared Web project it references, so nothing ever defines it. Fix: add ui/src/elements/{0}.ts (in the shared Web project when several webs show it), export default class {2} extends LeveeElement {{ protected connected(): void {{ }} }}, its work in connected(signal), or correct the tag");

    public static readonly DiagnosticDescriptor WebElementUnused = Rule(
        "LEVEE027", "Every element's tag has its file, and every element file its tag",
        "ui/src/elements/{0}.ts is an element no markup shows (this project's, or a shared Web project's webs beside it), so it never loads. Fix: put <{0}> around the markup it enhances, or delete the file");

    public static readonly DiagnosticDescriptor WebSideEffect = Rule(
        "LEVEE028", "A web's module only declares",
        "{0} runs {1} as the module loads: a module loads once, whenever a page first needs it, so what its top level does happens at no time the page chose and is never undone; a module holds imports, its element's class, pure helpers and constants. Fix: work goes in the element's connected(signal), ending with the connection, its state a field of the class, what every page needs an element in the layout; a library's setup (its register or extend call) is work too, in the connected hook of the element using it (registering again is a no-op); only src/main.ts imports a module for its effects (import 'levee';)",
        Vite);

    public static readonly DiagnosticDescriptor WebDefine = Rule(
        "LEVEE029", "Elements are defined only by Levee's loader",
        "{0} defines {1} by hand (customElements.define), which loads its module on every page and races the loader, which defines it the first time a page shows the tag {2}. Fix: name the file for its tag, ui/src/elements/{2}.ts, and default-export its class",
        Vite);

    public static readonly DiagnosticDescriptor WebElementShape = Rule(
        "LEVEE030", "An element file default-exports its element, named for its tag",
        "ui/src/elements/{0}.ts {1}. Fix: the file's name is its tag (a lowercase prefix, a hyphen and a name), and it holds export default class {2} extends LeveeElement (import {{ LeveeElement }} from 'levee'), whose connected(signal) does its work; the build types document.querySelector('{0}') as {2}",
        Vite);

    public static readonly DiagnosticDescriptor WebElementTypes = Rule(
        "LEVEE030", "An element file default-exports its element, named for its tag",
        "ui/src/elements/{0}.ts declares its tag in HTMLElementTagNameMap by hand, which nothing holds to the file: another class or a tag gone stale there still compiles. Fix: delete its HTMLElementTagNameMap, and the declare global block around it once nothing else is in it; the build declares every element the web shows, its own and its shared Web projects', in ui/.levee/elements.d.ts, so document.querySelector('{0}') is typed {1} already",
        Vite);

    public static readonly DiagnosticDescriptor WebRenders = Rule(
        "LEVEE031", "An element enhances markup, never renders its own",
        "{0} {1}: an element enhances what the server rendered, so what the page shows has one source, styled, escaped and tested there. Fix: render it on the server in {2}'s markup, as a <template> the element clones in its connected hook, this.append(this.querySelector('template')!.content.cloneNode(true)), setting text with textContent; or fetch it as a fragment ([Fragment(\"/<your-route>\")] on a component, in <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\">); light DOM only: no shadow root, no document.createElement",
        Vite);

    public static readonly DiagnosticDescriptor WebFetches = Rule(
        "LEVEE032", "An element fetches only through htmx",
        "{0} {1}: an element that fetches decides what the page shows from data the server didn't render. Fix: let htmx fetch a fragment the server renders ([Fragment(\"/<your-route>\")] on a component): <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"> around {2}, kept current by its live page's stream (Push=\"@<YourEvent>\"); or, where the element decides when, the URL the server rendered on it (data-url=\"@<YourFragment>.For(<YourRouteValues>)\") and htmx.ajax('get', this.dataset.url!, {{ target: this }}) in its connected hook (import {{ htmx }} from 'levee')",
        Vite);

    public static readonly DiagnosticDescriptor WebSends = Rule(
        "LEVEE032", "An element fetches only through htmx",
        "{0} {1}: an element that sends decides what the page shows after from data the server didn't render. Fix: let htmx post to a fragment that does it and renders the result ([Fragment(\"/<your-route>\", Method = FragmentMethod.Post)] on a component): <HxForm Post=\"@<YourFragment>.For(<YourRouteValues>)\"> around {2}'s fields, answered in its place, or <HxButton Post=\"@<YourFragment>.For(<YourRouteValues>)\"> for one thing, morphing the <HxRegion> it's in; or, where the element decides when, the URL the server rendered on it (data-url=\"@<YourFragment>.For(<YourRouteValues>)\") and htmx.ajax('post', this.dataset.url!, {{ target: this }}) in its connected hook (import {{ htmx }} from 'levee')",
        Vite);

    public static readonly DiagnosticDescriptor WebStreams = Rule(
        "LEVEE032", "An element fetches only through htmx",
        "{0} {1}: an element that opens a stream decides what the page shows from data the server didn't render. Fix: let htmx follow the page's one stream, rendered on the server: <HxLive Stream=\"@<YourStreamUrl>\"> (the web's stream endpoint) around the page, inside it <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\" Push=\"@<YourEvent>\"> around {2}, morphing in the fragment the stream pushes, or <HxFeed Html=\"@<YourEvent>\">, appending each one's HTML",
        Vite);

    public static readonly DiagnosticDescriptor WebGlobalListener = Rule(
        "LEVEE033", "A global listener ends with its connection",
        "{0} listens on {1} without the connection's signal, so the listener outlives the element and is added again each time it connects. Fix: this.on({1}, {2}, {3}) in the element, which ends it with the connection, or pass the connection's signal: {1}.addEventListener({2}, {3}, {{ signal: this.signal }})",
        Vite);

    public static readonly DiagnosticDescriptor WebModuleListener = Rule(
        "LEVEE033", "A global listener ends with its connection",
        "{0} listens on {1} without a connection's signal, outside an element, so the listener outlives the element that set it up and is added again each time it connects. Fix: take the calling connection's signal as a parameter (signal: AbortSignal) and pass it, {1}.addEventListener({2}, {3}, {{ signal }}), the element calling it from its connected(signal); or listen in the element, this.on({1}, {2}, {3})",
        Vite);

    public static readonly DiagnosticDescriptor WebBudget = Rule(
        "LEVEE034", "A page's script stays within its budget",
        "{0} loads {1} KB of script, gzipped, over the web's {2} KB budget: {3}. A page loads every element its markup, its layouts, the components it renders and the fragments it loads or its stream pushes show, and a web renders on the server, so script that grows is the client rendering. Fix: a web that must run it in the browser raises its budget, levee({{ scriptBudget: {4} }}) in ui/vite.config.ts; otherwise move the heavy element to a page of its own, or use a lighter library",
        Vite);

    private const string HtmxWired =
        "{0} writes {1} by hand: htmx wired by strings is where a web breaks unseen, a URL no fragment answers, a morph that replaces the element that fetches and takes its trigger with it, a target the swap took away, a stream's event no region follows. Fix: ";

    private const string HtmxOwn = "; yours to write: hx-target=\"this\" or hx-target=\"closest x-tag\" (this web's element)";

    // A Fix fits what it fixes: the component is chosen by the fragment's method (or, where no fragment is found, the
    // attribute's) and by the element, so what's pasted builds and sends the request the fragment answers.
    public static readonly DiagnosticDescriptor HtmxByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let Levee.Web's component for what the element does write it, to its fragment's URL as the build writes it: <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"> fetches into itself (its content the first paint; Push=\"@<YourEvent>\" morphs in what the stream pushes, Live=\"@<YourEvent>\" refetches on its signal); <HxForm Post=\"@<YourFragment>.For(<YourRouteValues>)\"> posts its fields, answered in place, <HxButton Post=\"@<YourFragment>.For(<YourRouteValues>)\"> sends one thing and morphs its region, both to a fragment marked Method = FragmentMethod.Post; <HxLive Stream=\"@<YourStreamUrl>\"> opens the page's one stream (sse-connect), <HxFeed Html=\"@<YourEvent>\"> appends what it streams (sse-swap)" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxGetByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let <HxRegion> write it, fetching {2} (marked [Fragment(\"{3}\")], a GET): <HxRegion Get=\"@{2}.For({4})\"> fetches into itself, its content the first paint (Push=\"@<YourEvent>\" morphs in what the stream pushes, Live=\"@<YourEvent>\" refetches on its signal); {2} is never posted to: a form or a button posts to a fragment marked Method = FragmentMethod.Post" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxFormByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let <HxForm> write it, in place of the <form>, posting to {2} (marked [Fragment(\"{3}\", Method = FragmentMethod.Post)]): <HxForm Post=\"@{2}.For({4})\"> posts its fields, answered in place, a refusal (422) as the form again, each error by its field" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxLinkByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let <HxLink> write it, in place of the <a>: <HxLink Href=\"/<your-page>?<your-query>\"> goes to a page of the web's as a boosted navigation that keeps the reader's place (a tab), the window never scrolled to the top, and without script it's a plain link" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxButtonByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let <HxButton> write it, in place of the <button>, posting to {2} (marked [Fragment(\"{3}\", Method = FragmentMethod.Post)]): <HxButton Post=\"@{2}.For({4})\"> sends one thing and morphs the <HxRegion> it's in with the answer (Confirm=\"<your-question>\" asks first)" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxPostByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let Levee.Web's components write it, posting to {2} (marked [Fragment(\"{3}\", Method = FragmentMethod.Post)]): <HxForm Post=\"@{2}.For({4})\"> for a form's fields, answered in place, or <HxButton Post=\"@{2}.For({4})\"> for one thing, morphing the <HxRegion> it's in" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxStreamByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let <HxLive> open the page's one stream around what follows it: <HxLive Stream=\"{2}\"> (the web's stream endpoint), with <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\" Push=\"@<YourEvent>\"> and <HxFeed Html=\"@<YourEvent>\"> inside" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxSwapByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        HtmxWired + "let Levee.Web's components follow the stream's event, inside the page's <HxLive>: <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\" Push=\"@<YourEvent>\"> morphs in the fragment it pushes, or <HxFeed Html=\"@<YourEvent>\"> appends each one's HTML, <YourEvent> declared once: public static readonly SseEvent <YourEvent> = new(\"{2}\")" + HtmxOwn);

    public static readonly DiagnosticDescriptor HtmxOnComponent = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        "{0} writes {1} by hand, on <{2}>, which writes its own request, target, trigger and swap from the fragment's URL it's given, as they work together (and refuses {1} as it renders). Fix: remove {1}; besides its URL, <{2}> takes its parameters (a region's Push or Live, a form's On, a button's Confirm) and the element's own attributes (class, id)");

    public static readonly DiagnosticDescriptor HxEventShape = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        "{0} declares an HxEvent, but {1}, so the build can't type it for an element. Fix: declare it once, by name, its detail a record TypeScript reads as sent (text, a number, a Guid or date as text, true or false, a list, a record of the same): public static readonly HxEvent<{4}> {3} = new(\"{5}\"); with public sealed record {4}(<YourMembers>); raised with Http.Response.Trigger({2}.{3}, new {4}(<YourValues>)); the build writes ui/.levee/events.d.ts, so this.on(document, '{5}', e => e.detail.<yourMember>) type-checks");

    public static readonly DiagnosticDescriptor FragmentShape = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        "{0} is marked [Fragment(\"{1}\")], but {2}, so the build can't write its URL. Fix: a fragment is a Razor component with no type parameters, its route literal segments and {{name}} segments (a constraint may follow, {{id:guid}}), each a [Parameter] of that name in its @code block or code-behind: @attribute [Fragment(\"/{{<yourValue>}}/<your-path>\")] with [Parameter] public string <YourValue> {{ get; set; }} = \"\"; the build writes {0}.For(<yourValue>)");

    public static readonly DiagnosticDescriptor FragmentParameter = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        "{0}'s route names {{{1}}}, but {2}. Fix: declare it on the component, by that name, as a type a route carries: [Parameter] public string {3} {{ get; set; }} = \"\" (or a Guid, a number, a date, a value object that's IParsable<T>), read from the route's text");

    public static readonly DiagnosticDescriptor FragmentField = Rule(
        "LEVEE158", "A post fragment's [Parameter]s are its form's fields",
        "{0} is a post fragment ([Fragment(\"{1}\", Method = FragmentMethod.Post)]) whose [Parameter] {2} is a {3}, which no field of a form binds, so it's never set, whatever the form posts. Fix: declare it as a type a field carries, [Parameter] public string? {2} {{ get; set; }} (or a number, a Guid, a date, a value object that's IParsable<T>, a Nullable<T> of one, or a T[], IReadOnlyList<T>, IReadOnlyCollection<T> or IEnumerable<T> of one); what isn't the form's (child content, a setting of the page) goes on the component that renders the form");

    public static readonly DiagnosticDescriptor FragmentUrlByHand = Rule(
        "LEVEE035", "htmx is wired by Levee.Web's components, to typed fragments",
        "{0} makes a fragment's URL by hand, where nothing checks that a fragment answers it or that it carries the route's values. Fix: call the URL the build writes for the fragment, {1}.For({3}), on the component marked [Fragment(\"{2}\")]");

    public static readonly DiagnosticDescriptor LoadBeforeRender = Rule(
        "LEVEE036", "A component loads what it shows before it renders",
        "{0} overrides {1}, which static rendering doesn't wait for before it renders: the markup runs once before the await ends, so what it reads of the load is unloaded, a 500 against a real platform where a test whose stub answers at once passes; LoadAsync ends before the one render. Fix: load in LoadAsync: @inherits Fragment<{2}> in {0}, with protected override Task<Result<{2}>> LoadAsync(CancellationToken ct) => {3}.SendAsync({4}, ct); the markup reads Data, never null; a failure answers as .OrFail() does, a post's validation failure (or return Refuse(\"<your-field>\", \"<your-message>\")) as its form's Refused, 422; a component that sends nothing works in OnInitialized");

    private const string ImageTitle = "A component's image is shown through its member";

    public static readonly DiagnosticDescriptor ImageByHand = Rule(
        "LEVEE042", ImageTitle,
        "{0}'s <img src=\"{1}\"> names {2}, an image beside {3}, by hand: a relative path in an <img> naming a file beside its component is that image, and the web serves only the variants its Vite builds from it, under names it hashes, so the file itself is never there and renaming or removing it still builds. Fix: <Picture Image=\"{4}\" {5} />, which renders it in AVIF and WebP at a few widths with its width and height (Sizes=\"<your-sizes>\" where it shows narrower than the page, its other attributes as they are); an image the page loads as it is goes in wwwroot, named from the root");

    public static readonly DiagnosticDescriptor ImageMadeByHand = Rule(
        "LEVEE042", ImageTitle,
        "{0} makes a component image by hand (ComponentImage.FromBuild), where nothing holds its key to a file the web's Vite builds or its size to the file's. Fix: name the image by its component's member, <YourComponent>.Images.<YourImage>, which the build writes for each image beside the component's .razor file, and show it with <Picture Image=\"@<YourComponent>.Images.<YourImage>\" Alt=\"<YourAltText>\" />");

    public static readonly DiagnosticDescriptor ImageUnnamed = Rule(
        "LEVEE042", ImageTitle,
        "{0} is beside {1}, but {2}, so {1} gets no member for it and no page can show it. Fix: {3}");

    public static readonly DiagnosticDescriptor EventKindByName = Rule(
        "LEVEE119", "A product event is declared, never improvised",
        "ProductEvent.{0} is compared to \"{1}\", a kind written by hand: a typo compiles, and the filter it's in keeps or leaves out everything without a word. Fix: ask by Levee's enum, as the principal declares it: {2}.By(SubjectKind.Operator) (or !{2}.By(SubjectKind.Operator)), never a flag of the app's own; to leave a kind out of a drain (the company's own staff), o.Filter.WithoutSubjects(SubjectKind.Operator)");

    public static readonly DiagnosticDescriptor CommittedSecret = Rule(
        "LEVEE037", "A secret setting is never committed",
        "{0} sets {1}, a [Secret] of the app's settings, in a file committed with the code: whoever reads the repository has it, and every environment that deploys it shares it. Fix: leave it empty here (\"\" says the key exists); set it in the environment ({2}) or the configuration's secret store (Key Vault, Secrets Manager), in Development dotnet user-secrets set {1} <YourValue>");

    public static readonly DiagnosticDescriptor SettingByName = Rule(
        "LEVEE039", "A setting is read from its record, never by name",
        "{0} reads {1} by name {2}, where nothing declares it and nothing checks it's set before the app starts. Fix: declare it as a settings record, {3}, in Application if a handler takes it or in the Adapter project if an adapter does ([property: Secret] on a key, the record then partial), and take the record by constructor: the Host's start checks every one");

    public static readonly DiagnosticDescriptor DataSourceByHand = Rule(
        "LEVEE040", "The database is reached through LeveeDataSource",
        "{0} connects to the database from a connection string of its own, so nothing holds it to verified TLS: outside Development it can take whoever answers at the database's address for it. Fix: {1}");

    public static readonly DiagnosticDescriptor MalformedSettings = Rule(
        "LEVEE120", "Settings are a record the app's composition binds",
        "{0} is marked [Settings], but {1}");

    public static readonly DiagnosticDescriptor PortOnSecret = Rule(
        "LEVEE120", "Settings are a record the app's composition binds",
        "{0} is chosen by {1}, which is a [Secret] of a settings record, and a port's refusal quotes the value its setting holds. Fix: choose its adapter by a key of its own, [Port(SelectedBy = \"<YourSection>:<YourPort>\")]");

    public static readonly DiagnosticDescriptor CacheByHand = Rule(
        "LEVEE038", "A read is cached by the dispatcher",
        "{0} holds {1}, a cache keyed by a string alone: what a handler read under one tenant's row-level security is answered to the next caller whose code makes the same string, and a write that commits never drops it, where the dispatcher keeps a cached read's result per caller and partition until a write there commits. Fix: declare the read [Cached(Seconds = <YourSeconds>)] on its [Operation] record; what a handler needs again from a vendor is a read of its own, cached so");

    public static readonly DiagnosticDescriptor SharedReadsCaller = Rule(
        "LEVEE041", "A shared cached read reads nothing of its caller",
        "{0} answers {1}, which is [Cached(Shared = true)], so one result answers every caller in its scope, but it reads {2}, who's asking: the first caller's answer would be every caller's. Fix: take Shared = true off {1}; or answer the same whoever asks, reading nothing of the caller");

    public static readonly DiagnosticDescriptor Uncacheable = Rule(
        "LEVEE121", "Only a scope's read is cached",
        "{0} is [Cached], but {1}. Fix: {2}");

    public static readonly DiagnosticDescriptor VocabularyDisagrees = Rule(
        "LEVEE122", "A contract's vocabulary describes its members",
        "{0} is written as {1}, which {2} describes as \"{3}\", but its own [Description] says \"{4}\": one wire name would mean two things in one contract. Fix: take [Description] off {0}; where it means something else, give it a wire name of its own");

    public static readonly DiagnosticDescriptor VocabularyMissing = Rule(
        "LEVEE122", "A contract's vocabulary describes its members",
        "{0} is written as {1}, which {2} has no term for, and the vocabulary is Required: every contract member's wire name is one of its terms. Fix: add the term to {2}, {3}; where {0} means one of its terms already, name it as that term is");

    public static readonly DiagnosticDescriptor MalformedVocabulary = Rule(
        "LEVEE122", "A contract's vocabulary describes its members",
        "{0}, this assembly's [assembly: Vocabulary], {1}");

    public static readonly DiagnosticDescriptor DiscardOnRead = Rule(
        "LEVEE123", "A job's discard is an internal write of its job's scope",
        "{0} declares its discard {1} but no write: a discard records the end of a job whose write didn't commit, in the unit its success would have committed in. Fix: declare {0} Effects = Effects.Write, the write its job runs, or take IDiscardedAs<{1}> off it");

    public static readonly DiagnosticDescriptor DiscardUnfit = Rule(
        "LEVEE123", "A job's discard is an internal write of its job's scope",
        "{0}'s discard {1} {2}: a discard is sent at least once, as the job's caller, in the scope the job was authorized in, and recorded delivered as it commits. Fix: declare {1} [Operation(\"<your-area>.<your-verb>\", \"<your-access>\", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent{3})]{4}, as {0} is, its handler recording the end through its ports and sending nothing else");

    public static readonly DiagnosticDescriptor ParentLevelActs = Rule(
        "LEVEE124", "A parent's level reads, or writes the parent its input names",
        "{0} runs at a parent's level (Level = ScopeLevel.Parent) and {1}. Fix: {2}");

    public static readonly DiagnosticDescriptor JoinUnfit = Rule(
        "LEVEE129", "A partition is joined in its own write",
        "{0} joins its caller to a partition (Joins = Join.{1}) and {2}. Fix: {3}");

    public static readonly DiagnosticDescriptor ParentNamedElsewhere = Rule(
        "LEVEE131", "An operation that names its parent runs at its level",
        "{0} names a parent (IParentScopedOperation) but runs {1}, so the parent it names is never what it's held to. Fix: declare it [Operation(\"<your.name>\", \"<your-access>\", Level = ScopeLevel.Parent)] with no other scope, or take IParentScopedOperation off {0}");

    public static readonly DiagnosticDescriptor RefreshByHand = Rule(
        "LEVEE150", "A user's refresh token is exchanged by Levee",
        "{0} sends OAuth's refresh-token grant by hand (grant_type refresh_token): a retry, a job's next run or another node sends the same refresh token again, a reuse the vendor may answer by revoking the user's grant, and the token is kept wherever the app keeps it. "
        + "Fix: register the provider's users' grants, .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(s.<YourTokenUrl>, s.<YourClientId>, s.<YourClientSecret>, s.<YourRedirectUrl>)), and send the action WithCredential(ProviderCredential.Granted(<yourConnection>.Grant)): Levee refreshes the token, once across nodes");

    public static readonly DiagnosticDescriptor CodeByHand = Rule(
        "LEVEE151", "A user's authorization code is exchanged by Levee",
        "{0} sends OAuth's authorization-code grant by hand (grant_type authorization_code): a callback delivered twice exchanges the code twice, and what it's exchanged for is kept wherever the app keeps it. "
        + "Fix: take AuthorizationCode<YourApi> in the adapter and finish the consent its attempt began, await <yourAuthorizationCode>.FinishAsync(<yourCallback>, <yourCancellationToken>), the consent begun with BeginAsync and the provider registered .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(s.<YourAuthorizeUrl>, s.<YourTokenUrl>, s.<YourClientId>, s.<YourClientSecret>, s.<YourRedirectUrl>))");

    public static readonly DiagnosticDescriptor MalformedCredential = Rule(
        "LEVEE125", "A sealed credential is a record of secrets",
        "{0} is marked [Credential], but {1}. Fix: {2}");

    public static readonly DiagnosticDescriptor UnmarkedCredential = Rule(
        "LEVEE125", "A sealed credential is a record of secrets",
        "{0} is sealed as a credential (Sealed<{0}>), but {1}. Fix: {2}");

    public static readonly DiagnosticDescriptor ConnectOpensByHand = Rule(
        "LEVEE126", "A webhook key the connection keeps is opened by Levee",
        "{0}'s Connect reaches the key ring itself ({1}): a webhook key the app opens by hand is a second way to its secrets, beside the sealed one Levee opens and holds to its row. "
        + "Fix: keep the key on the connection's root as a [Credential] record of its own, Sealed<YourWebhookKey>, and connect from the root, "
        + "o.ConnectFrom<YourRoot, YourWebhookKey>([r => r.<YourKeySlot>], k => k.<YourSecret>), with no Connect; a key the app's settings hold is read from its [Settings] record, never decrypted in Connect");

    public static readonly DiagnosticDescriptor OutcomeUnsent = Rule(
        "LEVEE127", "What the catalog declares, a test asserts",
        "{0} is declared and handled, and no test here sends it through the dispatcher, so nothing holds what it does when an agent changes it. "
        + "Fix: send it in a test as a caller it admits, and assert what it answers: var result = await <yourDispatcher>.{2}(new {1}(<YourArguments>), <YourPrincipal>, <yourCancellationToken>); "
        + "where a webhook's delivery for a connection a scope or a parent owns sends it, that caller is the connection, which only Levee makes in production and a test makes with "
        + "InboundCallers.InScope(\"<your-source>\", \"public.<your_table>\", <yourConnection>, <yourScope>) (InboundCallers.UnderParent for a parent's), "
        + "and one bound to the platform runs as the system its policy grants: a test posting the delivery to its route proves the route, not what this answers",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor OutcomeUnasserted = Rule(
        "LEVEE127", "What the catalog declares, a test asserts",
        "{0} declares it fails with {1}, and no test here asserts it by its kind and code, so a client branching on {1} is held to nothing. "
        + "Fix: send {2} as it fails, and assert the code on what that send answered: Outcomes.Failed(await <yourDispatcher>.SendAsync(new {2}(<YourArguments>), <YourPrincipal>, <yourCancellationToken>), ErrorKind.<YourKind>, \"{1}\");",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor OutcomeUnanswered = Rule(
        "LEVEE127", "What the catalog declares, a test asserts",
        "{0}'s {1} reads its answer by {2}, and no test here answers it on {0}'s wire, so what the adapter makes of it is held to nothing. "
        + "Fix: answer it on the wire AddLeveeVendorWire(\"{0}\") returned, kept in a field, property or local, before what sends {1}: <yourWire>.Answers({3}); or, with the body it reads, <yourWire>.AnswersJson({3}, <yourJson>), or, for a document it reads as its bytes, <yourWire>.AnswersBody({3}, \"<your/media-type>\", <yourBytes>);",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor OutcomeUntraced = Rule(
        "LEVEE128", "A code is asserted on the send that answered it",
        "Outcomes.Failed asserts {0} on {1}, which no dispatcher's send or subscription here answered, so it counts for no operation's code. "
        + "Fix: assert the result of the call that sent it, inline or from the local that call initializes: var result = await <yourDispatcher>.{2}; Outcomes.Failed(result, ErrorKind.<YourKind>, \"{0}\");");

    public static readonly DiagnosticDescriptor OutcomeCodeNotConstant = Rule(
        "LEVEE128", "A code is asserted on the send that answered it",
        "Outcomes.Failed asserts a code that isn't a constant, so the build can't read which of an operation's codes it holds. "
        + "Fix: write the code as a literal or a const: Outcomes.Failed(<yourResult>, ErrorKind.<YourKind>, \"<YourCode>\");");
    public static readonly DiagnosticDescriptor IdentityHeld = Rule(
        "LEVEE043", "Sign-in is the Host's",
        "{0} holds {1}, sign-in's own, where an operation runs: a handler or an adapter that reads a user's password, tokens or roles decides who someone is past the token the Host verified, and keeps a second answer to who belongs where beside the scope's. "
        + "Fix: read the caller from the operation, context.PrincipalAs<YourMember>(); add someone to a scope in the partition's write, memberships.GrantAsync(<yourSubject>, \"<YourRole>\", ct), the handler taking IMemberships; users, passwords and tokens stay the Host's, builder.AddLeveeHost(host => host.Identity(o => <YourSignIn>))");

    public static readonly DiagnosticDescriptor SignedInShape = Rule(
        "LEVEE044", "A signed-in caller is one record of each kind, where the app composes",
        "{0} is marked [SignedIn(Caller.{1})], but {2}. Fix: {3}");

    public static readonly DiagnosticDescriptor SendIdMade = Rule(
        "LEVEE130", "A send id is made where the send is decided",
        "{0} passes {1} as {2}'s send id {3}, and it isn't one {0} was handed: a send id made on its way to the action may be another each run of the send (a job's retry, a run after a crash), a new act at the vendor. Fix: take it as a parameter marked as one, [SendId] {4} {5}, and pass it on as handed (a Guid as its text, <yourSendId>.ToString(), where text is taken), never written; an adapter passes on the one its port marks");

    public static readonly DiagnosticDescriptor SendIdInHandler = Rule(
        "LEVEE130", "A send id is made where the send is decided",
        "{0} passes {1} as {2}'s send id {3}, made in the handler that sends: each run of it (a job's retry, a run after a crash) may make another, and one of the entity's id alone takes the next send the app means for this one. Fix: carry it in {4}, made by the operation that decides to send, and pass {5}.<YourSendId> (a Guid as its text, {5}.<YourSendId>.ToString(), where text is taken)");

    public static readonly DiagnosticDescriptor SendIdRewritten = Rule(
        "LEVEE130", "A send id is made where the send is decided",
        "{0} passes on its send id {1}, which it {2}, so it may no longer be the one it was handed. Fix: take it as a parameter marked as one, [SendId] {3} {1}, and pass it on as handed, never written; an adapter passes on the one its port marks");

    public static readonly DiagnosticDescriptor SendIdPortUnmarked = Rule(
        "LEVEE130", "A send id is made where the send is decided",
        "{0} passes on {1} as {2}'s send id {3}, and {0} implements {4}, which doesn't mark {1}: whoever calls through {4} may pass one made anywhere, another each run of the send, and a mark on {0} alone holds none of them. Fix: mark it on the port's method, [SendId] {5} {1} on {4}");

    public static readonly DiagnosticDescriptor SendIdConverted = Rule(
        "LEVEE130", "A send id is made where the send is decided",
        "{0} makes {1} a {2}, whose parameter {3} isn't marked as a send id: a call through the delegate may pass one made anywhere, another each run of the send, and nothing holds it. Fix: call {1} where the send id is in hand; or declare a delegate that marks it, delegate {4} <YourSender>({5});");

    public static readonly DiagnosticDescriptor LinkCheckedByHandler = Rule(
        "LEVEE045", "A link's token is turned into a principal where the app authenticates, never checked by a handler",
        "{0} sends {1}, whose input carries a secret ({2}), as {3}, a principal it makes there: its handler would check the credential, which the access policy never sees, and run as whoever the Host made for anyone holding the string. "
        + "Fix: make the token the link's own principal where the app authenticates (its scheme or the [SignedIn] mapping), scoped to what the link opens, which the access policy grants it alone, and send as it, without the token: <yourDispatcher>.SendAsync(new {1}(<YourArguments>), LeveeSignIn.Principal(<yourHttpContext>.User), <yourCancellationToken>); "
        + "or, where {1} is the sign-in that establishes its caller, declare it so: [Operation(\"<your.name>\", \"<your-access>\", Internal = true, SignsIn = true)].");

    public static readonly DiagnosticDescriptor LongPortHeld = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} holds {1} as {2}, and {1} runs for minutes outside the platform ([Port(RunsLong = true)]): held, it's called wherever its holder runs, an operation's handler holding its transaction for the whole call, or a process outside any step. "
        + "Fix: hold nothing of it; call it from a process's long step: await context.LongStepAsync<{1}, <YourResult>>(\"<your-step>\", (port, ct) => port.<YourCall>(<YourArguments>, ct), ct);");

    public static readonly DiagnosticDescriptor LongPortCalled = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} calls {1}.{2} outside a long step, and {1} runs for minutes outside the platform ([Port(RunsLong = true)]). "
        + "Fix: call it in the long step's lambda, on the port it hands, or in a helper the lambda hands the port to.");

    public static readonly DiagnosticDescriptor LongPortConverted = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} makes {1}.{2} a delegate, which whatever holds it may call outside the long step, in an operation's handler holding its transaction. "
        + "Fix: call it in the long step's lambda, on the port it hands.");

    public static readonly DiagnosticDescriptor LongPortUntimed = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0}.{1} takes no CancellationToken, and {0} runs for minutes outside the platform: nothing stops it when its run times out, its node shuts down, or the run is cancelled. "
        + "Fix: take the step's token, last, and stop on it: Task<Result<YourResult>> {1}(<YourArguments>, CancellationToken ct);");

    public static readonly DiagnosticDescriptor LongPortNotTask = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0}.{1} returns {2}, and {0} runs for minutes outside the platform: the long step waits only for a task, so an adapter's {1} that answers anything else, an async void above all, may still run when the step ends and disposes it. "
        + "Fix: return a task the step awaits, and take the step's token, last: Task<Result<YourResult>> {1}(<YourArguments>, CancellationToken ct);");

    public static readonly DiagnosticDescriptor LongPortIndexerUntimed = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0}'s indexer takes no CancellationToken, and {0} runs for minutes outside the platform: nothing stops it when its run times out, its node shuts down, or the run is cancelled. "
        + "Fix: take the step's token, last, and stop on it: Task<Result<YourResult>> this[<YourArguments>, CancellationToken ct] {{ get; }}");

    public static readonly DiagnosticDescriptor LongPortNotMethod = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0}.{1} is {2}, whose accessors take no CancellationToken, and {0} runs for minutes outside the platform: a port that runs long declares only methods and indexers, each taking the step's token, so nothing on it runs past its run's timeout, its node's shutdown or the run's cancellation. "
        + "Fix: declare a method that takes the step's token, last, and answers what the step waits for: Task<Result<YourResult>> {1}Async(<YourArguments>, CancellationToken ct);");

    public static readonly DiagnosticDescriptor LongPortUncancelled = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} passes {1} as {2}'s token, not the one it was handed, so it may run on when its run times out, its node shuts down, or the run is cancelled. "
        + "Fix: pass the token it was handed wherever the port goes: (port, ct) => {3}");

    public static readonly DiagnosticDescriptor LongPortWidened = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} hands {1} on as {2}, and nothing follows {1} through what isn't it: whatever holds it as {2} holds the port, and calls it outside the step, after its adapter is gone. "
        + "Fix: hand it on only as {1} itself, by value, with the step's token: <YourHelper>({1} port, <YourArguments>, CancellationToken ct)");

    public static readonly DiagnosticDescriptor LongPortUnawaited = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} neither awaits {1}'s task where it calls it nor returns it, so the long step can end, and its adapter be disposed, while {1} still runs. "
        + "Fix: await it where it's called: await {2};");

    public static readonly DiagnosticDescriptor LongPortUnwaitable = Rule(
        "LEVEE142", "A port that runs long is called only from a long step",
        "{0} {2}, and it's handed {1}, so the long step that calls it can't wait for it: the step ends, and its adapter is disposed, while {1} still runs. "
        + "Fix: return a Task the step awaits: async Task<Result<YourResult>> {0}({1} port, <YourArguments>, CancellationToken ct)");

    public static readonly DiagnosticDescriptor LongRepositoryMarked = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} is a repository marked to run long, and a repository's aggregates are loaded and saved in an operation's unit of work, never outside one. "
        + "Fix: drop RunsLong from {0}.");

    public static readonly DiagnosticDescriptor LongAdapterRegistered = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} registers {1} by hand, and {1} serves {2}, which runs long: the lifetime given here is the one each step resolves, a singleton shared by every step running at once. "
        + "Fix: register nothing of it: the generated composition registers its [Adapter], scoped.");

    public static readonly DiagnosticDescriptor LongStepOutsideProcess = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} runs long step {1}, and {0} {2}, so a process the catalog publishes elsewhere may run it unseen: its result isn't held by levee diff across a deploy. "
        + "Fix: run it from the process's own RunAsync, the process sealed or internal.");

    public static readonly DiagnosticDescriptor LongStepOpen = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "Long step {0} calls {1}, a type parameter, and the port a long step runs is the one it names, read for [Port(RunsLong = true)] as it's closed, which nothing here can see. "
        + "Fix: name the marked port: context.LongStepAsync<YourPort, YourResult>(\"{0}\", (port, ct) => port.<YourCall>(<YourArguments>, ct), ct);");

    public static readonly DiagnosticDescriptor LongStepUnmarked = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "Long step {0} calls {1}, which isn't marked to run long, so its adapter is made outside the unit of work it expects. "
        + "Fix: mark it [Port(RunsLong = true)] on {1} if its calls run for minutes outside the platform; otherwise call it from the handler of an operation a step sends.");

    public static readonly DiagnosticDescriptor LongStepRepository = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "Long step {0} calls {1}, a repository, whose aggregates are loaded and saved in an operation's unit of work, never outside one. "
        + "Fix: read or change them in the handler of an operation a step sends.");

    public static readonly DiagnosticDescriptor LongPortMany = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} is a set of adapters (Many) that runs long, and a long step resolves one adapter, for itself alone. "
        + "Fix: a port per adapter, [Port(RunsLong = true)] without Many.");

    public static readonly DiagnosticDescriptor LongAdapterShared = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} serves {1}, which runs long, and {2} too, so whatever holds {2} calls the same adapter outside a long step. "
        + "Fix: split it: an adapter for {1} alone, another for {2}.");

    public static readonly DiagnosticDescriptor LongAdapterSingleton = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} serves {1}, which runs long, as a singleton, so every long step running at once shares it and what it holds (a process it started, a credential opened into it). "
        + "Fix: drop Lifetime = AdapterLifetime.Singleton from its [Adapter].");

    public static readonly DiagnosticDescriptor LongStepConverted = Rule(
        "LEVEE143", "A long step calls a port marked to run long, through an adapter of its own",
        "{0} makes ProcessContext.LongStepAsync a delegate, a step the catalog can't find, whose result levee diff never holds across a deploy. "
        + "Fix: call context.LongStepAsync directly.");

    public static readonly DiagnosticDescriptor LongStepSecret = Rule(
        "LEVEE144", "A long step's result carries no secret",
        "Long step {0} answers {1}, which carries a secret ({2}), and what a long step answers is kept for every later run, sealed or not, beside the adapter a credential is opened into. "
        + "Fix: answer a reference to it (its row's id), never the value.");

    public static readonly DiagnosticDescriptor HandoverHeld = Rule(
        "LEVEE152", "A credential is handed only to an adapter marked for it",
        "{0} holds ICredentialHandover as {1}, but {2}, and a credential it hands is opened for whatever holds it. "
        + "Fix: take it in the constructor of the adapter that uses the credential, marked [Adapter(TakesCredentials = true)] in the Adapter project and implementing the port its caller calls; anywhere else, pass the connection's credential, or its key, down that port.");

    public static readonly DiagnosticDescriptor HandoverNotItself = Rule(
        "LEVEE152", "A credential is handed only to an adapter marked for it",
        "{0} hands a credential to {1}, not to itself, and a credential is handed only to the adapter making the call, the one its opening names. "
        + "Fix: handover.OpenAsync(this, <yourCredential>, [c => c.<YourMember>], (credential, ct) => <YourUse>(credential, ct), ct);");

    public static readonly DiagnosticDescriptor HandoverConverted = Rule(
        "LEVEE152", "A credential is handed only to an adapter marked for it",
        "{0} makes ICredentialHandover.OpenAsync a delegate, so whatever calls it is handed a credential as {0}. "
        + "Fix: call it directly in {0}'s own method: handover.OpenAsync(this, <yourCredential>, [c => c.<YourMember>], (credential, ct) => <YourUse>(credential, ct), ct);");

    public static readonly DiagnosticDescriptor HandoverUsedElsewhere = Rule(
        "LEVEE152", "A credential is handed only to an adapter marked for it",
        "{0} hands a credential to {1}, which isn't {0}'s own code, so another is handed it while its opening names {0}. "
        + "Fix: a lambda written in the call, or a method of {0}'s own: (credential, ct) => <YourUse>(credential, ct).");

    public static readonly DiagnosticDescriptor HandedKept = Rule(
        "LEVEE153", "What's handed stays in the call it's handed to",
        "{0} keeps a handed credential as {1}, and what's handed lives only while the call it's handed to runs. "
        + "Fix: take it only as a parameter, of the call it's handed to or a helper that call hands it to, and keep nothing of it.");

    public static readonly DiagnosticDescriptor HandedEscapes = Rule(
        "LEVEE153", "What's handed stays in the call it's handed to",
        "{0} {1} what it's handed of a credential, and nothing of a handed credential leaves the call it's handed to. "
        + "Fix: use it there (an environment variable of the process it starts, a header of the socket it opens), and answer what it did, never the value.");

    public static readonly DiagnosticDescriptor AccessWordUnfit = Rule(
        "LEVEE154", "An access word is described once, where it's declared",
        "The access word '{0}' is described by a line that can't be shown to a person consenting: {1}. "
        + "Fix: one line, written to them, saying what they let an app do: [assembly: AccessWord(\"{0}\", \"<YourLine>\")]");

    public static readonly DiagnosticDescriptor AccessWordTwice = Rule(
        "LEVEE154", "An access word is described once, where it's declared",
        "The access word '{0}' is described {1}, and a person consenting reads one line for it. "
        + "Fix: keep one [assembly: AccessWord(\"{0}\", \"<YourLine>\")], in one project whose own operations declare '{0}'");

    public static readonly DiagnosticDescriptor AccessWordUndeclared = Rule(
        "LEVEE154", "An access word is described once, where it's declared",
        "The access word '{0}' is described in {1}, and no operation of {1} declares it: its line belongs beside the operations it describes. "
        + "Fix: move [assembly: AccessWord(\"{0}\", \"<YourLine>\")] to the project whose own operations declare '{0}', or remove it if none does");

    public static readonly DiagnosticDescriptor CachedReadsAddresses = Rule(
        "LEVEE162", "A cached read reads no verified address",
        "{0} answers {1}, which is [Cached], but it reads {2}, and what verifies an address (a code redeemed, a provider's word) commits in no partition a kept answer is dropped by, so the answer would outlive it. "
        + "Fix: take [Cached] off {1}; or read the address in an operation of its own that isn't [Cached]");

    public static readonly DiagnosticDescriptor GuestsWithoutRecord = Rule(
        "LEVEE178", "Guests sign in as a record the app marks",
        "The Host's sign-in declares guests (o.SignIn.Guests), and none of the app's [SignedIn] records is a guest's, so the mapping makes a guest's token no caller: every call a guest makes is answered 401. "
        + "Fix: mark the guest's record in {0}, beside the app's other [SignedIn] records, [SignedIn(Caller.Guest)] {1} sealed record <YourGuest>(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor GuestRecordUnmarked = Rule(
        "LEVEE178", "Guests sign in as a record the app marks",
        "The Host's sign-in declares guests (o.SignIn.Guests), and {0}, the app's IGuestPrincipal in {1}, isn't marked [SignedIn(Caller.Guest)], so the mapping makes a guest's token no caller: every call a guest makes is answered 401. "
        + "Fix: {2}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor GuestRecordElsewhere = Rule(
        "LEVEE178", "Guests sign in as a record the app marks",
        "The Host's sign-in declares guests (o.SignIn.Guests), and {0}, the app's IGuestPrincipal in {1}, isn't marked [SignedIn(Caller.Guest)], so the mapping makes a guest's token no caller: every call a guest makes is answered 401. "
        + "Fix: move it into {2}, beside the app's other [SignedIn] records (one assembly marks them all), {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor DelegatesWithoutRecord = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes third-party clients (o.ThirdPartyClients), and none of the app's [SignedIn] records is a delegate's, so the mapping makes the token a member consents to no caller: a client is listed tools and refused every call. "
        + "Fix: mark the delegate's record in {0}, beside the app's other [SignedIn] records, [SignedIn(Caller.Delegate)] {1} sealed record <YourConnectedApp>(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor DelegateRecordUnmarked = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes third-party clients (o.ThirdPartyClients), and {0}, the app's IDelegatePrincipal in {1}, isn't marked [SignedIn(Caller.Delegate)], so the mapping makes the token a member consents to no caller: a client is listed tools and refused every call. "
        + "Fix: {2}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor DelegateRecordElsewhere = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes third-party clients (o.ThirdPartyClients), and {0}, the app's IDelegatePrincipal in {1}, isn't marked [SignedIn(Caller.Delegate)], so the mapping makes the token a member consents to no caller: a client is listed tools and refused every call. "
        + "Fix: move it into {2}, beside the app's other [SignedIn] records (one assembly marks them all), {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor StaffDelegatesWithoutRecord = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes clients staff connect (t.Staff()), and none of the app's [SignedIn] records is a staff delegate's, so the mapping makes the token staff consent to no caller: a client is listed tools and refused every call. "
        + "Fix: mark the staff delegate's record in {0}, beside the app's other [SignedIn] records, [SignedIn(Caller.StaffDelegate)] {1} sealed record <YourStaffConnection>(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal {{ public override SubjectKind Kind => SubjectKind.Operator; }}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor StaffDelegateRecordUnmarked = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes clients staff connect (t.Staff()), and {0}, the app's IStaffDelegatePrincipal in {1}, isn't marked [SignedIn(Caller.StaffDelegate)], so the mapping makes the token staff consent to no caller: a client is listed tools and refused every call. "
        + "Fix: {2}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor StaffDelegateRecordElsewhere = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes clients staff connect (t.Staff()), and {0}, the app's IStaffDelegatePrincipal in {1}, isn't marked [SignedIn(Caller.StaffDelegate)], so the mapping makes the token staff consent to no caller: a client is listed tools and refused every call. "
        + "Fix: move it into {2}, beside the app's other [SignedIn] records (one assembly marks them all), {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ParentDelegatesWithoutRecord = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes clients a member connects to a whole organization (t.ParentConnections()), and none of the app's [SignedIn] records is a parent's delegate's, so the mapping makes the token a member consents to at an organization no caller: a client is listed tools and refused every call. "
        + "Fix: mark the parent's delegate's record in {0}, beside the app's other [SignedIn] records, [SignedIn(Caller.ParentDelegate)] {1} sealed record <YourConnectedOrganizationApp>(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ParentDelegateRecordUnmarked = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes clients a member connects to a whole organization (t.ParentConnections()), and {0}, the app's IParentDelegatePrincipal in {1}, isn't marked [SignedIn(Caller.ParentDelegate)], so the mapping makes the token a member consents to at an organization no caller: a client is listed tools and refused every call. "
        + "Fix: {2}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ParentDelegateRecordElsewhere = Rule(
        "LEVEE180", "Third-party clients act as a record the app marks",
        "The Host's sign-in takes clients a member connects to a whole organization (t.ParentConnections()), and {0}, the app's IParentDelegatePrincipal in {1}, isn't marked [SignedIn(Caller.ParentDelegate)], so the mapping makes the token a member consents to at an organization no caller: a client is listed tools and refused every call. "
        + "Fix: move it into {2}, beside the app's other [SignedIn] records (one assembly marks them all), {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor RegionRenderedWithContent = Rule(
        "LEVEE179", "A rendered region is its fragment alone",
        "{0} is given Rendered and content: its first paint is its fragment, rendered with the page, so the content would never show (and the region refuses it as it renders). "
        + "Fix: give it no content, <HxRegion Get=\"{1}\" Rendered=\"true\" />; or drop Rendered, and the content is its first paint");

    public static readonly DiagnosticDescriptor ModuleModelShape = Rule(
        "LEVEE185", "A module's model is its Adapters' to declare",
        "{0} is marked [ModuleModel], but {1}: the app's context applies it through the module's generated mapping, nothing else. "
        + "Fix: declare it in the module's Adapter project, [ModuleModel] internal static void {2}(ModelBuilder modelBuilder), in an internal or public static class");

    public static readonly DiagnosticDescriptor ModuleUnmapped = Rule(
        "LEVEE186", "A module's model is mapped by the app's context",
        "{0} references {1}, a module's Adapters, and {2} doesn't map its model: the module's tables would be in no model of the context, its repositories failing as they run and no migration making them. "
        + "Fix: in {2}'s OnModelCreating, modelBuilder.MapModules() on the ModelBuilder it's given, which applies every module's model the project references",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ModuleUnregistered = Rule(
        "LEVEE186", "A module's model is mapped by the app's context",
        "AddLeveePostgres<{0}> makes {0} the unit of work, and {1}, a module's Adapters this project composes, has a model {0} doesn't map: its tables would be in no model of the unit of work, its repositories failing as they run. "
        + "Fix: reference {1} from {2}, the project that declares {0}, and call modelBuilder.MapModules() in {0}'s OnModelCreating");

    public static readonly DiagnosticDescriptor ModuleUncomposed = Rule(
        "LEVEE186", "A module's model is mapped by the app's context",
        "{0} composes {1}, a module's Adapters, and no context it composes maps {1}'s model: its tables would be in no model of the unit of work, its repositories failing as they run. "
        + "Fix: reference {1} from the Adapter project that declares the app's context, and call modelBuilder.MapModules() in its OnModelCreating");

    public static readonly DiagnosticDescriptor ModuleNamed = Rule(
        "LEVEE002", "A role references only what it may",
        "{0} is {1}'s, another Adapter project, which this one references only for the model its context maps: adapters never depend on each other. "
        + "Fix: map the module with modelBuilder.MapModules() and name nothing else of it; what both need is Infrastructure, and what the app needs of the module is a port it composes");

    public static readonly DiagnosticDescriptor ModuleHostReference = Rule(
        "LEVEE002", "A role references only what it may",
        "A {0} project may not reference {1}, the Host side of Levee's module {2}: what it serves is a Host's to choose, and a {0} project is shared by processes that serve none of it, a worker among them. "
        + "Fix: reference {1} from each Host that serves it, activating and mapping it there; {2}'s own package is referenced from the Adapter project that declares the app's context");

    public static readonly DiagnosticDescriptor WebClientShort = Rule(
        "LEVEE188", "A web's client sends every Contracts catalog it references",
        "{0} types this web's client by {1}'s operations alone, and the web references {2} too: an operation of theirs is refused as it's sent (operation.unknown), not by the build. "
        + "Fix: write LeveeWebCatalog.Catalog in its place (using Levee.Generated;), the catalog generated in this web over every Contracts project it references");

    /// <summary>A shared Web project can't know which webs reference it, so it gets no catalog of its own to give.</summary>
    public static readonly DiagnosticDescriptor SharedWebClientShort = Rule(
        "LEVEE188", "A web's client sends every Contracts catalog it references",
        "{0} types a client by {1}'s operations alone, in a shared Web project that references {2} too, and each web referencing it may reference more: an operation outside it is refused as it's sent (operation.unknown), not by the build. "
        + "Fix: take the catalog as a parameter of the method that registers the client (OperationCatalog catalog), each web passing its own LeveeWebCatalog.Catalog (using Levee.Generated;)");

    public static readonly DiagnosticDescriptor HostPartUnmapped = Rule(
        "LEVEE196", "A Host maps each Host part it references",
        "{0} references {1}, a module's Host part, and calls none of its mappings (a public Map… extension on IEndpointRouteBuilder): its pages, callbacks and endpoints aren't mapped, so the browser or provider coming back to them is answered 404. "
        + "Fix: {2}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ModuleHostUnmapped = Rule(
        "LEVEE196", "A Host maps each Host part it references",
        "{0} references {1}, the Host side of Levee's module {2}, and calls none of its mappings: its endpoints aren't mapped, so whatever comes back to them is answered 404. Fix: {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ModuleHostInactive = Rule(
        "LEVEE196", "A Host maps each Host part it references",
        "{0} references {1}, the Host side of Levee's module {2}, and doesn't activate it: what it maps would run without the services it serves with. Fix: {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ModuleHostByHand = Rule(
        "LEVEE196", "A Host maps each Host part it references",
        "{0} calls {1} itself, which its generated activation calls for the Host side of Levee's module {2}: the side would be activated or mapped twice, each time with other choices. "
        + "Fix: {3}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor ModuleHostUncomposed = Rule(
        "LEVEE198", "A Host part's module is composed",
        "{0} references {1}, the Host side of Levee's module {2}, and {3}, where it composes, doesn't compose {2}: what the Host side serves would find none of its module. "
        + "Fix: reference {2}'s package from the Adapter project that declares the app's context, which {3} composes",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor HostPartUncomposed = Rule(
        "LEVEE198", "A Host part's module is composed",
        "{0} references {1}, a Host part sending {2}'s operations, and {4}, where it composes, serves none of {3}: the module isn't composed, so each is refused operation.unknown as it's sent. "
        + "Fix: compose the module by one reference to its Adapters, <ProjectReference Include=\"<YourModuleAdapters>\" />, from the Adapter project that declares the app's context where the module has tables, else from {4}",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor UnnamedPart = Rule(
        "LEVEE197", "A grant or start check its registration can name",
        "{0} is {1}, and its project's generated registration, which composes it, can't name it: it would never be asked, and nothing would say so. "
        + "Fix: declare it where the registration reaches it, internal sealed class {2} in the project's namespace, or nested only in internal or public types that aren't generic");

    public static readonly DiagnosticDescriptor IsolationSchemaByPosition = Rule(
        "LEVEE189", "An isolation's schema is named",
        "{0} is given {1} third, by position, where it takes the schema Levee's functions are in: before 0.15.0 that place was the column's type, so a call "
        + "written then names a schema that isn't Levee's, and its migration fails as it runs. Every key is now compared as its column's own text, whatever its type. "
        + "Fix: drop it, {0}(\"<your_table>\", \"<YourScopeColumn>\"); a schema of Levee's own is named, {0}(\"<your_table>\", \"<YourScopeColumn>\", schema: \"<your_schema>\"). "
        + "Where the column is of a type no key is (numeric), it moves first: take the call out of this migration, and in a new one drop Levee's policy on the "
        + "table if one exists, alter the column to bigint where every owner is a whole number in its range, else to text, one spelling per owner, then the "
        + "call, so a new database replaying this one never installs on the old type");

    public static readonly DiagnosticDescriptor UnitTestReaches = Rule(
        "LEVEE193", "A unit test reaches no database, container, Host or browser",
        "A UnitTest project references {0}{1}: a unit test runs before every commit, so it starts no container, opens no database, hosts no app and drives no browser, and a faked database (EF Core's in-memory or SQLite provider) runs no row-level security, so a test on one proves nothing of isolation. "
        + "Fix: {2}; a fake several unit tests share goes in a TestSupport project that references none of these",
        WellKnownDiagnosticTags.CompilationEnd);

    /// <summary>LEVEE193's fix for what a unit test reached: the project each belongs in.</summary>
    public static string UnitTestMoves(bool data, bool browser) => (data, browser) switch
    {
        (true, true) => "move a test that sends operations or reads the database to the PipelineTest project, which sends them through the Dispatcher on Postgres as the app's role (its PipelineFixture), and one that drives a browser to the BrowserTest project",
        (false, true) => "move the test to the BrowserTest project (<LeveeRole>BrowserTest</LeveeRole>), which drives the app's pages with Playwright",
        _ => "move the test to the PipelineTest project, which sends the operation through the Dispatcher on Postgres as the app's role (its PipelineFixture)",
    };

    public static readonly DiagnosticDescriptor PipelineTestBrowses = Rule(
        "LEVEE194", "A pipeline test drives no browser",
        "A PipelineTest project references {0}{1}: a pipeline test sends operations through the Dispatcher, and a browser's run needs its own install and its own CI job. "
        + "Fix: move the test to the BrowserTest project (<LeveeRole>BrowserTest</LeveeRole>), which drives the app's pages with Playwright",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor DevUndeclared = Rule(
        "LEVEE205", "A provider declares what it uses in dev",
        "{0} ([Provider(\"{1}\")]) {2}: in Development its sends would have nothing to answer them, and a handler would grow an if (IsDevelopment()). "
        + "Fix: declare one of the six: a stand-in beside it (the default), [StandIn(typeof({0}))] internal sealed class {0}StandIn : I{0}StandIn, a member per action; "
        + "[Provider(\"{1}\", Dev = DevUses.Sandbox)], the vendor's test environment its Development settings point at; Dev = DevUses.Local, an emulator the dev stack runs; "
        + "Dev = DevUses.Off, every action failing as the vendor down; Dev = DevUses.Drop, every action answering nothing and sent nowhere; "
        + "or Dev = DevUses.Real, Because = \"<what no stand-in, sandbox or emulator gives>\"",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor DropAnswers = Rule(
        "LEVEE206", "Drop is for a provider that answers nothing",
        "{0} is dropped in Development (Dev = DevUses.Drop), and its action {1} {2}: dropped, it answers its caller as sent with nothing the caller can read, where Off would have failed it. "
        + "Fix: answer it with a stand-in instead, [StandIn(typeof({0}))] internal sealed class {0}StandIn : I{0}StandIn; or fail every action as the vendor down, Dev = DevUses.Off");

    public static readonly DiagnosticDescriptor RealUnexplained = Rule(
        "LEVEE207", "Development reaching the real vendor says why",
        "{0} reaches the real vendor in Development (Dev = DevUses.Real) without saying why: a stand-in, the vendor's sandbox or an emulator is what Development uses, and the exception is seen by a reader, the model and a PR's diff only where it's explained. "
        + "Fix: [Provider(\"{1}\", Dev = DevUses.Real, Because = \"<what no stand-in, sandbox or emulator gives>\")]");

    public static readonly DiagnosticDescriptor StandInUnasked = Rule(
        "LEVEE213", "A stand-in answers as its interface asks",
        "{0} answers nothing: {1} asks {2}, which it doesn't implement, so that member answers no one and Development refuses the call. "
        + "Fix: answer it as {1} asks, public {2} => <YourAnswer>;");

    public static readonly DiagnosticDescriptor DeliveryUndeclared = Rule(
        "LEVEE208", "A delivery's capture names a delivery",
        "AddLeveeDelivery<{0}, ...> names {1}, which isn't one of {0}'s actions marked [Delivers]: nothing is captured for it under dotnet levee dev, and the Host refuses it as it registers. "
        + "Fix: mark the action [Delivers(DeliveryChannel.<YourChannel>)] beside its [ProviderAction], or name the action that delivers: nameof({0}.<YourAction>)");

    public static readonly DiagnosticDescriptor DeliversWithoutAction = Rule(
        "LEVEE209", "A delivery is a provider action",
        "{0}.{1} is marked [Delivers] and isn't one of {0}'s actions: a delivery is something the vendor is sent, declared by what it does there. "
        + "Fix: beside it, [ProviderAction(\"<your-action>\", Acts.ByKey)] where the vendor holds a send to the idempotency key it carries, "
        + "or [ProviderAction(\"<your-action>\", Acts.Once)] with its landed read where the vendor holds it to none; or remove [Delivers] from a method that isn't an action");

    public static readonly DiagnosticDescriptor LeveeModuleUncomposed = Rule(
        "LEVEE210", "A module of Levee's own is referenced where the app's context is",
        "{0} composes Levee's module {1} from {2}, which keeps tables in the app's database, and the project that declares the app's context doesn't reference {2}: "
        + "the Tool, which composes through that project, would install nothing of what this Host needs, and the Host would refuse to start. "
        + "Fix: reference {2} from the Adapter project that declares the app's context (<PackageReference Include=\"{2}\" />), not from {0}");

    public static readonly DiagnosticDescriptor LeveeModuleUncomposedHostSide = Rule(
        "LEVEE210", "A module of Levee's own is referenced where the app's context is",
        "{0} composes Levee's module {1} from {2}, which keeps tables in the app's database, and the project that declares the app's context doesn't reference {2}: "
        + "the Tool, which composes through that project, would install nothing of what this Host needs, and the Host would refuse to start. "
        + "Fix: reference {2} from the Adapter project that declares the app's context (<PackageReference Include=\"{2}\" />), not from {0}; "
        + "where {0} calls what {3} declares ({4}), it references {3}, the module's Host side, in {2}'s place (<PackageReference Include=\"{3}\" />)");

    public static readonly DiagnosticDescriptor LeveeModuleUnregistered = Rule(
        "LEVEE210", "A module of Levee's own is referenced where the app's context is",
        "AddLeveePostgres<{0}> makes {0} the unit of work, and Levee's module {1}, which keeps tables in the app's database, is composed here and not referenced by {2}, the project that declares {0}: "
        + "the Tool, which composes through {2}, would install nothing of it, and the Host would refuse to start. Fix: reference {3} from {2} (<PackageReference Include=\"{3}\" />)");

    public static readonly DiagnosticDescriptor FixtureDrainsUnsaid = Rule(
        "LEVEE211", "A test's database that installs the app's modules says which drains it grants",
        "This LeveePostgresOptions installs the app's modules (Modules) where Levee.Events, the module a drain reads, is referenced, and says neither "
        + "which drains it grants (Plan) nor a drain's role (DrainRole): it grants no drain, as the Tool grants only the drains the app declares, so a Host "
        + "under test that composes a drain would be refused as it starts. Before 0.18 it made a drain role from the modules alone. "
        + "Fix: Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>), the app's registration as its Tool reads it, to grant the drains it declares; "
        + "DrainRole = \"<yourDrainRole>\" for a drain kept on a connection string of its own; or DrainRole = null where no Host under test runs a drain");

    public static readonly DiagnosticDescriptor ParentDeliveryUndeclared = Rule(
        "LEVEE212", "A composition that delivers a partition's invitations delivers an organization's",
        "The app composes Levee.Invitations, whose staff's levee.invitations.invite invites to an organization, and declares Deliver ({0}) for a "
        + "partition's invitations alone: an organization's invitation would be made and never sent, so the Host refuses to start. "
        + "Fix: declare its email apart, an operation of its own declared as {0} is, beside the partition's: .DeliverToParents(invite => "
        + "new <YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(\", \", invite.RoleNames), invite.Expires, invite.InvitedBy))");

    public static readonly DiagnosticDescriptor HolderFromInput = Rule(
        "LEVEE215", "A holder named by the input is the platform's own operation's",
        "{0} takes its holder from its input ({1} is an IHeldOperation) and a client can call it: Levee refuses an input's holder to every caller but the platform, "
        + "so every client's call that names one is refused scope.holder, and a caller that held one could otherwise name a sibling's. "
        + "Fix: a client's holder is its caller's: take IHeldOperation off {1} and make the caller an IScopedPrincipal and an IHeldPrincipal (its ScopeKey and string Holder from its credentials); "
        + "the platform's own work for one holder is [Operation(\"{0}\", \"<your-access>\", Internal = true)]");
    public static readonly DiagnosticDescriptor ConsentHolderUnnamed = Rule(
        "LEVEE215", "A holder named by the input is the platform's own operation's",
        "{0} consents for a holder (Holders = Holders.Consent), and {1} doesn't name the one it consents for in the partition it runs in, so every call would be refused scope.holder. "
        + "Fix: name the holder and its partition in the input, public sealed record {1}(string Tenant, string Holder, <YourMembers>) : IOperation<YourResult>, IScopedOperation, IHeldOperation "
        + "{{ string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Holder; }}, its finish's from its callback: Callback.Scope and Callback.Holder");
    public static readonly DiagnosticDescriptor ConsentStreamed = Rule(
        "LEVEE215", "A holder named by the input is the platform's own operation's",
        "{0} consents for a holder (Holders = Holders.Consent) and is a subscription ({1}), and a person consenting for a holder begins and finishes its consent "
        + "by writes, reading nothing of the holder's, so every call would be refused scope.holder. "
        + "Fix: take Holders = Holders.Consent off {1}; the holder's own stream is opened by the holder (its caller an IHeldPrincipal), or managed by Holders = Holders.Any");
    public static readonly DiagnosticDescriptor CredentialEveryHolder = Rule(
        "LEVEE216", "A held credential is opened by its holder's call",
        "{0} handles {1}, which reaches every holder's rows (Holders = Holders.Any), and hands {2}, a credential read from a row, to {3}: a credential opens for "
        + "its own holder's calls alone, and one reaching every holder lists, rotates and disconnects credentials without opening one, so Levee refuses the send "
        + "as it runs. Fix: send it from an operation its holder calls (its caller an IHeldPrincipal), or from the platform's own Internal = true operation "
        + "whose input names the holder (IHeldOperation.HolderKey); keep {1} to what manages every holder's credentials");

    private const string ModuleUsed = "What a module of Levee's own provides is composed with it";

    public static readonly DiagnosticDescriptor InvitationsUncomposed = Rule(
        "LEVEE235", ModuleUsed,
        "{0} composes {1}, which joins its caller by an invitation (Joins = Join.Invited), and doesn't compose Levee's invitations, which hold them: "
        + "every call would be refused. Fix: reference Levee.Invitations from the Adapter project that declares the app's context "
        + "(<PackageReference Include=\"Levee.Invitations\" />), which the Tool installs with LeveeSchema.Modules(LeveeComposition.Modules)");

    public static readonly DiagnosticDescriptor PortUncomposed = Rule(
        "LEVEE235", ModuleUsed,
        "{0} composes what takes {1} ({2}), and no module of Levee's it composes provides {1}, so every call to it would be refused as it runs. "
        + "Fix: reference {3} from the Adapter project that declares the app's context (<PackageReference Include=\"{3}\" />), "
        + "which the Tool installs with LeveeSchema.Modules(LeveeComposition.Modules)");

    public static readonly DiagnosticDescriptor OptionsUncomposed = Rule(
        "LEVEE235", ModuleUsed,
        "{0} configures LeveeOptions.{1}, the options of Levee's module in {2}, and doesn't reference {2}, which declares them. "
        + "Fix: reference {2} from the Adapter project that declares the app's context (<PackageReference Include=\"{2}\" />), "
        + "which this project composes through, and the Tool installs with LeveeSchema.Modules(LeveeComposition.Modules)");

    public static readonly DiagnosticDescriptor HostSideUnreferenced = Rule(
        "LEVEE235", ModuleUsed,
        "{0} calls {1}, which {2} declares, the Host side of Levee's module in {3}, and doesn't reference {2}: the call doesn't bind, and the compiler can't say which package declares it. "
        + "Fix: reference {2} from {0} (<PackageReference Include=\"{2}\" />), and {3} from the Adapter project that declares the app's context, not from {0}");

    public static readonly DiagnosticDescriptor PlanUndeclared = Rule(
        "LEVEE240", "A plan, a flag and a tenant's settings are declared records",
        "{0} names {1}, {3}: what a partition is on, has on or is set to is read and written by a type the app declares, never improvised. "
        + "Fix: declare it in Contracts, beside the operations it's for: [{2}(\"{4}\")] public sealed record {1};");

    public static readonly DiagnosticDescriptor PlanMisdeclared = Rule(
        "LEVEE240", "A plan, a flag and a tenant's settings are declared records",
        "{0} is a [{1}], but {2}. Fix: declare it in Contracts, beside the operations it's for: [{1}(\"{3}\")] public sealed record {0};");

    public static readonly DiagnosticDescriptor PlanBesideNoOperation = Rule(
        "LEVEE240", "A plan, a flag and a tenant's settings are declared records",
        "{0} is a [{1}] in a project that declares no operation, and the Host finds plans, flags and tenant settings where it finds the operations: "
        + "a plan's limit here would hold no quota, and a Host without Levee.Plans would start. "
        + "Fix: move {0} to the Contracts project that declares the operations it's for",
        WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor AuthorizeByHand = Rule(
        "LEVEE250", "A user's authorization request is begun by Levee",
        "{0} builds OAuth's authorization request by hand ({1}): its state and PKCE verifier are then the app's to make, keep and check, where a lost check lets another browser's or another member's callback finish the consent. "
        + "Fix: begin it on the platform and send the browser on from the web: in the connect operation's handler, return await <yourPort>.BeginConsentAsync(<yourConnection>.Grant, ct) "
        + "(the adapter's AuthorizationCode<YourApi>.BeginAsync, the vendor's authorization endpoint, scope and parameters registered with AddLeveeAuthorizationCode), "
        + "and map the browser's side by one call, app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"<your-callback>\", callback => new <YourFinish>(callback))");

    public static readonly DiagnosticDescriptor VerifierByHand = Rule(
        "LEVEE251", "A user's PKCE verifier is made and kept by Levee",
        "{0} hands Levee a PKCE verifier of the app's own ({1}): it was made, carried and kept by the app, where the browser or a log may read it. "
        + "Fix: finish the consent its attempt began, await <yourAuthorizationCode>.FinishAsync(<yourCallback>, ct), from the callback's operation, which MapLeveeConsent sends; "
        + "Levee keeps the verifier with the attempt");

    public static readonly DiagnosticDescriptor CallbackByHand = Rule(
        "LEVEE252", "A consent's callback is mapped by Levee",
        "{0} makes an OAuthConsentCallback by hand: one that didn't come through MapLeveeConsent skipped the check that this browser began the attempt it finishes. "
        + "Fix: map the consent by one call, app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"<your-callback>\", callback => new <YourFinish>(callback)), "
        + "and take the callback the operation carries");

    private const string ConsentOneCall = "A consent's form, begin and callback are mapped by one call";

    public static readonly DiagnosticDescriptor ConsentMappedApart = Rule(
        "LEVEE253", ConsentOneCall,
        "{0} maps a consent's callback alone, as before 0.18, and the call no longer binds: its form's page, its begin and its callback are mapped by one call, "
        + "which marks the begin, checks its token for the session and holds the vendor's redirect URI to the callback. "
        + "Fix: map all three at once, the form's page at your form's path, its POST the begin, {1}; then delete the begin's route and the form page's route");

    public static readonly DiagnosticDescriptor ConsentBegunApart = Rule(
        "LEVEE253", ConsentOneCall,
        "{0} answers a form's POST with LeveeConsent.Begin, as before 0.18, which no longer exists: its form's page, its begin and its callback are mapped by one call, "
        + "which marks the begin, checks its token for the session and holds the vendor's redirect URI to the callback. "
        + "Fix: map all three at once, the form's page at your form's path, its POST the begin, {1}; then delete this route, the form page's route and the callback's MapLeveeConsent");

    public static readonly DiagnosticDescriptor HolderConsentMapped = Rule(
        "LEVEE254", "A person's consent for a holder is begun and finished under one access word",
        "This consent's begin, {0}, and its finish, {1}, {2}: a person's consent for a holder is begun and finished by operations that both consent for it "
        + "(Holders = Holders.Consent), under one access word, so whoever may begin it is whoever may finish it. Fix: declare both so, each returned as its own type, "
        + "[Operation(\"<your-begin>\", \"{3}\", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)] on the begin and "
        + "[Operation(\"<your-finish>\", \"{3}\", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent)] on the finish");

    public static readonly DiagnosticDescriptor ProviderKeyTaken = Rule(
        "LEVEE270", "A provider's key is read by its registration alone",
        "{0} takes {1}, {2}'s key (KeyOf = typeof({2})), from the container: a provider's key is read by Levee for its registration alone and put only on the sends that reach the vendor, "
        + "so Development, which answers {2} itself, never asks for it; the container refuses it to anything else. "
        + "Fix: send it with the provider, services.AddLeveeProvider<{2}>(http => http.BaseAddress = <YourVendorUri>).AddLeveeKey(ProviderKey.Bearer<{1}>(key => key.<YourKey>)) (Header, Headers, Basic or Query where the vendor reads it there), "
        + "in place of a handler that reads it; take what else the code needs (an address, a limit) from the provider's settings record");

    public static readonly DiagnosticDescriptor MeterUndeclared = Rule(
        "LEVEE145", "A meter is declared by the adapter that reports it",
        "{0} reports the meter '{1}', which {0} doesn't declare, so nothing says its unit or whether it's recorded, and a report under another adapter's meter would count as that one. "
        + "Fix: declare it on {0}, [Meter(\"{1}\", \"<YourUnit>\")] (Recorded = true for a durable record), or report a meter {0} declares");

    public static readonly DiagnosticDescriptor MeterOutsideAdapter = Rule(
        "LEVEE145", "A meter is declared by the adapter that reports it",
        "{0} {1} in a {2} project, where no class declares a meter: usage is what a vendor counted, reported by the adapter that does the vendor's work. "
        + "Fix: report it in the Adapter (or Infrastructure) project's class that calls the vendor, taking IUsage and declaring [Meter(\"<your-area>.<your-meter>\", \"<YourUnit>\")]");

    public static readonly DiagnosticDescriptor MeterMalformed = Rule(
        "LEVEE145", "A meter is declared by the adapter that reports it",
        "{0} declares the meter '{1}' {2}. Fix: [Meter(\"<your-area>.<your-meter>\", \"<YourUnit>\")]: a name of lowercase words of letters, digits and underscores separated by dots (at most 128 characters), "
        + "a unit of printable ASCII without spaces (at most 32), each meter declared once on a class");

    public static readonly DiagnosticDescriptor ToolNameClash = Rule(
        "LEVEE103", "Operation names are unique",
        "{0} and {1} would both be the MCP tool {2}, each dot an underscore: {3} and {4}. Fix: rename the app's own so the two differ apart from where a dot and an underscore stand; a name is the wire contract, so keep the one clients already call");

    public static readonly DiagnosticDescriptor DestructiveUnfit = Rule(
        "LEVEE260", "A destructive operation is a write a person approves",
        "{0} declares Destructive and {1}. Fix: {2}");

    public static readonly DiagnosticDescriptor ReservedName = Rule(
        "LEVEE261", "Levee's own operations are named for Levee",
        "{0} is {1}, and an operation or access word beginning levee. (or an operation's beginning levee_, its MCP tool name) is a module of Levee's own's, so it would share a name or a consent with one. Fix: name it for the app's own area, [Operation(\"<your-area>.<your-verb>\", \"<your-access>\")]");

    public static readonly DiagnosticDescriptor ModuleOperationUnnamed = Rule(
        "LEVEE261", "Levee's own operations are named for Levee",
        "{0} is an operation of Levee's module {1}, {2}. Fix: name it levee.<module>.<verb>, its access word levee.<set>.read or levee.<set>.write, its MCP tool name (each dot an underscore) at most 64 characters");

    public static readonly DiagnosticDescriptor ExternalSchemeUndeclared = Rule(
        "LEVEE280", "A Host that adds an external sign-in scheme declares external logins",
        "{0} adds an external sign-in scheme, and the Host's sign-in declares no external logins, so no page offers it and a request it's asked for "
        + "would fail on its options (a client id never set): the Host refuses to start. "
        + "Fix: declare them where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.{1})), "
        + "or take the scheme out");

    public static readonly DiagnosticDescriptor KeptChange = Rule(
        "LEVEE290", "A kept answer is a read's",
        "{0} keeps its answer (Keeps = true) and acts as Acts.{1}: only a read's answer is the same when it's asked again, and a change kept would be done once and answered after as if done again. "
        + "Fix: where it changes nothing at the vendor, [ProviderAction(\"{2}\", Acts.Reads, Keeps = true)]; where it changes something, take Keeps = true off");

    public static readonly DiagnosticDescriptor KeptUndeclared = Rule(
        "LEVEE290", "A kept answer is a read's",
        "{0} sets {1} without Keeps = true, and {1} says only how a kept answer is kept: nothing is. Fix: add Keeps = true beside it, [ProviderAction(\"{2}\", Acts.Reads, Keeps = true)], or take {1} off");

    public static readonly DiagnosticDescriptor KeepForUnkept = Rule(
        "LEVEE291", "A kept answer's time is its reply's",
        "{0} keeps a reply with KeepFor outside the read of an action marked Keeps = true: nothing keeps it, and the time it names reads as if something did. "
        + "Fix: read it in the kept action's own send, [ProviderAction(\"<your-action>\", Acts.Reads, Keeps = true)] with vendor.SendAsync(<yourRequest>, static reply => reply.Read<YourRecord>().KeepFor(<yourTime>), ct); or answer without KeepFor");

    public static readonly DiagnosticDescriptor KeptWithoutTime = Rule(
        "LEVEE291", "A kept answer's time is its reply's",
        "{0} is marked Keeps = true, and no read of its says how long an answer is kept: nothing would be. "
        + "Fix: read its answer with KeepFor, vendor.SendAsync(<yourRequest>, static reply => reply.Read<YourRecord>().KeepFor(<yourTime>), ct), <yourTime> as long as the vendor's answer stays true; or take Keeps = true off");

    public static readonly DiagnosticDescriptor KeptReadNotStatic = Rule(
        "LEVEE291", "A kept answer's time is its reply's",
        "{0} keeps its answer, and its read isn't a static lambda in its send: an answer kept from one call's read is every later call's, so what the read took of one caller would be answered to the next, and a read written elsewhere isn't the action's own. "
        + "Fix: make the read a static lambda in the send, static reply => reply.Read<YourRecord>().KeepFor(<yourTime>), and map what's the caller's after SendAsync returns");

    public static readonly DiagnosticDescriptor KeptSecret = Rule(
        "LEVEE292", "A kept request carries no secret",
        "{0} keeps its answer, and its request carries {1}, a secret: the answer's key would be made of it. "
        + "Fix: send a secret only as the action's credential, WithCredential(ProviderCredential.Header(<yourConnection>.<YourKey>, \"<Your-Key-Header>\", k => k.<YourSecret>)); or take Keeps = true off");

    public static readonly DiagnosticDescriptor EndUnfit = Rule(
        "LEVEE293", "A partition is ended by its own write",
        "{0} ends its partition (EndsPartition = true) and {1}. Fix: {2}");

    /// <summary>Every rule's id, for LEVEE006's check of what the build configuration weakens.</summary>
    public static readonly string[] Ids =
    [
        "LEVEE001", "LEVEE002", "LEVEE003", "LEVEE004", "LEVEE005", "LEVEE006", "LEVEE007", "LEVEE008", "LEVEE009",
        "LEVEE010", "LEVEE011", "LEVEE012", "LEVEE013", "LEVEE014", "LEVEE015", "LEVEE016", "LEVEE017", "LEVEE018", "LEVEE019", "LEVEE020",
        "LEVEE021", "LEVEE022", "LEVEE023", "LEVEE025", "LEVEE026", "LEVEE027", "LEVEE028", "LEVEE029", "LEVEE030",
        "LEVEE031", "LEVEE032", "LEVEE033", "LEVEE034", "LEVEE035", "LEVEE036", "LEVEE037", "LEVEE038", "LEVEE039", "LEVEE040", "LEVEE041",
        "LEVEE042", "LEVEE043", "LEVEE044", "LEVEE045",
        "LEVEE101", "LEVEE102", "LEVEE103", "LEVEE104", "LEVEE105", "LEVEE106", "LEVEE107", "LEVEE108", "LEVEE109", "LEVEE110", "LEVEE111",
        "LEVEE112", "LEVEE113", "LEVEE114", "LEVEE115", "LEVEE116", "LEVEE117", "LEVEE118", "LEVEE119", "LEVEE120", "LEVEE121", "LEVEE122",
        "LEVEE123",
        "LEVEE124", "LEVEE125", "LEVEE126", "LEVEE127", "LEVEE128", "LEVEE129", "LEVEE130", "LEVEE131",
        "LEVEE142", "LEVEE143", "LEVEE144", "LEVEE145",
        "LEVEE150", "LEVEE151",
        "LEVEE152", "LEVEE153",
        "LEVEE154",
        "LEVEE158",
        "LEVEE162",
        "LEVEE178",
        "LEVEE179",
        "LEVEE180",
        "LEVEE185", "LEVEE186",
        "LEVEE188", "LEVEE189",
        "LEVEE193", "LEVEE194",
        "LEVEE196", "LEVEE197", "LEVEE198",
        "LEVEE205", "LEVEE206", "LEVEE207",
        "LEVEE208", "LEVEE209", "LEVEE210", "LEVEE211", "LEVEE212", "LEVEE213",
        "LEVEE215", "LEVEE216",
        "LEVEE235",
        "LEVEE240",
        "LEVEE250", "LEVEE251", "LEVEE252", "LEVEE253", "LEVEE254",
        "LEVEE260", "LEVEE261",
        "LEVEE270",
        "LEVEE280",
        "LEVEE290", "LEVEE291", "LEVEE292", "LEVEE293",
    ];
}
