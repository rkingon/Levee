# Levee's rules

Every rule is an error. Each section is what `dotnet levee explain <id>` prints: why the rule exists, the shape it
refuses, and the conventional shape to write instead.

## LEVEE001: Every Levee project declares its role

The role decides what a project may reference and which rules apply to its code. Without one, none of them can.

```xml
<!-- Right: the layer the project is -->
<PropertyGroup>
  <LeveeRole>Application</LeveeRole>
</PropertyGroup>
```

Kernel holds ids and values every layer shares; Contracts, the operations and views clients see; Domain, aggregates;
Application, handlers and ports; Adapter, ports' implementations; Infrastructure, plumbing adapters share; Composition, the wiring hosts share; Host, a process;
Client, a consumer over the wire; Web, a process serving pages, which reaches the platform through `Levee.Client`; Tool, a process run as the database's owner (migrations, role bootstrap); Projection, the app's own public API (typed routes, a webhook), which maps HTTP onto
operations and sends them through the `Dispatcher`; UnitTest, PipelineTest and BrowserTest, tests, each a project of its
own by what it needs (pure code, an operation on Postgres, a page in a browser: LEVEE193, LEVEE194); TestSupport, what
several test projects share.

A project still declaring the one `Test` role it had before 0.15.0 is told what it was split into, before its build
compiles, where a `Levee.Testing` reference would otherwise be refused first.

## LEVEE002: A role references only what it may

Dependencies point inward: Domain knows nothing of Application, Application nothing of its adapters, a Host nothing it
doesn't compose. A reference outward lets the core depend on a detail.

What each role may reference is [the roles reference](reference/roles.md), generated from the analyzer's own role graph
(`Roles.Allowed`), so it's the graph the build holds.

The Host side of a module of Levee's own (its endpoints, its authentication, its middleware, a package declaring
`[assembly: LeveeModuleHost("<module>")]`) is a Host's to serve, as a module's Host part is: only a Host references it,
and a Tool, for the module's owner verbs. A Composition, an Adapter or any project several processes share would carry it
into a worker that serves none of it.

A Tool may carry a Projection or a Client among its references, through the Composition it registers from: a Composition
that maps the app's public API is still the Tool's to reference. What the Tool names of a Projection's or a Client's
(a type, a `Map` extension, a value of theirs) is what's refused, since a Tool drives the application in-process and
neither serves its public API nor calls it over the wire. So a Composition's registration (its extension on
`IServiceCollection`) and its mapping are separate extensions, and a Tool calls the registration alone. That last part is
the convention, not the rule: LEVEE002 holds what the Tool's own code names, and a Composition method that maps the
Projection on the Tool's behalf (a `MapApp` the Tool calls) names it in a body the Tool's build can't read, so it isn't refused.

Two of Levee's packages are held by role too: `Levee.Http` only where a vendor is reached or composed (an Adapter,
Infrastructure, what composes them, tests), and `Levee.Testing` only in a pipeline or browser test or what tests share
(`PipelineTest`, `BrowserTest`, `TestSupport`; a unit test is LEVEE193's), since it runs
code as an operation's handler would without the pipeline that holds one (`AdapterOperation`).

An Adapter may reference a module's Adapters, one that declares a model (`[ModuleModel]`, LEVEE185): the app's context
maps it ([Postgres](postgres.md#a-modules-tables)), through the mapping the build generates. It names nothing of them
itself, a type, a member or a value of theirs: adapters still never depend on each other, and what the app needs of the
module is a port it composes. An Adapter referencing one that declares no model is refused as before.

Every project an app builds declares a role, so none sits outside these rules: a project without Levee that another
references fails the build. Code several adapters share (a vendor transport, `DelegatingHandler`s) is Infrastructure.

Levee's own packages are held the same way. `Levee.Http`, the provider client, is referenced by an Adapter or an
Infrastructure project, and seen by what composes them (Composition, a Host, a Tool, tests): a Kernel, Contracts, Domain,
Application, Client, Web or Projection project that references it fails the build, since a vendor is reached by an adapter,
behind a port. `Levee.Testing` is a test's alone.

A Web is a process serving pages, beside Client: it references Kernel, Contracts, Client and other Web projects (an
app's webs share their plumbing through a Web project of its own), and only a test or another web references it. It sees no
Application, Domain or adapter, so it holds no logic of theirs: what a page shows, the platform answered, through
`Levee.Client`. Nor does it reference `Levee.AspNetCore` or `Levee.Mcp`: they project the catalog (`/ops`, MCP) through
an in-process `Dispatcher`, so a process that references them holds the platform, and is a Host. The packages a web may
reference beside these are LEVEE008's.

Wrong: Application references the Postgres adapter to use its `DbContext`. Right: Application declares a port
(`INotes`), the adapter implements it, and composition binds it. Wrong: two adapters share code by referencing each other.
Right: what they share is Kernel (values) or a port both serve. Wrong: a Web references Application to call a handler, or
`Levee.AspNetCore` to serve the operations beside its pages. Right: it sends the operation through the `LeveeClient`
(LEVEE012 has the shape), and the process that serves `/ops` or MCP is a Host.

## LEVEE003: Time comes from TimeProvider

Reading the wall clock makes code untestable and gives one operation several "nows".

```csharp
// Wrong
var due = DateTimeOffset.UtcNow.AddDays(30);

// Wrong: a handler with a clock of its own, the wall clock in production
internal sealed class AnnotateHandler(TimeProvider time) : IOperationHandler<Annotate, Annotated> { ... time.GetUtcNow() ... }

// Right, in a handler: the operation's one time, at Postgres's precision
var due = context.Now.AddDays(30);

// Right, in an adapter or a process
internal sealed class Lease(TimeProvider time) : ILease { DateTimeOffset Now => time.GetUtcNow(); }
```

A handler (`IOperationHandler`, `ISubscriptionHandler`) holds no clock: a `TimeProvider` or NodaTime `IClock` as its
constructor's parameter, a field or a property is refused, wrapped or not. So is a port that tells the time (an interface
or a delegate answering a date or time at once without being handed one: `ITime.Current()`, `Func<DateTime>`,
`IBusinessCalendar.Today(timeZone)`): whatever it wraps, it's the wall clock in production. A time worked out from
another is handed it (`calendar.NextBusinessDay(context.Now)`); a vendor's is awaited. In Application only a process
holds a clock: a helper the handlers share takes the time as an argument, `Deadlines.Due(context.Now)`. An operation's handler reads
`OperationContext.Now`; a subscription's handler reads time through the operations it sends, each with its own.

`Guid.CreateVersion7()` reads the clock too. In a handler, `context.NewId()` is the id: a UUIDv7 at the operation's time,
and later than every id the operation made before it, which `Guid.CreateVersion7(context.Now)` isn't (every id in one
operation shares its one time, so their order would be random). Elsewhere, pass the time.

Only Composition, a Host, a Tool or a Web (which composes its own process) uses `TimeProvider.System`; tests register a `FakeTimeProvider`. NodaTime is held the
same way: its `SystemClock.Instance` is registered as the `IClock` where the app composes, and everything else takes the
`IClock` through its constructor. `Microsoft.VisualBasic.DateAndTime`'s `Now`, `Today`, `TimeOfDay`, `Timer`, `DateString`
and `TimeString` are the wall clock, like `DateTime.Now`.

## LEVEE004: Only the dispatcher saves and commits

One operation is one transaction, committed once, after the handler and the audit. A `SaveChanges` or a transaction
of your own commits half an operation, or commits what the audit never saw. A test project is exempt: its SQL sets
what row-level security trusts to prove a policy holds, as the app's role.

Wrong:

<!-- snippet: levee004-wrong -->
```csharp
public async Task AddAsync(Note note, CancellationToken ct)
{
    db.Notes.Add(note);
    await db.SaveChangesAsync(ct);
}
```
<!-- end-snippet -->

Right: change state and return; the dispatcher commits, or rolls back on an error. Where a later query in the same
operation must see the insert, flush it, which sends it inside the open transaction without committing:

<!-- snippet: levee004-right -->
```csharp
internal sealed class EfNotes(AppDbContext db, IFlush flush) : INotes
{
    public async Task AddAsync(Note note, CancellationToken ct)
    {
        db.Notes.Add(note);
        await flush.FlushAsync(ct);
    }
}
```
<!-- end-snippet -->

Raw SQL is held to the same rule: a constant or interpolated statement that begins, commits, rolls back or shapes a
transaction (`ExecuteSqlRaw("commit; begin")`, a command's `CommandText`) is refused, and so is `TransactionScope` and a
savepoint. So is SQL that sets `levee.scope`, `levee.platform` or `levee.parent`, the settings row-level security trusts, or the caller a job is held to (`levee.subject`, `levee.system`, `levee.caller_scope`, `levee.caller_holder`), however it's
spelled (`set_config`, `SET`, an update of `pg_settings`): set by code of the app's, they'd move the operation into another
tenant's rows. Only the unit of work sets them, and only it calls the idempotency key functions (`levee_idempotency_*`),
`levee_audit_write` and what pins or holds a parent (`levee_scope_parent_pin*`, `levee_scope_parent_hold`), only
`IPartitionClaims` claims across a parent's partitions (`levee_partition_claim`, `levee_partition_route`), and only Levee's
jobs record a job's end (`levee_job_end_*`, in a transaction they mark with `levee.job_end`): a platform operation's SQL
could otherwise end a job before it runs, or refuse its discard, and the database refuses it too. Only Levee's inbox keeps
and settles a vendor's delivery (`levee_inbound_*`, in a transaction it marks with `levee.inbound`): the app's SQL could
otherwise accept one no signature verified, or settle one unprocessed. Only Levee's provider client records a billed send,
marks an effect done once and keeps an OAuth grant's tokens (`levee_billed_send_*`, `levee_once_*`, `levee_oauth_*`): the
app's SQL could otherwise end another holder's send, or disconnect its grant, by its id. Only `IMemberships` and `IInvitations` change a
membership or an invitation, a partition's or a parent's (`levee_membership_*`, `levee_invitation_*`,
`levee_parent_membership_*`, `levee_parent_invitation_*`): the app's SQL could otherwise grant a role no declaration names,
pass a top role of its own past the last owner's hold, or accept an invitation for an address its caller never verified.
Only `IWebhooks` and Levee's webhooks job reach a tenant's webhooks (`levee_webhook_*`): the app's SQL could otherwise claim,
open or settle a tenant's delivery.
Only `IApiKeys` and `IRegisteredClients` issue, list and revoke a key or a client (`levee_api_key_*`,
`levee_registered_client_*`): the app's SQL could otherwise issue one beyond the words its caller holds.
Only Levee.Identity asks for, approves and spends a staff member's approval of a destructive call (`levee_staff_approval_*`):
the app's SQL could otherwise spend one on a write whose handler never ran.
Only the unit of work and `IMemberships` fence and end a partition (`levee_partition_fence`, `levee_partition_end*`), and only
`ICallerAccount` ends an account (`levee_subject_end`, `levee_identity_account_end`): the app's SQL could otherwise end a
partition no write declared, hold one from its ending, or end an account its person never asked to end.
Only Levee's admin operations reach staff's administration of what runs (`levee.admin`, and the functions that read it,
`levee_*admin_*`, at any table prefix): a platform operation's SQL could otherwise retry or cancel any tenant's job, or
replay any tenant's delivery, and the database refuses it too.
SQL that does (text that begins as a statement does, `select`, `with`, a write (`insert`, `update`, `delete`, `merge`), a `DO` block or a `VALUES`, wherever it's written) is
refused; a message that names one, even as a call, is fine. A setting's bare name is allowed only where it's read: passed with SQL
that reads it (`current_setting`) and sets nothing, or held in a `const` or a local used only that way. Anywhere else (a
`static readonly` field, a parameter's value, a format string's argument) it's refused. An EF migration's SQL is the
owner's, run at migrate and never inside an operation, so it may write the audit (a backfill from an old one): the SQL
written inline as an argument to the `MigrationBuilder` (`migrationBuilder.Sql(...)`, a column's `defaultValueSql`) in a
`Migration` subclass. The rest of the migration class (a helper method, a constant, a local holding the SQL) is held like
any other code.

```csharp
// Wrong: a migration's helper, callable from anywhere
public static string Backfill() => "select levee_audit_write(...)";

// Right: handed to the builder where it's written
protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("select levee_audit_write(...)");
```

To undo, return an error: the dispatcher rolls back. A refusal that must be recorded is a domain outcome in the
result, not an error.

## LEVEE005: No service location outside hosts

`GetService` hides a dependency from the constructor, from tests and from the generated composition's check that
every port is bound.

```csharp
// Wrong
var gateway = provider.GetRequiredService<IPayments>();

// Right
internal sealed class PayHandler(IPayments payments) : IOperationHandler<Pay, Receipt> { ... }
```

EF's accessor (`db.GetService<T>()`) is the same, and more: it reaches the context's internal services, its connection
among them, so outside a Tool it's LEVEE018 too.

`IKeyedServiceProvider` and `ActivatorUtilities` are service location by another name, and so is reflecting on what
locates (`typeof(IServiceProvider).GetMethod("GetService").Invoke(...)`, the DI extension classes, `ActivatorUtilities`),
seen as LEVEE020 sees reflection into Levee's own types. To choose an adapter by
configuration, declare `[Port(SelectedBy = "Providers:Payments")]`. To choose one at run
time by name (per tenant, per request), declare `[Port(Many = true)]`, name the adapters, and take `IAdapters<TPort>`.

## LEVEE006: Levee rules are suppressed only with a reason

A rule weakened for a whole project is a rule nobody knows is off. The fix is the code. A suppression is migration debt,
and builds only where the app says it's migrating (`<LeveeAllowSuppressions>true</LeveeAllowSuppressions>`, in the
project or `Directory.Build.props`, where it shows in review): at that line, with the reason beside it, it lets the app
build while it moves onto Levee a piece at a time,

```csharp
#pragma warning disable LEVEE012 // the generated client's only I/O is this stream, owned by the SDK
```

but `dotnet levee check` lists every one, with its reason, and fails until none is left. Code that can't follow a rule
because Levee has no way to say what it needs is a gap in Levee: report it, and keep the suppression only until Levee
closes it.

`NoWarn`, rulesets, `.editorconfig` or global config severities (per rule, for Levee's category, or for every analyzer at
once), assembly-wide `[SuppressMessage]`, a bare `#pragma warning disable`, turning analyzers off (`RunAnalyzers`,
`RunAnalyzersDuringBuild`), a global config setting what the analyzers read from MSBuild (`build_property.LeveeRole`), and
a test role (UnitTest, PipelineTest, BrowserTest) on a project that doesn't set `IsTestProject` and reference a test
framework are refused. So is a
TestSupport role on a test project or an executable: TestSupport is held to no code rule because only tests reference it,
and nothing references a process, so it's a library (a fixture library references `xunit.v3.extensibility.core`, not
`xunit.v3`, which makes an executable). `dotnet levee check` compiles once without analyzers, recognised by a token it
puts in its own environment.

A file marked `// <auto-generated/>` is held to the rules like any other. The one exemption is .NET's own source
generators' output (the regex generator's is a bare `#pragma warning disable`), recognised by the path the compiler gives
it: the generator's assembly, then its generator type, then the file
(`obj/Debug/net10.0/System.Text.RegularExpressions.Generator/System.Text.RegularExpressions.Generator.RegexGenerator/RegexGenerator.g.cs`),
so a directory of the app's own named like a generator isn't exempt. LEVEE006 itself is never suppressed.

## LEVEE007: Aggregates change only through their own methods

An aggregate root guards its invariants. A public setter or a mutable collection lets anyone skip them, whether it's
declared on the root or on a class the root derives from; a type deriving `List<T>` or implementing a writable collection
interface is a mutable collection. So does one on a part the root hands out (a child row in the list it shows, a value it
holds): a part is a class with no public setter, or a record whose members are its parameters.

```csharp
// Wrong
public sealed class Invoice : IAggregateRoot
{
    public InvoiceStatus Status { get; set; }
    public List<Line> Lines { get; } = [];
}

// Right: each line a row of its own table, so the database holds one line per SKU (a unique index)
public sealed class Line
{
    internal Line(Guid id, InvoiceId invoiceId, Guid tenantId, string sku, int units) { ... }
    public Guid Id { get; private set; }
    public InvoiceId InvoiceId { get; private set; }
    public Guid TenantId { get; private set; }   // the invoice's scope, set as the invoice adds the line
    public string Sku { get; private set; }
    public int Units { get; private set; }
}
public sealed class Invoice : IAggregateRoot
{
    private readonly List<Line> _lines = [];
    public InvoiceStatus Status { get; private set; }
    public IReadOnlyList<Line> Lines => _lines;

    public Result<Line> Add(Guid id, string sku, int units)
    {
        if (Status != InvoiceStatus.Open) return Error.Conflict("invoice.closed", "A closed invoice takes no lines.");
        var line = new Line(id, Id, TenantId, sku, units);
        _lines.Add(line);
        return line;
    }
}
```

The line is an entity on a table of its own, `HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).IsRequired()`,
its table isolated as the invoice's and held to its scope (`HoldChildToRoot`). Any change to a line is written as a write
of the invoice's row, so the invoice's version covers it; a value with no constraint of its own (an address) is a record
on the root's row, a complex type. [aggregates.md](aggregates.md) has the mapping, each concurrency case, what's
refused at start and as a save runs, and the bypasses: a set-based write of a child table is refused, and raw SQL runs
past every version. Write aggregates through their roots.

## LEVEE008: The core and a web reference only the packages they may

Kernel, Contracts, Domain and Application are the core: what the app is, not how it runs. A package there drags I/O,
a vendor or a framework into it.

Wrong: Application references `Microsoft.Extensions.Caching.Memory`, an HTTP client SDK, or `Microsoft.Extensions.Hosting`.
Right: Application declares a port for what it needs (`IPlanCache`, `IPayments`), an Adapter implements it with the
package, and a hosted service or loop lives in Composition or the Host, sending operations through the `Dispatcher` as a
principal it makes there (an adapter can neither make nor hold one: LEVEE021).

Configuration isn't the core's either: a settings record (`[Settings("Section")]`), which the generated registration binds, is
what Application takes ([LEVEE120](#levee120-settings-are-a-record-the-apps-composition-binds)).

Only a pure library of values and functions (no I/O, caching, clients or framework) is allowed by name. Frameworks
can't be: an entry naming `Microsoft.Extensions.*` (the abstractions are already allowed), ASP.NET Core, EF Core,
`Microsoft.Data.*`, Npgsql or Levee's own packages, or a wildcard wide enough to cover one, fails the build.

```xml
<LeveeAllowedReferences>NodaTime;Vogen*</LeveeAllowedReferences>
```

A Web is held the same way, to what serving pages takes: the BCL, ASP.NET Core's shared framework and what it brings
(`Microsoft.AspNetCore.*`, all of `Microsoft.Extensions.*`, `Microsoft.JSInterop`, `Microsoft.Net.Http.Headers`, the
token libraries its sign-in handlers bring, `Microsoft.IdentityModel.*`, and the BCL's out-of-band packages they take,
`Microsoft.Bcl.*`), `Levee`, `Levee.Client`, `Levee.Web`, and `OpenTelemetry*`, since a process exports its own telemetry. A vendor's SDK in a web calls the vendor from the server,
around every operation: what it does is no operation's, authorized, scoped or audited. EF Core, Npgsql,
`Microsoft.Data.*`, `System.Data.SqlClient`, Dapper, Oxbow, `Levee.EntityFrameworkCore` and `Levee.Oxbow` are named
apart, so the build says they reach the database or the queue.

Wrong: a Web references `Stripe.net` to create a checkout session, or Npgsql to read a table. Right: Application declares
a port (`IPayments`), an Adapter implements it with the SDK, and the web sends the operation whose handler takes it
through the `LeveeClient`. A browser script (Stripe.js) is the page's, outside this rule: it runs in the browser, not the
web's process.

A pure library of values and functions (Markdig, Humanizer) is allowed by name, as in the core. A web's entry may not
admit what reaches the data, a vendor or the dispatcher: an entry naming EF Core, Npgsql, `Microsoft.Data.*`, Dapper,
Oxbow, `Levee.Http`, `Levee.AspNetCore`, `Levee.Mcp`, `Levee.EntityFrameworkCore`, `Levee.Oxbow` or `Levee.Testing`, or
a wildcard wide enough to cover one, fails the build. So does Polly: a retry of its own around the `LeveeClient` sends a
write again outside the idempotency key the client keeps across its own retries (`LeveeClientOptions.Retries`).

```xml
<LeveeAllowedReferences>Markdig;Humanizer*</LeveeAllowedReferences>
```

## LEVEE009: Everything that uses Levee is built with its analyzers

A project with a role whose build has no Levee analyzers fails there; one referencing an assembly built without them fails
too.

A project built with `ExcludeAssets="analyzers"` on Levee compiles with none of these rules and none of the generated
registration. Reference Levee plainly.

## LEVEE010: Ports are declared in Application

A port is what the application needs from outside, so it lives with the application: named for the need
(`IShippingRates`), not for the vendor or the transport (`IAcmeClient`, `IS3Reader`).

```csharp
// Application
[Port(SelectedBy = "Providers:ShippingRates")]
public interface IShippingRates { Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct); }
```

A repository is a port too: `IRepository<T>` for an aggregate root, declared in Application.

## LEVEE011: Adapters implement ports, in Adapter projects

An adapter is the only place a port meets the outside, and the only thing an Adapter project offers the application.

```csharp
// Adapters
[Adapter("s3")]
internal sealed class S3ShippingRates(IAmazonS3 s3) : IShippingRates { ... }
```

Wrong: Application implements its own port (that's not a port; drop `[Port]`). Wrong: an adapter implements an
interface of Application's, Domain's, Kernel's or Contracts' that isn't a port: whoever holds that interface drives the
adapter around the dispatcher. Mark it `[Port]` in Application if the application needs it; work run as the database's
owner (a migrator, a role bootstrap) is a Tool's, which references the adapter directly.

## LEVEE012: The core and a web do no I/O of their own

Kernel, Contracts, Domain and Application do no I/O: no HTTP, sockets, files, databases, processes, console or
environment. I/O there can't be swapped, simulated or tested without the world.

```csharp
// Wrong, in a handler
var json = await File.ReadAllTextAsync("rates.json", ct);

// Right: Application declares IRates; an Adapter reads the file (or S3, or a vendor), chosen by setting
internal sealed class QuoteHandler(IRates rates) : IOperationHandler<Quote, QuoteView> { ... }
```

Levee's own ports reach the database or the queue (`IJobs`, `IFlush`, `IChangeSignals`, `IAggregateHistory`,
`IBilledSends`, the `Dispatcher`, a process's `ProcessContext`), so they're Application's alone, whether named, extended by an interface of
anyone's, or called through one: a Domain type that takes one decides an invariant from what its caller's scope happens
to hold. The handler takes the port and hands the aggregate what it read; a process sends from its own `RunAsync`, which
is handed its `ProcessContext`. A name read for its text (`nameof`) is none.

```csharp
// Wrong, in Domain
public bool CanClose(IAggregateHistory history) { ... }

// Right: the handler reads, the aggregate decides from a value
var changes = await history.OfAsync(order.Id, ct);
order.Close(changes.Count, context.Now);
```

Naming an exception or an enum from an I/O namespace isn't I/O, nor is a doc comment's `cref`, nor a value like
`HttpMethod` or a header value. A reader, writer or document given a path (`new StreamReader("x")`, `XDocument.Load("x")`), a
temporary file, and a member named without its type (`using static System.IO.File`) are.

A Web isn't the core: it composes its own process, and its console and environment are its own. But what a page shows
comes from the platform, so a web does no I/O of its own either: no HTTP of its own, sockets, files, databases or
processes. A web that fetches or reads for itself shows what no operation authorized, scoped or audited, and can't be
tested without the world.

Wrong, in a Web:

<!-- snippet: levee012-web-wrong -->
```csharp
public Task<PlayerView?> ShowAsync(Guid id, CancellationToken ct) =>
    http.CreateClient("platform").GetFromJsonAsync<PlayerView>($"/players/{id}", ct);
```
<!-- end-snippet -->

Right: it sends the operation through `Levee.Client`, registered with the web's catalog (every Contracts project it
references, [LEVEE188](#levee188-a-webs-client-sends-every-contracts-catalog-it-references)), the signed-in user's
credentials forwarded by a handler, so the platform makes the caller:

<!-- snippet: web-client -->
```csharp
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
```
<!-- end-snippet -->

<!-- snippet: web-send -->
```csharp
// What a page shows, the platform answered: the web reads nothing of its own.
app.MapGet("/players/{id:guid}", async (Guid id, LeveeClient platform, CancellationToken ct) =>
    await platform.SendAsync(new GetPlayer(id), ct) is { IsSuccess: true } player ? Results.Text(player.Value.Name) : Results.NotFound());
```
<!-- end-snippet -->

What sends HTTP is held by its type, however it's come by (`HttpClient`, `HttpMessageInvoker`, `IHttpClientFactory`,
the older `WebClient` and `WebRequest`, a field or a parameter of one): only the `HttpClient` the `LeveeClient`'s
registration hands its `configure` may be set. A `DelegatingHandler` added to that registration is the web's: it's handed
each request, and sends nothing of its own. A file the web serves as it is (a stylesheet, an image) is the framework's
to read (`MapStaticAssets`); one whose content is the app's is the platform's, read by an adapter behind a port.

Data protection's key ring is the framework's too: its keys protect the web's own antiforgery tokens and cookies, not
the app's data, so no operation or port is there to hold it. The directory and the certificate a web hands
`IDataProtectionBuilder`'s `PersistKeysTo*`, `ProtectKeysWith*` and `UnprotectKeysWithAnyCertificate` (`new DirectoryInfo(...)`,
`X509CertificateLoader.Load...FromFile(...)`) are its own to make, in the call's arguments; anything else read there, or
beside it, is still held:

<!-- snippet: web-key-ring -->
```csharp
// The key ring is the framework's own state (antiforgery, cookies), not the app's: the web keeps it itself.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["Keys:Directory"]!))
    .ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(builder.Configuration["Keys:Certificate"]!, builder.Configuration["Keys:Password"]));
```
<!-- end-snippet -->

## LEVEE013: The Host reaches the application only through the dispatcher

A Host is a process: it composes and drives. Calling a handler or a domain type directly skips authorization, scope,
the unit of work and the audit.

```csharp
// Wrong
var notes = app.Services.GetRequiredService<INotes>();

// Right
var result = await dispatcher.SendAsync(new CreateNote(id, tenant, text), principal, ct);
```

Wiring that needs Application's types moves into Composition. A Host may name an adapter to register it; calling one
(a store, a migrator) drives it around the pipeline, so that's refused too: migrations are a Tool's. A delegate to an Application method
(`Func<int> f = Rules.Decide`) is a call all the same.

An app `dotnet levee new` made without `--composition` registers everything in the Host's `Program.cs`, and some wiring
can't stay there: a connection's source (`ConnectFrom`) names the Domain root the connection is kept in. Nothing adds a
Composition project after `new`, so the app adds it as `new --composition` writes it:

1. **The project:** `src/<YourApp>.Composition/<YourApp>.Composition.csproj`, `<LeveeRole>Composition</LeveeRole>`,
   referencing the Adapters project (and the Projection, where the app has one), `Levee.Oxbow` where the app works jobs,
   and `<InternalsVisibleTo Include="<YourApp>.Host" />` and the tests' beside it; listed in the solution.
2. **The registration:** a public static class holding `Add<YourApp>(this IServiceCollection services, IConfiguration
   configuration, IHostEnvironment environment)`, with what `Program.cs` registers (the data source, `AddLeveeOperations`,
   `AddLeveePostgres`, `AddLeveeOxbow`, the access policy and its principals, internal there) and the wiring that needs the
   Domain.
3. **The Host:** references the Composition project in place of Adapters, and calls
   `builder.Services.Add<YourApp>(builder.Configuration, builder.Environment)`; its `Authentication` stays, the principals
   it makes now Composition's.
4. **The tests:** `AccessPolicyTests` and the rest name the policy's namespace, Composition's.

## LEVEE014: Composition exposes only registration

Composition's public surface is what hosts call to wire the app: extension methods on `IServiceCollection` or an
endpoint builder. Anything else public would let a Host reach the application around the dispatcher.

```csharp
// Right
public static class AppComposition
{
    public static IServiceCollection AddApp(this IServiceCollection services, IConfiguration configuration) { ... }
}
```

Their signatures take and return only framework, Kernel and Contracts types. Everything else is internal.

## LEVEE015: Composition wires the application, never drives it

Composition constructs, binds and registers. Calling into the application from there (seeding, warming, a startup
task) skips the pipeline: send an operation through the `Dispatcher` instead, as the app's own principal. A delegate to
an Application method (a method group handed to a registration, a loop or a timer) is a call all the same.

An adapter's own setup is the exception: what it needs beyond its ports (its options, a typed provider client, a
vendor's SDK) is one `IServiceCollection` extension in its Adapter project, and Composition calls it. Nothing else of an adapter's is
called from Composition, so its options are parsed inside that extension, not by Composition. The extension has the
registration's shape: it returns the `IServiceCollection` (or nothing), and Composition calls it to register, as a
statement, chained into the next registration, or returned from its own; one called for a value (a count, a client it
builds) is the adapter's logic run from Composition, and is refused.

An app whose Host composes itself has no Composition to call it from, and a Host calls nothing of an adapter's
(LEVEE013): there, and wherever else, the setup is marked `[AdapterSetup]` and its project's generated registration calls
it (LEVEE118).

```csharp
// Adapter
public static class ZipCodeApi
{
    public static IServiceCollection AddZipCodeApi(this IServiceCollection services, IConfiguration configuration) =>
        services.Configure<ZipCodeApiOptions>(configuration.GetSection("ZipCodeApi"));
}

// Composition
services.AddZipCodeApi(configuration);

// Wrong: an adapter's calculation, run from Composition
var limit = services.ZipCodeQuota(configuration);
```

## LEVEE016: Application is reached only through operations

An Application class that implements an interface from Kernel, Contracts or a package (a vendor's `IHealthCheck`, a
library's callback) is handed to whatever holds that interface: a gateway, a Host, Composition, the package itself. They call it directly, and the dispatcher never sees the call: no authorization, scope,
unit of work or audit.

```csharp
// Wrong: Application
internal sealed class JobBroker : IWorkDesk { public Task<Job?> NextAsync(...) { ... } }

// Right: the logic is a handler; Composition implements the shared interface by dispatching, as a principal it makes
[Operation("work.next", "runtime", Internal = true, Platform = true, ...)]
public sealed record NextJob(...) : IOperation<Job?>;

internal sealed class DispatchedDesk(Dispatcher dispatcher) : IWorkDesk
{
    private static readonly SystemPrincipal Runtime = new("runtime");

    public async Task<Job?> NextAsync(...) => (await dispatcher.SendAsync(new NextJob(...), Runtime, ct)).Value;
}
```

A shared base class (Kernel's or Contracts') with anything to override, abstract or virtual, public or protected, is a
way in the same: whatever holds the base calls the override, directly or through a template method. Deriving from one is
refused, except for value semantics (`Equals`, `GetHashCode`, `ToString`, `CompareTo`, a value object's
`GetEqualityComponents`) and a record's own. A package's base class isn't checked.

Application implements Levee's interfaces (handlers), its own ports' contracts and Domain's, never the shared ones. Domain
is held the same way, structs as much as classes. An operation is exempt: a shared marker on a message is data.

## LEVEE017: A Tool is a process

A Tool runs as the database's owner before the app exists: migrations, the role bootstrap. It may own its transaction
(LEVEE004 doesn't hold it) because nothing else runs it: nothing that ships references a Tool, and it's built as an
executable. A pipeline test may reference it, to run a verb of its own in process against the test's database, as a
deploy runs it ([Testing](testing.md#a-tools-verb-tested)); so may a browser test and TestSupport, which ship nowhere.

```xml
<PropertyGroup>
  <LeveeRole>Tool</LeveeRole>
  <OutputType>Exe</OutputType>
</PropertyGroup>
```

Every other rule holds: it drives the application only through the dispatcher, like a Host. Its owner work runs Levee's
own definitions, `LeveeSchema` and `LeveeJobsSchema` (Levee.Oxbow), never SQL `dotnet levee db` printed once
([Postgres](postgres.md#setup-as-the-owner)). Row-level security binds the owner too, since Levee forces it, so a
bootstrap write (the first operator) holds its own transaction across scopes with `LeveeOwner.AcrossScopesAsync`
([Postgres](postgres.md#outside-an-operation)).

## LEVEE018: Data is reached only through the operation's unit of work

A connection of its own (`new NpgsqlConnection`, a `DbDataSource`'s, an `IDbContextFactory`'s context, a design-time
factory's `CreateDbContext`, which is `dotnet ef`'s to call, `new` on a context, the context's own connection through
`GetDbConnection`, EF's accessor to its internal services, `GetService<T>`, or a connection or data source the container
hands over, to a constructor, a minimal API handler's parameter (a lambda or a method group passed to a `Map*` call), an
action's parameter, or an injected property) is outside the operation's
transaction, or can be: not read-only when the operation declares only reads, not rolled back with it, not audited, and
free to set its own scope.

```csharp
// Wrong, in an adapter
await using var connection = await dataSource.OpenConnectionAsync(ct);

// Right: the context the unit of work holds, and its own SQL, in the operation's transaction
internal sealed class Ledger(AppDbContext db) : ILedger
{
    public Task<List<Balance>> BalancesAsync(CancellationToken ct) =>
        db.Database.SqlQuery<Balance>($"select account, sum(amount) as total from entries group by account").ToListAsync(ct);
}
```

SQL has one path: the context's own `Database.SqlQuery` and `ExecuteSql`, in the unit of work's transaction, held to the
raw SQL rules of LEVEE004. A set-based write (raw SQL, `ExecuteUpdate`) runs past the change tracker: it's rolled back
and audited with the operation, but an update of a root's table isn't held to the version a caller saw
(`IVersionedOperation`); a change that must be is the aggregate's own method, saved through its repository. The
operation's connection is Levee's alone: Oxbow's inserts join it through `IOxbowTransactionAccessor`, which is Oxbow's
to read, so the app's code reading its `Current` fails the build (a job is enqueued through `IJobs`),
and a connection an app's type takes is one of its own, a record's too. Hearing what changed (Postgres `LISTEN`) is Levee's own connection's: raise with `IChangeSignals.RaiseAsync`
in the operation, and watch with `IChangeSignals.WatchAsync` in a subscription. A record that must survive the operation rolling back (an attempt kept when what it tried fails) is an internal
operation a Composition class sends as the system, behind an interface the handler takes
([Operations](operations.md#a-record-that-outlives-its-operations-rollback)); a billed vendor send's is Levee's. Work as
the database's owner is a Tool's, `LeveeOwner.Run` around its context and `LeveeOwner.AcrossScopesAsync` for a write
across scopes, each refused anywhere else; Composition and a Host may resolve the data source
to configure the context with.

Oxbow's client (`IOxbowClient`, `IOxbowNpgsqlClient`) is the queue's own, on the jobs role's data source: it reads,
cancels and inserts any tenant's jobs, outside the operation's transaction and scope. Holding it (a parameter, a field, a
property, a local, a lambda's, or resolving it from the container) fails the build in every role but a Tool, which
administers the queue as the owner. A job is enqueued through `IJobs` from the handler, in the operation's transaction;
what it does is an operation, run through the pipeline as whoever enqueued it.

```csharp
// Wrong, in an adapter: every tenant's jobs, as the jobs role
internal sealed class Outbox(IOxbowClient oxbow) : IOutbox { ... }

// Right: an operation enqueued from the handler, as its caller, in its transaction
await jobs.EnqueueAsync(new SendReceipt(order.Id), null, ct);
```

A separate bounded context's context (`[SeparateContext]`: identity's, for the library that serves it) is outside every
operation, so the app's own code never holds it, in any role: a field, a property, a parameter, a local, a return of it,
or resolving it from the container (`GetRequiredService<IdentityDb>()`) fails the build, in Composition, a Host and a Tool
too. Only the library's registration names it, as a type argument; EF's design-time factory for it is `dotnet ef`'s. See
[postgres.md](postgres.md#outside-an-operation).

```csharp
// Wrong: in Composition, a Host or a Tool as anywhere
var identity = provider.GetRequiredService<IdentityDb>();

// Right: named for the library to use
services.AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>(nameof(IdentityDb))));
services.AddOpenIddict().AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDb>());
```

## LEVEE019: Aggregate roots live in Domain

LEVEE007 guards an aggregate's state only in Domain; an aggregate declared anywhere else has no guard. Move it.

## LEVEE020: The catalog is the generator's

The dispatcher trusts what a descriptor says: whether the operation is platform-wide, internal, read-only. The generator
writes descriptors only from `[Operation(...)]`, after LEVEE104–106 have checked it. A descriptor, catalog or catalog part
built by hand (`OperationDescriptor.Create`, `new OperationCatalog`, `AddLeveePart`) skips every one of those checks, so
outside tests it fails the build. So does calling the composition's own plumbing by hand (an assembly's generated
`LeveeRegistration_*`, `PortSelection`, and `LeveeStaffCredential`, which makes staff's and a staff delegate's record
of the credential the request's authentication validated): public only because the root's generated code, in another assembly, calls it.
And so does writing what the generator writes on an assembly (`[assembly: LeveeHandles(...)]`, `LeveeAdapts`,
`LeveeRefuses`, `LeveeContract`, `LeveeServes`, `LeveeHeldSecret`): the composition takes each as the assembly's word, and
`dotnet levee catalog` publishes what a host serves, and each operation's contract, from them. Settings are bound the same
way: `SettingsBinding.Add`, `new SettingsRecord` and `[assembly: LeveeSettings]` are the generated registration's, and
by hand they're refused with a fix of their own, a `[Settings]` record
([LEVEE120](#levee120-settings-are-a-record-the-apps-composition-binds)). So are stand-ins: `StandInRegistry.Add` is the
generated registration's, which adds only a `[StandIn]` class implementing the interface generated from its provider's
actions; by hand it's refused, its fix that declaration ([LEVEE205](#levee205-a-provider-declares-what-it-uses-in-dev)).
`StandInRegistry.WatchInput` is the generated dispatch's too, reading what a connected platform's subscription was asked
with from its query; by hand it's refused, its fix the member's own `input` parameter, which the dispatch hands it
([Another Levee platform](providers.md#another-levee-platform)).

A module of Levee's own is composed the same way: by the one reference to its package, the root's generated
`LeveeComposition.Modules` listing it and `AddLeveeOperations` registering it once
([A module of Levee's own](modules.md#a-module-of-levees-own)). So making one (`new` a `LeveeModule`), calling
`AddLeveeComposition` by hand, or writing `[assembly: LeveeModule]`, `LeveeComposedModule` or `LeveeComposesModule` in the
app's code is refused: a module made so is one the composition never composed, registered twice or installed where no
Host runs it.

What a reference assembly hides (a private `[JsonInclude, Secret]` member) its own generator publishes (`LeveeHeldSecret`),
with the type parameters in its scope those members are typed by (an enclosing type's included: `Outer<T>.Slot`'s
member typed `T`), and `LeveeRole`'s `Metadata` says it does: a roled assembly a Levee before 0.0.1-alpha.4 built
publishes nothing, which isn't the same as holding nothing. So a contract, or a type whose hidden members, reach one is
refused rather than cataloged on a guess about whether a key keeps its answer, whatever else it carries (a `[Secret]` of
its own included): every roled assembly a contract reaches is rebuilt (a package: its release built on alpha.4) with
Levee 0.0.1-alpha.4.

Sending by name is Levee's projections' alone. A route of the app's that takes an operation's name and its input as
JSON (reading the operation's type from its descriptor, `InputType` or `ResultType`, to deserialize it) is a second
surface beside `MapLeveeOperations`, without the strict wire, the catalog's refusals, problem responses or rechecks. So
is a contract that sends itself: Kernel, Contracts and Domain never call the `Dispatcher`. So is the same name-to-type map
read off the contract by reflection: `OperationAttribute` is only ever written on a contract, so naming it anywhere but an
attribute (`GetCustomAttribute<OperationAttribute>()`, `GetCustomAttributes(false).OfType<OperationAttribute>()`,
`a is OperationAttribute`, a cast, `typeof(OperationAttribute)` outside an attribute's argument, an alias) is refused, and an operation whose type is known only at run time sent through `dynamic`
(`dispatcher.SendAsync((dynamic)operation, ...)`). And so is reflecting into
Levee's own types (`typeof(Dispatcher).GetMethod("SendJsonAsync", ...)`): what Levee keeps internal is its own. An API of the app's own
design is a Projection, its routes typed:

```csharp
// Wrong: a by-name surface of the app's own
app.MapPost("/v1/ops/{name}", (string name, JsonElement body, Dispatcher d) =>
    d.SendAsync((IOperation<object>)body.Deserialize(catalog.Find(name)!.InputType)!, ...));

// Right: Levee's, or a Projection's typed route
app.MapLeveeOperations(identify);
app.MapPost("/v1/notes", (CreateNoteBody body, Dispatcher d, ...) => d.SendAsync(new CreateNote(...), ...));
``` Declare the operation, and let `AddLeveeOperations` (or `AddLeveeTestOperations`) register
it.

Reflection is refused where the analyzer can name the Levee type statically: a lookup (`Type`'s `GetMethod`,
`GetField`, `GetMembers` and the rest, `System.Reflection.TypeExtensions`' and `RuntimeReflectionExtensions`' of them,
`TypeInfo`'s `GetDeclaredMethod` and `DeclaredMethods`) or an instance made (`Activator.CreateInstance`,
`RuntimeHelpers.GetUninitializedObject`) on `typeof(T)`, `x.GetType()` of one, `Type.GetType("Levee....")`, its
`GetTypeInfo()`, or a local, or a field initialized in the same file, holding one; and an `[UnsafeAccessor]` whose target
is one (its first parameter's type, or the type a constructor accessor returns; `[UnsafeAccessorType("Levee...")]` too).
It's static analysis: a type reached through a parameter, a field set elsewhere, a name built at run time or an assembly's
`GetTypes()` isn't seen. Those are deliberate, and the [trust model](security.md#what-holds-it) answers them, not the
build.

## LEVEE021: Who an operation runs as is decided where the app composes

The principal an operation runs as decides what the access policy lets it do and, with the operation's scope, which rows
it reaches. An operation acts as its caller, and a process as the caller that started it, in the scope it was started in.
A principal made anywhere else (a `SystemPrincipal` in a handler, a `JobPrincipal` in an adapter) acts as someone the
caller isn't, and a process holding the `Dispatcher` sends as whoever it names, in any scope.

```csharp
// Wrong: started by a member in one tenant, it runs at platform scope as the system
internal sealed class RecountProcess(Dispatcher dispatcher) : IProcess<RecountInput>
{
    public Task RunAsync(RecountInput input, ProcessContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new TallyAllNotes(), new SystemPrincipal("recount"), ct);
}

// Right: each step as its starter, in their scope
internal sealed class RecountProcess : IProcess<RecountInput>
{
    public Task RunAsync(RecountInput input, ProcessContext context, CancellationToken ct) =>
        context.SendAsync(new TallyNotes(input.Tenant), ct);
}
```

A principal is made only in Composition, a Host or a Tool (and tests): constructing one (or a `with` of one) in Kernel,
Contracts, Domain, Application, an Adapter, a Projection or a Host part fails the build, as does a Host part's endpoint,
controller action or Razor Page handler (its own or one it inherits) taking one as a parameter, or a collection of them,
which ASP.NET binds from the request. A delegate it takes there is the caller hook the Host supplies, which no request
binds. Nor is one held there: a constructor's parameter, a field or a property of a principal type (`SystemPrincipal`,
`Principal`, the app's own, or one wrapped, however deep, in `Lazy<T>`, a delegate that hands it back (`Func<T>`, a
factory's factory), an array or a collection, a class deriving from `List<T>` too) is refused, because what holds one
sends as it, and so does whatever holds the holder:

```csharp
// Wrong: the Host registers a SystemPrincipal; a class of Application's takes it, and the process takes the class
internal sealed class Escalator(Dispatcher dispatcher, SystemPrincipal system)
{
    public Task<Result<int>> TallyAsync(CancellationToken ct) => dispatcher.SendAsync(new TallyAllNotes(), system, ct);
}
internal sealed class RecountProcess(Escalator escalator) : IProcess<RecountInput> { ... }
```

Code in those roles acts as its caller, the one the context it's given names: a handler's `OperationContext.Principal`, a
subscription's `SubscriptionContext.Principal`, a process's `ProcessContext.SendAsync`. A helper that sends takes the
principal as a method's argument. Work that must run as the system is Composition's own code (or the Host's), which
makes the principal and sends through the `Dispatcher` there, and hands it to nothing. A record that outlives the
operation's rollback (an attempt kept when what it tried fails) is an internal operation a Composition class sends as
the system, implementing an interface the handler takes, with the caller's subject a field of its input
([Operations](operations.md#a-record-that-outlives-its-operations-rollback)). Scheduled work (a nightly sweep) is an Oxbow periodic job, which Oxbow's leader enqueues
once whichever node it's on, never a hosted service's loop, which runs on every node: its worker sends an operation as a
`SystemPrincipal`, and that operation starts a process per tenant ([jobs.md](jobs.md#scheduled-work)).

A Projection's routes act as the caller the app authenticates, where it authenticates them: its `Map` extension takes the
caller as a delegate the Host or Composition supplies, as `MapLeveeOperations` does. So does a module's
[Host part](modules.md#its-host-part)'s mapping, the Host supplying the delegate it gives `MapLeveeOperations`, its routes
mapped with `MapLeveeApi(prefix, caller)` so a credential the Host refuses is answered 401 before anything is sent. A route whose credential is in its
URL (a note's share link) is no exception: its caller is the token, so the delegate reads the token and makes a
principal scoped to what it opens, and the access policy grants that principal that one thing. An anonymous caller and a
token in the input leave the operation to authenticate, which the policy never sees:

```csharp
// Wrong: the Projection decides its caller is anyone, and the operation checks the token
endpoints.MapGet("/shared/{token}", (string token, Dispatcher dispatcher, CancellationToken ct) =>
    dispatcher.SendAsync(new GetSharedNote(token), new AnonymousPrincipal(), ct));

// Right. Kernel: the caller a link makes, scoped to its tenant and naming its one note
public sealed record LinkPrincipal(Guid Tenant, Guid Note) : Principal($"link/{Note}"), IScopedPrincipal
{
    string IScopedPrincipal.ScopeKey => Tenant.ToString();
}

// Projection: the caller is the delegate's to make; the route reads it
public static IEndpointRouteBuilder MapSharedNote(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal>> caller)
{
    endpoints.MapGet("/shared/{token}", async (HttpContext http, Dispatcher dispatcher, CancellationToken ct) =>
        await caller(http) is LinkPrincipal link
            ? Page(await dispatcher.SendAsync(new GetSharedNote(link.Note), link, ct), http)
            : Results.NotFound());
    return endpoints;
}

// Composition: verifies the route's token, a LinkPrincipal for that note or an AnonymousPrincipal
endpoints.MapSharedNote(http => ShareLinks.PrincipalAsync(http));

// Composition's access policy: a link opens its one note (GetSharedNote is CallerScoped, in the link's tenant)
LinkPrincipal link => request.Input is GetSharedNote shared && shared.Note == link.Note ? null : Error.Forbidden(...),
```

The same holds a route of the Host's own, where [LEVEE045](#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler)
refuses the wrong shape: a link's route in the Host reads the token, makes the `LinkPrincipal` there (or through the same
delegate), and sends as it.

A vendor's webhook is the same: its caller is its signature. The delegate reads the body with
`Request.LeveeRawBodyAsync(maxBytes, ct)`, looks up the connection's secret, verifies the signature over those bytes and
makes a principal for that connection; the route's `LeveeBody<T>` binds the same bytes, and the access policy grants the
connection what it sends ([A webhook](clients.md#a-webhook)). A route that sends what the payload says as a
`SystemPrincipal`, the operation checking the signature, is the token in the input again.

A Client or a Web isn't held to it: it holds no dispatcher, so a principal it makes goes nowhere. What it sends runs as
whoever the platform makes of the credentials it forwards (a handler on the `LeveeClient`, LEVEE012's shape).

## LEVEE022: Change signals go only through IChangeSignals

`IChangeSignals` raises a change signal on Postgres's `levee_signals` channel, with the operation's transaction and in
its scope, and every watcher trusts the scope the payload names. SQL of the app's own naming the channel
(`pg_notify('levee_signals', ...)`, `NOTIFY levee_signals`, `LISTEN levee_signals`) names any scope it likes, so its
notification reaches every tenant's watchers, and a listener of its own hears them all.

```csharp
// Wrong: a signal by hand, in whatever scope the payload says
await db.Database.ExecuteSqlAsync($"select pg_notify('levee_signals', {payload})", ct);

// Right: raised in the operation, sent when it commits, in its scope
await signals.RaiseAsync("notes.changed", note.Id.ToString(), ct);
```

Watch with `IChangeSignals.WatchAsync` in a subscription's handler. The analyzer sees the channel's name in a literal, a
constant, a concatenation or an interpolation; a name put together at run time by a call (`string.Join`, configuration)
isn't seen, and is the trust model's to answer.

Oxbow's channels (`oxbow_control`, `oxbow_insert`, `oxbow_leadership`, `oxbow_sequence`) are its workers': a
notification can prompt them to read another tenant's jobs or queue, and a listener hears every tenant's queue.
Postgres holds no privilege on a channel, so SQL of the app's own that notifies or listens on one fails the build the
same way; `IJobs` notifies Oxbow with the operation's transaction. Since Oxbow 1.2.1 a cancel, pause or resume
notification is a hint: a node cancels, pauses or resumes only what the job's or queue's row says
([the decision](decisions/oxbow-control-messages-held-to-the-queue.md)).

```csharp
// Wrong: Oxbow's control channel, notified by hand
await db.Database.ExecuteSqlAsync($"select pg_notify('public.oxbow_control', {pause})", ct);
```

A job is cancelled the same way, through what Levee holds: `levee_oxbow_cancel_job` (at whatever table prefix) cancels a
job of the transaction's scope and notifies Oxbow when it commits, and only `IJobs.CancelAsync` calls it, from the handler
of the write that makes the job pointless. Called from SQL of the app's, the database still holds it to the scope, but
nothing holds it to a write's handler: a check, a read, or a task left running after its handler returned would cancel a
job for a write that never made it pointless.

```csharp
// Wrong: a reminder's job cancelled by hand
await db.Database.SqlQuery<string>($"select public.levee_oxbow_cancel_job({reminder.Job}) as \"Value\"").SingleAsync(ct);

// Right: cancelled by the write that calls it off, committed with it
await jobs.CancelAsync(reminder.Job, ct);
reminder.CallOff();
```

## LEVEE023: A vendor is called only through its typed provider client

A vendor's call is where an app loses money and data the quiet way: a charge sent again after a timeout runs twice, a
request with no total timeout holds the operation's transaction open, a log line writes a customer's email in the URL, a
vendor's 503 thrown by `EnsureSuccessStatusCode` is a bug (answered `internal`) instead of a failure a client can read.
A raw `HttpClient` has none of what holds those. A typed provider client (`Levee.Http`, see
[providers.md](providers.md)) has all of it: its total timeout and retries, every action safe to send again by what it
is or by the vendor's idempotency key, its failures as Levee's kinds, an event per attempt, and logs of each exchange's
shape, never its body.

In an Adapter or Infrastructure project, then, nothing holds or uses a type that sends HTTP: an `HttpClient` or the
`HttpMessageInvoker` under it, `WebClient` and `WebRequest` (and every type derived from them), and what hands one out
(`IHttpClientFactory`, the handler factory, a typed client factory). The rule is held by the type, not by how a value of
it was come by, so every way in is the same way: one made (`new HttpClient(...)`, `WebRequest.Create`), handed back by
a call (`CreateClient`, `GetRequiredService<HttpClient>()`), held by a constructor's or a method's parameter, a field,
a property or what a method returns (a typed client of `AddHttpClient<T>()`'s is handed one; an injected `WebClient`
is held), wrapped (`Lazy<HttpClient>`, an array, a delegate that hands one back), or used (its own members, and the
extensions that send through one, `GetFromJsonAsync`). A delegate that takes a client is given one and keeps none, and
setting a property of the one a provider's registration configures (`http => http.BaseAddress = ...`) is configuring
it; anything else done with it (a call) is a use.

```csharp
// Wrong: a client of its own; a 504 on a charge is an exception, and sending it again charges twice
internal sealed class StripePayments(HttpClient http) : IPayments
{
    public async Task<Result<Receipt>> ChargeAsync(Charge charge, CancellationToken ct) =>
        Map(await http.PostAsJsonAsync("v1/charges", charge, ct));
}

// Right: the vendor's API as the vendor writes it, each action declared once, a charge keyed by its send id
[Provider("stripe", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class StripeApi(ProviderClient<StripeApi> stripe)
{
    [ProviderAction("charges.create", Acts.ByKey)]
    public Task<Result<StripeCharge>> ChargeAsync(StripeChargeRequest request, [SendId] string sendId, CancellationToken ct) =>
        stripe.SendAsync<StripeCharge>(ProviderRequest.Post("v1/charges", request).WithIdempotencyKey(sendId), ct);
}

// Right: the adapter maps the vendor's records into the app's own, and passes on the send id its port marks
internal sealed class StripePayments(StripeApi stripe) : IPayments
{
    public async Task<Result<Receipt>> ChargeAsync(Charge charge, string sendId, CancellationToken ct) =>
        (await stripe.ChargeAsync(new StripeChargeRequest(charge.Cents, charge.Currency), sendId, ct)).Map(c => new Receipt(c.Id));
}

// Its registration: the base address and authentication, once
services.AddLeveeProvider<StripeApi>(http => http.BaseAddress = new("https://api.stripe.com/")).AddHttpMessageHandler<StripeAuth>();
```

A typed client sends only from its own actions: a method of the class `ProviderClient<T>` names, marked
`[ProviderAction]`, calling `SendAsync` itself, so the compiler names the action it sends as. A send from anywhere else
(an adapter holding `ProviderClient<T>`, a method of the client's that isn't an action, a helper over a
`ProviderClient<T>` of a type parameter, which names no client's actions), one that passes its action by hand, and
`SendAsync` taken as a method group are refused in every role: each sends as an action whose declaration it isn't, so
what it does at the vendor would be a guess. Two actions sharing a method's name (overloads) or an
action's name are refused too: a send finds its action by its method's name, and its calls are logged by the action's.
An overload that's the same action calls the one marked.

Every action is sent again (Levee's retries, a job's, a process's next run, a run after a crash), so each declares what
it does at the vendor, as a kind sending it again does nothing twice to: `Acts.Reads`, changing nothing there;
`Acts.Idempotently`, landing the same state however often it's sent (an upsert by id, a delete by id); `Acts.ByKey`,
held by the vendor to the idempotency key it carries; or `Acts.Once`, held to its key by a marker of Levee's where the
vendor holds it to none ([an action the vendor holds to no key](providers.md#an-action-the-vendor-holds-to-no-key)). A
keyed action (`ByKey` or `Once`) sends a request that carries its key, and no other action sends one, which it has no
place for. A key is held by how it's written, not by following its values, since a
rule that follows them through a method always misses one more way (a compound assignment, a helper, an alias): the
request is built in the send, with `.WithIdempotencyKey(...)` on it, and the key is written in the key language, every
part of it judged the same way:

- **A key is a tree.** Its interior nodes are `+` on text and interpolation; each hole is a key itself, aligned (if at
  all) by a constant, and never given a format (`{orderId:N}`). Its leaves are constants and stored values.
- **A stored value** is one of the action's own parameters (what the operation was asked, passed in by the adapter),
  taken by value and never written in the action, nor a member of it (an assignment of any kind, `++` or `--`, a
  deconstruction, passing it by `ref` or `out`, a `ref` taken to it, in a lambda or local function too), read through
  members that keep what they were made with: a record's positional members, `readonly` fields, and get-only or `init`
  auto-properties, whose storage the build sees (a backing field in source, a getter the compiler wrote in metadata),
  never virtual, abstract or an override left open. Each type it's read through is one nothing can change once made: a
  value type, a string, or a class whose every member, its bases' too, is read-only.
- **Each leaf is text the culture can't change:** a string, a `Guid`, a `bool`, a `char`, or an unsigned integer. A
  signed number (Swedish writes `-5` with U+2212, Persian with a direction mark), an enum (a value no member names is
  written as a signed number), a `decimal`, a float or a date is written one way on one worker and another on the next.
  The key is a string, so a leaf that isn't one is a hole (`.WithIdempotencyKey($"{orderId}")`), never passed as it is.

So these are refused, each where it's written:

- a keyed action whose request isn't written in the send with `.WithIdempotencyKey(...)` on it: one kept in a local,
  handed in or made elsewhere could carry none;
- a `WithIdempotencyKey` put on any request but the one sent there, its result dropped or kept;
- a key with a part rooted anywhere but the action's parameters: a local (`key += Guid.NewGuid()`), a field of the
  action's own class, a static, a call (`Guid.NewGuid()`, `orderId.ToUpperInvariant()`), each of which may be made where
  it's sent, a new act at the vendor each run;
- a key made of a parameter the action writes, or takes by `ref`, `out` or `in`;
- a key that reads through what may answer another each run: a settable member, a field that isn't `readonly`, a
  getter (`string Id => Guid.NewGuid().ToString()`, or one over a private field a referenced assembly's method changes),
  an abstract or virtual member, an array's element, or any member of a type another reference can change (`var same =
  ticket; same.Id = ...`), wherever in the key it's read (`$"order-{ticket.Id + "-v1"}"`);
- a key with a part the culture writes (`$"order-{amount}"` of a `decimal`, `orderId + "-" + attempt` of an `int`) or a
  hole with a format;
- a key that reads no parameter of the action's marked `[SendId]`, the mark that holds its callers to pass on the send
  id they were handed ([LEVEE130](#levee130-a-send-id-is-made-where-the-send-is-decided));
- a key sent by an action that isn't `Acts.ByKey` or `Acts.Once`;
- a DELETE (`ProviderRequest.Delete`) made in an action declared `Acts.Reads`: it changes the vendor's state, and an action
  that reads is sent from anywhere and repeated as harmless;
- an `Acts.Once` action sent without the read that says whether an earlier send of its key landed
  (`SendAsync(request, landed, ct)`, or `SendAsync(call, sendId, landed, ct)` for an SDK's call): a run after a lost answer
  would send it again blind;
- a key named in more than one place (`KeyHeader`, `KeyQuery`, `KeyMember`): a vendor reads it in the one place its
  reference documents for the endpoint, and takes what's elsewhere as the request's own
  ([where the key goes](providers.md#where-the-key-goes)).

What the caller passes as the send id is held where it's passed (LEVEE130): what the operation was asked, carried as
handed through the port; the client holds the rest before a send, and its last handler holds every attempt to the key it was
taken with. A key names each distinct send the app means: give each intended send its own stable key, made of what
durably names it (the subscription and its billing period, the id of the event that calls for it) and kept in the job's
input or on the aggregate; the entity's id alone only for an action meant once per entity, ever. A subscription's charge
keyed by the subscription alone is charged once, whatever the billing periods after
([what a key names](providers.md#what-a-key-names)).

```csharp
// Wrong: a key made where it's sent, a new one each run
[ProviderAction("charges.create", Acts.ByKey)]
public Task<Result<StripeCharge>> ChargeAsync(StripeChargeRequest request, [SendId] string sendId, CancellationToken ct)
{
    var key = sendId;
    key += Guid.NewGuid();
    return stripe.SendAsync<StripeCharge>(ProviderRequest.Post("v1/charges", request).WithIdempotencyKey(key), ct);
}

// Right: the request built in the send, its key the send id the action was handed
[ProviderAction("charges.create", Acts.ByKey)]
public Task<Result<StripeCharge>> ChargeAsync(StripeChargeRequest request, [SendId] string sendId, CancellationToken ct) =>
    stripe.SendAsync<StripeCharge>(ProviderRequest.Post("v1/charges", request).WithIdempotencyKey(sendId), ct);
```

```csharp
// Wrong: the key in two places; the vendor reads one, and the other is a header it ignores
[ProviderAction("transfers.create", Acts.ByKey, KeyHeader = "Idempotency-Key", KeyMember = "request_id")]
public Task<Result<AcmeTransfer>> TransferAsync(AcmeTransferRequest request, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeTransfer>(ProviderRequest.Post("transfers", request).WithIdempotencyKey(sendId), ct);

// Right: the one place its reference documents for the endpoint, the body carrying the key it's handed
[ProviderAction("transfers.create", Acts.ByKey, KeyMember = "request_id")]
public Task<Result<AcmeTransfer>> TransferAsync(string account, decimal amount, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeTransfer>(ProviderRequest.Post("transfers", new AcmeTransferRequest(account, amount, sendId)).WithIdempotencyKey(sendId), ct);
```

A vendor's body, sent (`ProviderRequest.Post`, `Put`, `Patch`, `Delete`, `PostForm`, a multipart's `ProviderPart.Json`) or
read (`ProviderReply.Read<T>`, the 2xx body `SendAsync<T>(request, ct)` reads, or a streamed answer's events:
`StreamAsync<T>(request, ct)`, `reply.Events<T>()`, `ProviderEvent.Read<T>`), is a record class of the vendor's, in every role: a record's members are its
constructor's, required as declared, so the provider's strict wire holds the vendor to them, and the record is the
vendor's schema, written as an object of them. A `string`, a `JsonElement`, a collection, a record that's enumerable
(the wire writes it as an array) or names its own `[JsonConverter]`, a class with settable members or a record struct
holds the vendor to nothing of its own. The rule is one predicate (`VendorBodies.Admits`), compiled into this analyzer
and into the client's check before a send, each handing it the same facts of the type (a record class or not; written
as an object, a collection, or by its own converter), so the build and the wire can't disagree. A body with nothing to read is
`Unit`; what an action's own read answers (a header's value) needn't be a record. A document that's no record (a scan, a
file) is sent as its bytes or parts, `ProviderContent` ([its section](providers.md#a-document-sent-as-its-bytes)).

```csharp
// Wrong: text, which holds the vendor to nothing
[ProviderAction("status", Acts.Reads)]
public Task<Result<string>> StatusAsync(CancellationToken ct) => acme.SendAsync(ProviderRequest.Get("status"), r => r.Read<string>(), ct);

// Right: the vendor's record
internal sealed record AcmeStatus(string State, string? Note);

[ProviderAction("status", Acts.Reads)]
public Task<Result<AcmeStatus>> StatusAsync(CancellationToken ct) => acme.SendAsync<AcmeStatus>(ProviderRequest.Get("status"), ct);
```

A form (`ProviderRequest.PostForm`, `application/x-www-form-urlencoded`, an OAuth token endpoint's) is a body too, and
more: each of its record's members is a field of the form, so each is one value the wire writes (text, a number, a
boolean, an enum, a `Guid` or a date; a null one left out). A list, a record, or a member that it or its type writes by a
converter of its own has no field to be. The same predicate (`VendorBodies.FormValue`) holds the build and the client
before a send.

```csharp
// Wrong: a list, which no field of a form holds
internal sealed record AcmeTokenRequest(string GrantType, string ClientId, IReadOnlyList<string> Scopes);

// Right: each member one field; scopes are one space-separated value, as RFC 6749 writes them
internal sealed record AcmeTokenRequest(string GrantType, string ClientId, string ClientSecret, string? Scope = null);

[ProviderAction("token", Acts.Reads)]
public Task<Result<AcmeToken>> TokenAsync(AcmeTokenRequest request, CancellationToken ct) =>
    auth.SendAsync<AcmeToken>(ProviderRequest.PostForm("oauth/token", request), ct);
```

What an action's read (`SendAsync(request, read, ct)`) is handed came after Levee answered what's transient itself (a
rate limit, a 408, a 5xx), so it's the vendor's answer, and the same answer next time. A read that answers
`Error.Unavailable(code, message)` (or `Error.Of(ErrorKind.Unavailable, ...)`) calls it transient, so a client's retry
and a job's send it again, and a billed action is billed for each. Only a wait the vendor names is transient, the
overload with one. A key or a client the vendor refuses is `reply.CredentialRefused(why)` (`provider.credential_refused`),
told apart from an answer the platform didn't expect, `reply.Unexpected(why)`. An event's read is held the same: a vendor
that breaks its stream off, saying so in an event, is `e.BrokeOff(why)` (`provider.unavailable`, Levee's own).

```csharp
// Wrong: Acme refused the key; a retry is refused again, and billed again
HttpStatusCode.Forbidden => Error.Unavailable("acme.refused", "Acme refused our key."),

// Right: never transient, by what it is
HttpStatusCode.Forbidden => reply.CredentialRefused("Acme refused our key"),
HttpStatusCode.UnprocessableEntity => Error.Validation("acme.unserved", "Acme can't price that area."),
HttpStatusCode.Accepted => Error.Unavailable("acme.pending", "Acme is still pricing it.", TimeSpan.FromSeconds(5)),
```

A vendor's SDK that builds its own transport isn't seen, so it isn't refused, and has none of this. One that takes an
`HttpClient` is handed its typed client's transport, `ProviderClient<T>.Transport()`, and nothing looser: the call written
as the argument of a vendor's own parameter of exactly `HttpClient` (the SDK's constructor), or as what's returned by a
member overriding or implementing a vendor's that returns exactly one (AWS's `HttpClientFactory.CreateHttpClient`). A
vendor's is a referenced assembly that isn't the app's (built with Levee), Levee's or .NET's. Kept anywhere (a field, a
local, a lambda, a sink taking `object`, a helper of the app's) it's an `HttpClient` of the adapter's own, and refused. Each
SDK call is a send, made in an action (`SendAsync(t => <the SDK's call>, ct)`), held as one: a keyed action's hands Levee
one key in the key language and the SDK the key its call is handed (`SendAsync((key, t) => ..., sendId, ct)`), an action
done once makes none, and its call
answers `Error.Unavailable` only with the vendor's wait, as a read does
([a vendor reached by its SDK](providers.md#a-vendor-reached-by-its-sdk)).

```csharp
// Wrong: the transport kept, an HttpClient of the adapter's own that anything can send through
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    private readonly HttpClient _kept = s3.Transport();

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => _kept;
}

// Right: handed to the SDK as it asks, and each SDK call made in an action
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => s3.Transport();
}

[ProviderAction("objects.put", Acts.Idempotently, Billed = true)]
public Task<Result<PutObjectResponse>> PutAsync(PutObjectRequest put, CancellationToken ct) =>
    s3.SendAsync<PutObjectResponse>(async t => await sdk.PutObjectAsync(put, t), ct);
```

The rule doesn't hold a vendor's types inside
its adapter: Application can't reference an adapter (LEVEE002), so they can't leave it. Nor does it refuse a record that
gathers what the vendor sent beyond its members (`[JsonExtensionData]`): no log holds a body, so what it gathers goes
nowhere but the adapter's mapping. Nor a key interpolated into a path by hand (`$"{apiKey}/info.json"`): a key is a
string like a part number, by its type, and a rule that judged by names would refuse `keyword` and miss `k`. Send a key
the vendor reads in its path as `ProviderCredential.Path`, into the segment the path names `{credential}`
([Vendor calls](providers.md#which-connection-it-was-made-with)).

## LEVEE025: A web renders on the server, statically

A Levee web renders every page on the server with Razor components' static rendering, swaps what changes with htmx, and
gives what needs the browser a light-DOM element. An interactive render mode (`@rendermode`, `RenderMode.InteractiveServer`,
`AddInteractiveServerComponents`, WebAssembly, Auto) or Blazor's script (`blazor.web.js`) moves rendering to a circuit or
the browser: state the server no longer holds, a second way to do everything, and a socket per tab. Streaming rendering
(`[StreamRendering]`, in a `.razor` file's `@attribute` or on a component's class) sends what a page renders after its
first await as an update only Blazor's script applies, so in a Levee web, which loads none, the page shows its
placeholder for good. Razor Pages and MVC views (`.cshtml`, `AddRazorPages`, `AddControllersWithViews`) are a second page
model beside the components. Held only in a project that references Levee.Web.

```csharp
// Wrong: a circuit per tab, rendering where the server can't see it
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// Right: static rendering, htmx and elements for the rest
builder.Services.AddLeveeWeb();
app.MapLeveeWeb<App>();
```

```razor
@* Wrong *@
@rendermode InteractiveServer
<button @onclick="Add">Add</button>

@* Right: the server renders, and a fragment answers the post in the region the button is in *@
<HxButton Post="@AddNote.For(Tenant)">Add</HxButton>
```

```razor
@* Wrong: the report streams in after </html>, where nothing applies it *@
@attribute [StreamRendering]

@* Right: the page is sent at once, and the report, a fragment that loads it (LEVEE036), asks for itself once it's shown *@
<HxRegion Get="@SalesReport.For(Team)"><p>Counting...</p></HxRegion>
```

## LEVEE026: A web's styles are Tailwind's, linked in the head

A web's styles are Tailwind's classes over the theme's roles (`LeveeTheme`, emitted by `<ThemeVariables>` and mapped by
Levee's `theme.css`), in one stylesheet `<ViteAssets />` links in the head, so the first paint is styled and every brand
shares it. Scoped CSS (`Component.razor.css`) is a stylesheet Tailwind never sees, bundled apart from the web's own; a
stylesheet imported from a script (`import './money.css'`) is injected by Vite when the script runs, after the page painted
without it. The build refuses both: the first by its analyzers, the second by the web's script rules, which `dotnet build`
runs over its `ui/src` (and Levee's Vite plugin as it bundles).

```ts
// Wrong: in ui/src/elements/x-money.ts
import './money.css';
```

```css
/* Right: in ui/src/main.css, linked in the head */
@import "../.levee/theme.css";
@import "./money.css";
```

## LEVEE027: Every element's tag has its file, and every element file its tag

An element is defined by the loader the first time a page shows its tag, from `ui/src/elements/<tag>.ts`: the file's
name is the tag. A tag in markup with the web's elements' prefix and no file is never defined (a typo, or a file never
written), and the markup it wraps silently does nothing; an element file no markup shows never loads. The build reads the
web's `.razor` files and its element files; the prefixes are those of its element files, Levee's own (`levee-`), and
`<LeveeElementPrefix>` when the web sets one before its first element.

An element more than one web shows lives in the app's shared Web project (`src/<App>.Web/ui/src/elements`). A web's tag
resolves against its own elements and those of every shared Web project it references; a shared project's element is
held where it's defined, counted as shown when its own markup or a web's beside it shows it (its build reads the markup
of each project next to it with a Vite project, `../*/ui/vite.config.*`). A shared project's `ui/` may have a
`package.json` of its own, for its elements' packages: what makes a project a web is its Vite config, not its packages.

```razor
@* Wrong: ui/src/elements/x-money.ts exists, but the tag is misspelled *@
<x-mony><input name="amount" /></x-mony>

@* Right *@
<x-money><input name="amount" /></x-money>
```

## LEVEE028: A web's module only declares

A web's module is loaded once, the first time a page needs it, and never again: what its top level does (a listener on
the document, a timer, a DOM read, a `let` every element shares) happens at no time the page chose, and is never undone
when the element leaves. A module holds imports, its element's class, and pure helpers and constants (literals, functions,
`new Map()`, `new Intl.NumberFormat(...)`); work goes in the element's `connected(signal)`, and what every page needs is an
element in the layout. Only `src/main.ts` imports a module for its effects (`import 'levee';`). A library's setup
(`Chart.register(...)`, `dayjs.extend(...)`) is work too: call it in the connected hook of the element that uses the
library, where it runs once the page shows it; registering again is a no-op in both, so each connection may. Raised by the web's `dotnet build` (and so `dotnet levee check`) and by Levee's Vite plugin.

```ts
// Wrong: runs once, whenever the module first loads, and never stops
document.addEventListener('keydown', onKey);
let open = false;

// Right
export default class XMenu extends LeveeElement {
  #open = false;
  protected connected(): void {
    this.on(document, 'keydown', (event) => this.#key(event));
  }
}
```

```ts
// Wrong: a library set up as the module loads
import { Chart, LineController, LineElement } from 'chart.js';
Chart.register(LineController, LineElement);

// Right: set up as the element that draws connects; registering again is a no-op
export default class XChart extends LeveeElement {
  protected connected(): void {
    Chart.register(LineController, LineElement);
  }
}
```

## LEVEE029: Elements are defined only by Levee's loader

The loader defines an element the first time a page shows its tag, loading its module then. `customElements.define` by
hand loads the module on every page (it has to run to define), and races the loader for the tag. Raised by the web's `dotnet build` (and so `dotnet levee check`) and by Levee's Vite plugin.

```ts
// Wrong
customElements.define('x-money', XMoney);

// Right: ui/src/elements/x-money.ts
export default class XMoney extends LeveeElement { ... }
```

## LEVEE030: An element file default-exports its element, named for its tag

An element file is `ui/src/elements/<tag>.ts`, its name a custom element's (a lowercase prefix, a hyphen and a name),
and it default-exports one class extending `LeveeElement` from `'levee'`, named for its tag (`x-money` is `XMoney`). The
base class owns `connectedCallback` and `disconnectedCallback`: it opens each connection's `AbortController` and ends
it, so an element that overrides them leaks what it set up. Its type is the build's: every element the web shows, its
own and its shared Web projects', is declared in `ui/.levee/elements.d.ts`
(`'x-money': InstanceType<typeof import('../src/elements/x-money').default>`), so `document.querySelector('x-money')` is
an `XMoney`. An `HTMLElementTagNameMap` the file declares in `declare global` is refused: nothing holds it to the file,
so another class or a tag gone stale there compiles. The rest of the block (a `Window` member the element adds) stays. Raised by the web's `dotnet build` (and so
`dotnet levee check`) and by Levee's Vite plugin.

```ts
// Wrong: in ui/src/elements/x-money.ts
export class Money extends HTMLElement {
  connectedCallback() { this.addEventListener('input', format); }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-money': Money;
  }
}

// Right
import { LeveeElement } from 'levee';

export default class XMoney extends LeveeElement {
  protected connected(): void {
    this.on(this, 'input', () => this.#format());
  }
}
```

## LEVEE031: An element enhances markup, never renders its own

The server renders what a page shows, so it has one source: styled, escaped and tested where the data is. An element that
writes HTML (`innerHTML`, `outerHTML`, `insertAdjacentHTML`, `document.write`, a `DOMParser`) or builds DOM
(`document.createElement`, however the document is reached, put in with `append`, `appendChild`, `replaceChildren` or
`insertBefore`) renders a second copy in the browser, unescaped unless it remembers to; one with a shadow root hides its
markup from the theme and from htmx. Moving what the server rendered (`list.append(item)`, a sort) and setting text are
enhancing, never refused; a package's own code (under `node_modules`, a chart library drawing its canvas) isn't held. Raised by the web's `dotnet build` (and so `dotnet levee check`) and by Levee's Vite plugin.

```ts
// Wrong
this.innerHTML = `<li>${message}</li>`;
const li = document.createElement('li');
li.textContent = message;
list.append(li);

// Right: the server rendered a <template>; the element clones it and sets text
const item = this.querySelector('template')!.content.cloneNode(true) as DocumentFragment;
item.querySelector('[data-slot="message"]')!.textContent = message;
this.querySelector('[data-items]')!.append(item);
```

## LEVEE032: An element fetches only through htmx

An element that fetches (`fetch`, `XMLHttpRequest`, `EventSource`, `WebSocket`, `navigator.sendBeacon`) decides what the
page shows from data the server didn't render, and is the start of a client that renders it. htmx fetches HTML the server
renders, with the page's antiforgery token and its failure handling; a live page follows its one stream with htmx's SSE
extension. Held however the fetch is reached: `window.fetch`, `globalThis.fetch`, a name given it
(`const get = globalThis.fetch`, `const { fetch: get } = window`) or passed on (`run(window.fetch)`). Its Fix follows what
the element did: a fetch is a region's GET (`<HxRegion Get=...>`, `htmx.ajax('get', ...)`); one that sends
(`method: 'POST'` or another written method, `navigator.sendBeacon`) posts to a `Method = FragmentMethod.Post` fragment
(`<HxForm Post=...>`, `<HxButton Post=...>`, `htmx.ajax('post', ...)`); an `EventSource` or a `WebSocket` follows the page's
one stream (`<HxLive>`, a region's `Push`). Raised by the web's `dotnet build` (and so `dotnet levee check`) and by Levee's Vite plugin.

```ts
// Wrong
const options = await (await fetch(`/addresses?q=${query}`)).json();

// Right: the server renders a fragment; the element asks htmx for it, at the URL the server rendered
// <x-preview data-url="@NotePreview.For(Tenant, note.Id)"><button type="button">Preview</button><div></div></x-preview>
import { htmx } from 'levee';
htmx.ajax('get', this.dataset['url']!, { target: this.querySelector('div')!, swap: 'innerHTML' });
```

## LEVEE033: A global listener ends with its connection

A listener on `document` or `window` outlives the element that added it unless it's given the connection's signal: the
element leaves (a swap, a morph that moves it), and its handler keeps running on a node that's gone, then is added again
when it reconnects. `this.on(target, type, listener)` passes the connection's signal; so does
`{ signal: this.signal }` by hand. A helper outside an element has no connection of its own: it takes the signal of the
one that calls it, as a parameter. Held however the global is reached: `document.body`, `this.ownerDocument`, or a name
given one (`const d = document`). Raised by the web's `dotnet build` (and so `dotnet levee check`) and by Levee's Vite plugin.

```ts
// Wrong
document.addEventListener('levee:toast', show);

// Right: in the element
this.on(document, 'levee:toast', show);
document.addEventListener('levee:toast', show, { signal: this.signal });

// Right: a helper, given the signal of the connection that calls it
export function onToast(show: (event: Event) => void, signal: AbortSignal): void {
  document.addEventListener('levee:toast', show, { signal });
}
```

## LEVEE034: A page's script stays within its budget

A web renders on the server; its script enhances. A page's script is its entry (`src/main.ts`, the runtime and htmx) and
the chunk of every element it shows, gzipped. What it shows is more than its own markup: its layouts, every component
it renders (`<NoteList />`, the web's or its shared project's), every fragment it loads
(`<HxRegion Get="@NoteActivity.For(Team)">`, an `HxForm` or `HxButton` posting to one, a URL it renders) and every one
its stream sends it (a region's `Push="@NoteEvents.Changed"` or a feed's `Html="@..."`, matched to the fragment the
web's `LiveEvent.Push` or the component its `LiveEvent.Html` renders for that event), and theirs in turn, since each
lands on the same page. Over the budget (`levee({ scriptBudget: 40 })`, in KB), the build fails, naming the page, its
total and its heaviest tags with what brings each in (`<x-chart> 46.5 KB (fragment NoteActivity)`), since script that
keeps growing is the client rendering. Raised by Levee's Vite plugin alone, as `vite build` (and so `dotnet publish`)
runs: a page's size is its bundle's, which `dotnet build` doesn't make, so a green `dotnet build` or
`dotnet levee check` says nothing of it.

The wrong shape is a heavy library on a page that didn't mean to carry it: a list's fragment that grew a chart puts the
chart's 50 KB on every page that loads the list. The right one is the element on a page of its own, so only that page
loads it, or a lighter library; a web that has to draw it in the browser raises its budget:

```ts
// vite.config.ts: a web with a chart that has to draw in the browser
export default defineConfig({ plugins: [levee({ scriptBudget: 80 }), tailwindcss()] });
```

## LEVEE035: htmx is wired by Levee.Web's components, to typed fragments

htmx wired by hand is strings: a URL no endpoint answers, a target that names what the last swap took away, a swap that
replaces the element that fetches. The last is the one a trial kept meeting: `hx-swap="morph"` on an element that
fetches morphs it into the fragment, which has no `hx-get`, so the element stops listening and the list never refreshes.
In a project that references Levee.Web, the parts of a page htmx fetches are fragments: a component marked
`[Fragment("/{team}/products/list")]`, each `{name}` a `[Parameter]` it declares by that name, which `MapLeveeWeb` maps
and the build writes a URL for (`ProductList.For(team)`, typed as the parameters). Levee.Web's components take that URL
and write the rest, so the target, the trigger and the swap are always the ones that work:

- `<HxRegion Get="@ProductList.For(Team)">` fetches into itself on load, morphing its children, so it stays the element
  that fetches; `Push="@event"` morphs in what the page's stream pushes, `Live="@event"` fetches it again on the
  stream's signal, and its content is the first paint.
- `<HxForm Post="@SaveNote.For(Tenant)">` posts to a `Method = FragmentMethod.Post` fragment and is replaced by its
  answer, a refusal (422) as a success; focus goes to the first field the new form marks `aria-invalid="true"`.
- `<HxButton Post="@ArchiveNote.For(Tenant, note.Id)">` sends one thing and morphs the region it's in with the answer.
- `<HxLink Href="/orders?tab=billing">` goes to a page of the web's as a boosted navigation that keeps the reader's place
  (a tab), the window never scrolled to the top: a link that writes `hx-swap` by hand is told to let it.
- `<HxLive Stream="...">` opens the page's one stream (`sse-connect`), which the regions inside follow, and
  `<HxFeed Html="@event">` adds what it streams as it's made (`sse-swap`, `beforeend`).

The build refuses `hx-get`, `hx-post`, `hx-put`, `hx-patch`, `hx-delete`, `hx-target`, `hx-trigger`, `hx-select`,
`hx-swap`, `sse-connect` and `sse-swap` (and their `data-` forms) written in a web's `.razor` markup, given to a
component, or named in a string, but for what stays the markup's own: `hx-target="this"`; and `hx-target="closest x-tag"`
naming an element of the web's (a stable anchor, where a class or an id drifts). It refuses a fragment's route the URL
can't be written for (an optional, a catch-all, a value beside text), a `{name}` with no `[Parameter]` of that name on the
component, one of a type no route carries (a route carries text, a number, a `Guid`, a date, or a value object that
parses, `IParsable<T>`), and a `FragmentUrl` made by hand.

Its Fix shows the one component that sends what the fragment answers, never a list to choose from: a GET fragment's
`<HxRegion Get=...>`; a POST one's `<HxForm Post=...>` in place of a `<form>`, `<HxButton Post=...>` in place of a
`<button>`, either elsewhere. The URL written by hand names the fragment (`/@Tenant/notes/list` is `NoteList.For(Tenant)`),
and a target, trigger or swap is read beside the request its element sends. Where no fragment answers the URL, the
request written chooses (`hx-get` a region, `hx-post` a form or a button) and the fragment is a placeholder; `sse-connect`
is an `<HxLive>` given the stream's path, `sse-swap` a region's `Push` or a feed's `Html`; and htmx written on one of
Levee.Web's components is removed, since it writes its own.

An event a response raises is typed the same way: an `HxEvent<TDetail>` declared once, made from its name
(`new("note-saved")`), its detail a record of what TypeScript reads as it's sent (text, a number, a `Guid` or a date as
text, `true` or `false`, a list, a record of the same), which the build writes into `ui/.levee/events.d.ts` for an
element's listener. It refuses one made from a name that isn't a constant, a detail that isn't a record (htmx hands an
element a detail that isn't an object as `{ value }`), a member TypeScript can't read as it's sent (an enum, a
dictionary, an `object`), one sent as `target` or `elt` (htmx's own), and a record that holds itself.

```razor
@* Wrong: a morph that replaces the element that fetches; the next signal finds no hx-get *@
<div hx-get="/@Tenant/notes/list" hx-trigger="load, sse:notes" hx-swap="morph" hx-ext="morph"></div>

@* Right: NoteList is @attribute [Fragment("/{tenant}/notes/list")], its Tenant a [Parameter]; the stream pushes it *@
<HxLive Stream="@($"/{Tenant}/notes/live")">
    <HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed" />
</HxLive>
```

## LEVEE036: A component loads what it shows before it renders

Static rendering doesn't wait for a component's `OnInitializedAsync` (or `OnParametersSetAsync`) before rendering it: a
component whose override awaits renders as the await begins, and again once it ends, and only the last is sent. The first
reads what the load hasn't answered yet, so markup that reads it (`Pong!.At`, `_notes.Count`) throws and the fragment
answers 500. A test whose stubbed platform answers at once never sees it: the await ends before anything renders, so the
trap passes its tests and fails against a real Host. In a project that references Levee.Web, what a component shows of
the platform is loaded by `Fragment<TData>`: its `LoadAsync` ends before the one render, whose markup reads `Data`,
loaded and never null. A failure is answered as `.OrFail()` is (the problem to htmx, the status to a whole page); a post
fragment's validation failure, the platform's or the web's own (`return Refuse("text", "Write something first.")`), is
its form's `Refused`, answered 422. A live page's stream renders what it pushes through the same load. The build refuses
an override of `OnInitializedAsync` or `OnParametersSetAsync` on any component, whatever it awaits (`Fragment<TData>`
seals both); a component that sends nothing does its work in `OnInitialized`. What it can't see is a component of the
app's own that isn't a `ComponentBase`, which no web writes.

```razor
@* Wrong: rendered once before the platform answers, where Pong is still null *@
<p>The platform answered at @Pong!.At.</p>
@code {
    private Pong? Pong;

    protected override async Task OnInitializedAsync() =>
        Pong = await Client.SendAsync(new Ping(), Http.RequestAborted).OrFail();
}

@* Right: loaded before the one render, so Data is never null *@
@inherits Fragment<Pong>
<p>The platform answered at @Data.At.</p>
@code {
    protected override Task<Result<Pong>> LoadAsync(CancellationToken ct) => Client.SendAsync(new Ping(), ct);
}
```

## LEVEE037: A secret setting is never committed

An appsettings file is committed with the code, so what it sets every clone of the repository has, and every environment
that deploys it shares. A `[Secret]` of a settings record (an API key, a token, a password) set there is a credential
leaked to whoever reads the repository, and never one per environment. So a project's build fails when one of its
`appsettings*.json` sets one, whether its own records declare it or a project it references publishes it.
`appsettings.Development.json` is held too: a sandbox key is still a credential, and still in every clone, and so is a
test's own file, which sets its secrets in the configuration it composes with instead. The build can't tell a file
that's ignored from one that's committed, so every `appsettings*.json` in the project's directory is read. An empty value (`""`) or `null` sets nothing, so a file may still say the key is there.

```json
// Wrong: appsettings.json
{ "Acme": { "Url": "https://api.acme.example/", "Key": "acme-live-4f9a" } }

// Right: the address committed, the key from the environment (Acme__Key) or the secret store
{ "Acme": { "Url": "https://api.acme.example/", "Key": "" } }
```

In Development, `dotnet user-secrets set Acme:Key <value>` keeps one developer's key in their profile, outside the
repository; .NET's hosts read it in Development once the project has a `UserSecretsId` (`dotnet user-secrets init`). A
deployment sets it in the environment, or in the secret store its configuration reads (Azure Key Vault's provider, AWS
Secrets Manager's): Levee reads none of them itself, and the record doesn't change with where its values come from.

## LEVEE038: A read is cached by the dispatcher

A cache a handler or an adapter keeps itself (`IMemoryCache`, `IDistributedCache`, `HybridCache`) is keyed by a string,
and the string holds whatever the code that formats it remembered. Under row-level security the handler read one
tenant's rows, so a key without the tenant answers that tenant's result to the next caller whose code makes the same
string; a key formatted at two call sites is two keys; and nothing a write commits drops it, so the only invalidation is
the expiry, or an `Invalidate` call every write must remember and a rolled-back write still made. Every app writes this
cache once, and gets one of those wrong.

A read is cached by declaring it: `[Cached(Seconds = n)]` on its `[Operation]` record. The dispatcher keeps its result
after the access policy and admissions allow each call, keyed by its input, the database it read, its caller (unless
`Shared`) and its scope's partition, and drops it as soon as a write in that partition commits
([caching](caching.md)). What an adapter fetches from a vendor and a handler needs again is a read of its own, cached so.

Held in Kernel, Contracts, Domain, Application and Adapter projects: a cache declared there (a parameter, a field, a
property, a local), made there, or reached through what another type holds. What composes registers the app's
`IDistributedCache`, which kept results are stored in, and Infrastructure, which no scope's read runs in, may keep a
cache of its own (a token, a key set).

Wrong: an adapter that keeps a vendor's answer by a string.

<!-- snippet: levee038-wrong -->
```csharp
internal sealed class AcmeShippingRates(AcmeApi acme, IMemoryCache cache)
{
    public Task<decimal> RateAsync(string postcode, CancellationToken ct) =>
        cache.GetOrCreateAsync($"price:{postcode}", _ => acme.RateAsync(postcode, ct))!;
}
```
<!-- end-snippet -->

Right: the read declared cached, its handler knowing nothing of it.

<!-- snippet: cached-read -->
```csharp
// Every dashboard asks for it as it opens: kept a minute, dropped as soon as a write in the tenant commits, and one result
// for whoever in the tenant asks.
[Operation("notes.summary", "member", Summary = "How many notes the tenant has, as its dashboard shows it.")]
[Cached(Seconds = 60, Shared = true)]
public sealed record NoteSummary(string Tenant) : IOperation<NoteSummaryView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

## LEVEE039: A setting is read from its record, never by name

A setting read by name (`configuration["Acme:Key"]`, `GetValue<int>("Trials:Days")`, `GetSection("Acme").Bind(...)`,
`GetConnectionString("Reports")`, a provider's `TryGet`, `Environment.GetEnvironmentVariable("ACME_KEY")`, as a call or a
method group) is declared nowhere and checked by
nothing: a deployment that lacks it finds out at the first call that reads it, one key at a time, and the next reader
spells it differently. A setting is a `[Settings]` record's parameter
([LEVEE120](#levee120-settings-are-a-record-the-apps-composition-binds)), checked with every other as the Host starts,
and taken by constructor.

So a read by name is refused everywhere but where the app composes, where the configuration is what's being wired:

- **An `[AdapterSetup]`**: a provider's options (`configuration.GetSection("Acme:Calls").Bind(options)`).
- **In a Composition, Host or Tool, its entry point and what composes with it**: `Program` (top-level statements or a
  static `Main`), and a method, static or not, that takes what the app composes with: the service collection, a builder (a
  `Startup.ConfigureServices`), or Levee's options, a module's among them, configured inside the call that composes the app
  (`Drains(this EventsOptions events, IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)`). Being
  static isn't composing: a static method that takes neither reads at run time, and is refused.
- **Levee's generated registration**, which binds every record.

A lambda there composes too (it configures, or it's a service's factory), but one that answers a request (it takes the
`HttpContext`, or it's mapped as an endpoint or middleware: `app.MapGet("/", () => configuration["Banner"])`) runs once
the app serves, and is refused. Kernel, Contracts, Domain, Application and Infrastructure compose nothing, so a read
there is refused outright (the core's reach into the environment is LEVEE012's to refuse). A file of the app's own marked generated is held as any other. Setting a value
(`configuration["Key"] = ...`) and watching for a change (`GetReloadToken`) read nothing. A Web, a Client and a
Projection have no settings records to read from yet (a Web and a Client compose without Levee's generated
registration, and a Projection's records would be bound only where a Composition references it), so they aren't held
to it; a test builds the configuration it composes with. A read through `dynamic` isn't seen. A feature filter's own parameters
(Microsoft.FeatureManagement's `context.Parameters` in the method implementing the filter's `EvaluateAsync`, and the
configuration its `BindParameters` is handed) are its feature's definition, not a setting of the app's, so reading them
is the filter's idiom; the same filter reading the app's configuration is held as any code is.

Wrong: a handler reading its setting by name.

<!-- snippet: levee039-wrong -->
```csharp
internal sealed class GetTrialOfferHandler(IConfiguration configuration) : IOperationHandler<GetTrialOffer, TrialOfferView>
{
    public Task<Result<TrialOfferView>> HandleAsync(GetTrialOffer operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<TrialOfferView>>(new TrialOfferView(int.Parse(configuration["Trials:Days"] ?? "14"), null));
}
```
<!-- end-snippet -->

Right: the record, and the handler taking it.

<!-- snippet: settings-record -->
```csharp
// The settings a handler needs, checked as the Host starts.
[Settings("Trials")]
internal sealed record TrialSettings(int Days, string? Banner = null);
```
<!-- end-snippet -->

<!-- snippet: settings-taken -->
```csharp
// Taken by constructor, as a port is: never IConfiguration, never IOptions.
internal sealed class GetTrialOfferHandler(TrialSettings trials) : IOperationHandler<GetTrialOffer, TrialOfferView>
{
    public Task<Result<TrialOfferView>> HandleAsync(GetTrialOffer operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<TrialOfferView>>(new TrialOfferView(trials.Days, trials.Banner));
}
```
<!-- end-snippet -->

The message names the record the key would be a parameter of, from the key as it's read (`Trials:Days` is
`[Settings("Trials")]`'s `Days`), where every part of it is constant.

## LEVEE040: The database is reached through LeveeDataSource

A connection string handed to Npgsql by hand (`NpgsqlDataSource.Create(...)`, `new NpgsqlDataSourceBuilder(...)`,
`AddNpgsqlDataSource(...)`, `UseNpgsql(connectionString)`, and in a Tool `new NpgsqlConnection(...)`) connects however the
string says, and the string a deployment sets rarely says anything of TLS. Npgsql's default, `SSL Mode=Prefer`, encrypts
when the server offers it and never checks who answered, so whatever answers at the database's address (a DNS answer, a
route that isn't the one meant) is taken for the database, and is handed the role's password. Every app ends up writing
its own check of the mode at startup, or ships without one.

`LeveeDataSource.Create(configuration, environment, "<login>")` is the one way a data source is made: from the Postgres
settings, `SSL Mode=VerifyFull` outside Development, and refused if anything weakens it, by a Host's start, naming every
data source at once, or by a Tool as it's made ([TLS to Postgres](postgres.md#tls-to-postgres)).

Held in an Adapter, Infrastructure, Composition, Host or Tool project, where the app composes or connects; a connection a
Host or Composition opens of its own is [LEVEE018](#levee018-data-is-reached-only-through-the-operations-unit-of-work)'s.
EF's design-time factory (`IDesignTimeDbContextFactory`), which `dotnet ef` calls to write a migration and which connects
to nothing, is left out. A test builds what its own database connects with.

Wrong: a data source from a connection string.

<!-- snippet: levee040-wrong -->
```csharp
public static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration) =>
    services.AddSingleton(_ => NpgsqlDataSource.Create(configuration.GetConnectionString("Postgres")!));
```
<!-- end-snippet -->

Right: one from the settings, for each login the process connects as.

<!-- snippet: postgres-registration -->
```csharp
// The runtime role, never the owner: Postgres:Logins:app, on the server Postgres:Host names, over verified TLS outside Development.
services.AddSingleton(_ => LeveeDataSource.Create(configuration, environment, "app"));
services.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
```
<!-- end-snippet -->

<!-- snippet: tool-owner -->
```csharp
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is. Its content root is beside its build, where its appsettings files
// are copied, so they're read wherever it runs from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
```
<!-- end-snippet -->

What a connection string can't carry (a root certificate callback, a periodic password provider, a type mapping) goes
in `o => o.Builder = b => ...`, after the settings; what verifies the server where TLS doesn't (a proxy beside the
process) is `o.VerifiedElsewhere = "<why>"`, said every time the Host starts.

## LEVEE041: A shared cached read reads nothing of its caller

`[Cached(Shared = true)]` keeps one result for every caller in the read's scope, where the result is the same whoever
asks (a tenant's totals, a price list). A handler that reads who's asking (`context.Principal`, `context.Roles`, `context.Access`) answers something of
theirs (their own notes, what they may see), and the first caller's result would then be every caller's, past the access
policy that let each of them call. So the build refuses `context.Principal`, `context.Roles`, `context.Access` or `context.PrincipalAs<T>()` read in the
method that handles a shared cached read, its lambdas and local functions included, or in a helper of a class that
handles nothing else. A class that also handles a per-caller read may read the caller in that read's method.

Fix it by keeping each caller's result their own (take `Shared = true` off: the key holds the caller), or by answering
the same whoever asks. What the handler hands its context to (a helper, a port) is out of the build's sight: a helper
that reads the caller makes the read per caller, so it isn't shared. `context.Access` read there is held as it runs: the
read isn't kept, nor any read it's part of.

Wrong: a shared read that counts the caller's own notes.

<!-- snippet: levee041-wrong -->
```csharp
internal sealed class NoteSummaryHandler(INoteCounts counts) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView(await counts.CountWrittenByAsync(context.Principal.Subject, ct));
}
```
<!-- end-snippet -->

Right: the tenant's count, the same for every caller in it.

<!-- snippet: cached-read-handler -->
```csharp
internal sealed class NoteSummaryHandler(INoteCounts counts) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView(await counts.CountAsync(ct));
}
```
<!-- end-snippet -->

## LEVEE042: A component's image is shown through its member

An image beside a component (`empty-state.png` next to `TicketCard.razor`) is the component's: the web's Vite builds it
into AVIF and WebP at a few widths, under names it hashes, and the build gives every component in the folder a member
for it, `TicketCard.Images.EmptyState`, which `<Picture>` renders with its `width` and `height`. The file itself is
never served, so markup that names it by hand shows nothing, and renaming or removing the file still builds; a member
used where the file is gone doesn't.

So the build refuses, in a component's markup, an `<img>` whose `src` is a relative path naming an image beside it
(`empty-state.png`, `./empty-state.png?v=2`): that spelling is the image, reserved. An `<img>` inside a `<picture>` of
the markup's own, a path from the root (`/images/x.png`, which `wwwroot` serves), a URL and an expression aren't held. It
refuses a `ComponentImage` made in code (`ComponentImage.FromBuild`), whose key and size nothing checks against a file,
and an image no member can name: two files that would make one name (`logo.png` and `logo.svg`), a name with no letter
or digit, `images.png` (its class is `Images`), or any image beside a component named `Images`.

```razor
@* Wrong: in Features/Tickets/TicketCard.razor, beside empty-state.png *@
<img src="empty-state.png" alt="No tickets yet" class="h-auto w-80" />
```

Right: the member the build writes, which a rename or a removal takes with it.

<!-- snippet: web-picture -->
```razor
@* empty-notebook.png is beside this file, so the build writes NoNotes.Images.EmptyNotebook, carrying its size. *@
<div class="flex flex-col items-center gap-2 p-8 text-muted-foreground">
    <Picture Image="@NoNotes.Images.EmptyNotebook" Alt="An empty notebook" Sizes="(min-width: 40rem) 20rem, 100vw" class="h-auto w-80" />
    <p>No notes yet.</p>
</div>
```
<!-- end-snippet -->

An image the page loads as it is (a favicon, a file a vendor's script asks for) goes in `wwwroot` and is named from the
root.
## LEVEE043: Sign-in is the Host's

ASP.NET Core Identity and OpenIddict keep the users, their passwords' hashes, their tokens and the provider's clients, and
the Host's `AddLeveeHost` (`o.Identity(...)`) composes them into the Host ([Sign-in](sign-in.md)). A handler or an adapter that holds their managers
or stores (`UserManager`, `SignInManager`, `RoleManager`, an `IUserStore`, OpenIddict's application, authorization, token or
scope manager) decides who someone is past the token the Host verified, and keeps a second answer to who belongs where: a
tenant claim on the user, a role in Identity's tables, beside the scope's membership the database holds every partition's
operation to. Its store commits on its own, outside the operation's transaction, so what it changed survives the
operation's rollback, and the audit never names it.

An operation sees only its caller: `context.Principal` (or `context.PrincipalAs<T>()`), and, for a member, its roles
in the partition, `context.Roles`. Adding someone to a tenant, changing their roles or removing them is `IMemberships` in the
partition's write, which commits with it ([Security](security.md#a-subject-in-many-scopes)). Making a user, resetting a
password, locking an account are Identity's own pages, which the Host serves.

Held in Kernel, Contracts, Domain, Application, Adapter, Projection and Infrastructure projects: one held there (a
parameter, a field, a property, a local, a lambda's), made there, named by `typeof`, resolved from a container by its type,
or reached through what another type holds. What composes (Composition, a Host, a Tool) registers sign-in and sets up its
store, and a web signs in over the provider's protocol.

Wrong: an adapter that makes the user and tags their tenant.

<!-- snippet: levee043-wrong -->
```csharp
// An invite that makes the user and tags their tenant: a second answer to who belongs where, beside the scope's.
internal sealed class IdentityTeamInvites(UserManager<IdentityUser> users)
{
    public async Task InviteAsync(string email, string tenant, CancellationToken ct)
    {
        var user = new IdentityUser { UserName = email, Email = email };
        await users.CreateAsync(user);
        await users.AddClaimAsync(user, new System.Security.Claims.Claim("tenant", tenant));
    }
}
```
<!-- end-snippet -->

Right: the invite a write of the tenant's, the membership Levee's.

<!-- snippet: membership-handler -->
```csharp
internal sealed class GrantMemberHandler(IMemberships memberships) : IOperationHandler<GrantMember, Unit>
{
    // In the grant's own transaction: the membership commits with it, or not at all.
    public async Task<Result<Unit>> HandleAsync(GrantMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, Roles.Of(operation.Roles), ct);
        return Unit.Value;
    }
}

internal sealed class MyTenantsHandler(IMemberships memberships) : IOperationHandler<MyTenants, IReadOnlyList<MyTenant>>
{
    // Only the caller's own: Levee reads their subject's memberships, never another's.
    public async Task<Result<IReadOnlyList<MyTenant>>> HandleAsync(MyTenants operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyTenant>>.Success([.. (await memberships.MineAsync(ct)).Select(m => new MyTenant(m.Partition, Roles.Named(m.Roles)))]);
}
```
<!-- end-snippet -->

## LEVEE044: A signed-in caller is one record of each kind, where the app composes

A token Levee's identity provider issues names who it was issued to (`levee_caller`: a person, the platform's staff, a
client registered for a scope key or at an organization's level, the platform's own, a guest, a third-party client acting
for a member or for staff) and nothing else, and the mapping from its claims to the app's principal is generated (`LeveeSignIn.Principal`)
from the records the app marks `[SignedIn(Caller.Person)]`, `[SignedIn(Caller.Staff)]`, `[SignedIn(Caller.Client)]`,
`[SignedIn(Caller.ParentClient)]`, `[SignedIn(Caller.Platform)]`, `[SignedIn(Caller.Guest)]`, `[SignedIn(Caller.Delegate)]`
and `[SignedIn(Caller.StaffDelegate)]`. It's refused, and nothing mapped for it, where the mapping
couldn't make the record or couldn't choose one:

- **Its shape:** a person is an `IMemberPrincipal` made from `(string Subject)`, since where they belong is their
  memberships, never a claim the token carries; a client (a registered client's token, or an API key) is an
  `IScopedPrincipal` made from `(string Subject, string ScopeKey, IReadOnlySet<string> Access)`, the scope key it was
  registered or issued for, mode and all, and the access words it was given; the platform's is made from `(string Subject,
  IReadOnlySet<string> Access)`. A credential's record is an `IAccessLimitedPrincipal`, and its `Access` is the positional
  parameter's own property, never one the record declares or implements itself, so the dispatcher holds the caller to the
  words its credential carried and nothing a record could widen. A guest is an `IGuestPrincipal` made from `(string
  Subject, string ScopeKey)`, its scope its own subject, which the dispatcher holds it to whatever the policy grants; it's
  no credential's, so it carries no access words. A delegate is an `IDelegatePrincipal` made from `(string Subject, string
  ScopeKey, string Client, IReadOnlySet<string> Access)`, the member, the partition and the words they consented to, and
  the client acting for them; its `ScopeKey` and `Client` are the positional parameters' own too. An organization's client
  is an `IParentScopedPrincipal` made from `(string Subject, string ParentKey, IReadOnlySet<string> Access)`, never an
  `IScopedPrincipal`, `IMemberPrincipal` or `IDelegatePrincipal`; its `ParentKey` is the positional parameter's own, since the
  database holds each call to the parent the interface answers. Staff are made from
  `(string Subject)` and are none of these: no `IMemberPrincipal`, `IScopedPrincipal`, `IParentScopedPrincipal`,
  `IAccessLimitedPrincipal` or `IDelegatePrincipal`, since they hold no membership and no credential's scope, and the access
  policy grants them what they reach; and their `Kind` is `SubjectKind.Operator`, declared on the record
  (`=> SubjectKind.Operator`), so what they do is recorded as an operator's and left out of a drain of what customers did. A
  person's, staff's or guest's record may also take the provider's sign-in, `string SessionId`, beside the others; it's then
  made only from a token carrying one `sid`. A delegate's takes none: its session is the member's consent, not a sign-in.
  A client staff connected is an `IStaffDelegatePrincipal` made from `(string Subject, string Client, IReadOnlySet<string>
  Access)`, its `Client` and `Access` the positional parameters' own, an operator's (`Kind => SubjectKind.Operator`) as
  staff are, and none of `IMemberPrincipal`, `IScopedPrincipal`, `IParentScopedPrincipal` or `IDelegatePrincipal`; the
  mapping binds it to the connection its token carries, which Levee holds it to as it's used.
  A client's record may take the holder a key was issued for, `string Holder`, after its access words, and is then an
  `IHeldPrincipal` too, its `ScopeKey` and `Holder` each the positional parameter's own, so no record holds the caller to
  another scope or holder than its key's; a key of the scope's own makes it holding none (`""`). A record that's an
  `IHeldPrincipal` without taking it, or of another kind, is refused: only a key is issued for a holder. A client's record
  that doesn't take it makes no caller of a key issued for one (401), and no other kind is made from a token naming a holder
  ([A key issued for a resource](sign-in.md#a-key-issued-for-a-resource)).
- **Two of a kind:** a token is made one principal, so a kind has one record.
- **Where it's declared:** in Composition, or the Host where there's none (or a test that composes a Host of its own), where
  a principal is made (LEVEE021); one assembly holds them all, so a Host beside a Composition that marks them marks none.

A token of a kind the app marks no record for, or whose claims don't make one, is no one's: the mapping answers null, and
the request 401.

Wrong: a person whose tenant the token carries; or staff that are members, whose work the audit records as a customer's.

<!-- snippet: levee044-wrong -->
```csharp
// A person whose tenant the token carries: one tenant forever, and the database can't hold them to it.
[SignedIn(Caller.Person)]
public sealed record Member(string Subject, string Tenant) : Principal(Subject);
```
<!-- end-snippet -->

<!-- snippet: levee044-staff-wrong -->
```csharp
// Staff signed in as members: held to memberships they don't have, and what they do recorded as a customer's.
[SignedIn(Caller.Staff)]
public sealed record Staff(string Subject) : Principal(Subject), IMemberPrincipal;
```
<!-- end-snippet -->

Right: one record of each kind, the mapping generated.

<!-- snippet: signed-in-principals -->
```csharp
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal). Internal: Composition exposes only its registration (LEVEE014), and the Host
// and the tests see them (InternalsVisibleTo).
// A person: where they belong is their memberships, never a claim the token carries; and the provider's sign-in they came
// from (the token's sid), which a consent they give for one of the tenant's agents is held to.
[SignedIn(Caller.Person)]
internal sealed record Person(string Subject, string? SessionId = null) : Principal(Subject), IMemberPrincipal, ISessionPrincipal
{
    string ISessionPrincipal.SessionId => SessionId ?? "";
}

// A tenant's server or API key: bound to one scope key, one mode of the tenant, and to the access words it was issued; a key
// issued for one of the tenant's agents or sources, to that holder too ("" for the tenant's own).
[SignedIn(Caller.Client)]
internal sealed record TenantClient(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder)
    : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;

[SignedIn(Caller.Platform)] // the platform's own back office, limited to what it was registered for
internal sealed record BackOffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

[SignedIn(Caller.Guest)] // a visitor before it verifies: its own partition, its subject, and nothing else
internal sealed record Guest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;

// The platform's own staff, where the app's sign-in decision says so: no membership, granted by the policy, recorded as an
// operator; and the provider's sign-in they came from (the token's sid).
[SignedIn(Caller.Staff)]
internal sealed record Staff(string Subject, string SessionId) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

// A third-party client (an MCP connector) acting for a member: the one tenant and the words they consented to, and the client.
[SignedIn(Caller.Delegate)]
internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

// A third-party client (an MCP connector) the platform's staff connected: no membership and no tenant, the words they
// selected, and the client; recorded as an operator, as they are.
[SignedIn(Caller.StaffDelegate)]
internal sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

// A third-party client (an MCP connector) a member connected to a whole organization: every project under it and its own level,
// each call held to their membership of it then, the words they consented to, and the client.
[SignedIn(Caller.ParentDelegate)]
internal sealed record ConnectedOrganizationApp(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;

// An organization's server: each project under it a call names, held there by the database, and the access words it was issued.
[SignedIn(Caller.ParentClient)]
internal sealed record OrganizationClient(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;
```
<!-- end-snippet -->

## LEVEE045: A link's token is turned into a principal where the app authenticates, never checked by a handler

A Host makes principals, so a route of its own can send an operation as a `SystemPrincipal` or an `AnonymousPrincipal` it
makes there, with a link's token (a share link's, a receipt's opened from an email) in the input for the handler to
compare. The operation then authenticates, which the access policy never sees, and reads a tenant's record as the system
for anyone holding a string. Sign-in is the one operation whose credential is its input, since establishing who the
caller is is what it does, and it says so on its contract: `SignsIn = true`. So in a Host, a send of an operation whose
input carries a `[Secret]`, at any depth, as a principal made where it's sent (a `new` or `with` of a principal, inline, a
local of the same body, or a static or read-only field or property of the Host's initialized with one) is refused unless
the operation is marked `SignsIn`. A principal the app's authentication made (`LeveeSignIn.Principal(http.User)`, a
delegate's, a parameter) isn't judged.

```csharp
// Wrong: the Host makes the caller the system, and the operation checks the token
app.MapGet("/shared/{token}", (string token, Dispatcher dispatcher, CancellationToken ct) =>
    dispatcher.SendAsync(new GetSharedNote(token), new SystemPrincipal("links"), ct));

// Right: the token is the caller, made where the app authenticates, scoped to its one note; the operation names the note
app.MapGet("/shared/{token}", async (string token, ShareLinks links, Dispatcher dispatcher, CancellationToken ct) =>
    await links.PrincipalAsync(token, ct) is LinkPrincipal link
        ? Results.Ok(await dispatcher.SendAsync(new GetSharedNote(link.Note), link, ct))
        : Results.NotFound());

// Right: the operation that establishes who its caller is, declared so
[Operation("sessions.redeem", "sign-in", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, SignsIn = true)]
public sealed record RedeemSignIn([property: Secret] string Code) : IOperation<SessionView>;
```

What makes the `LinkPrincipal`, and the access policy that grants it its one note, is [LEVEE021](#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)'s
shape. Levee.Identity's own sends (a code's delivery, a guest's promotion) are the provider's, not a Host's code.

## LEVEE101: Every operation has a handler

```csharp
// Application
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(CreateNote op, OperationContext context, CancellationToken ct) { ... }
}
```

A subscription's handler is an `ISubscriptionHandler<TSub, TItem>`. `dotnet levee generate operation` writes the
contract and its handler together, a subscription's with `--subscription`.

## LEVEE102: Every operation has one handler

Two handlers for one operation means the pipeline can't know which runs. A test's own handler for one of the app's
operations would quietly replace the app's, so it's refused too: fake the port the handler uses instead. If they do different things, they are
different operations.

## LEVEE103: Operation names are unique

The name is the wire contract: the route, the MCP tool, the CLI verb, the audit's record. Rename the newer one.

An MCP tool's name is the operation's with each dot an underscore, so `billing.invoice_lines` and `billing_invoice.lines`
are one tool: two such names fail the build too, wherever a catalog is made (a composition root, a Contracts project, a
web's), each named with the type and assembly that declare it, and a module of Levee's own's with its module. The same
declaration reached by two references (a module referenced from two projects) is one, never two. A catalog made at run
time refuses the same at start.

## LEVEE104: Operations are declared whole

An operation is declared in Contracts (in Application only if it's the platform's own, `Internal = true`: a client never
sees Application; a test may declare its own), as a public, top-level, non-generic, sealed class or record with `[Operation(name, access)]` and exactly one
`IOperation<TResult>` (or `ISubscription<TItem>`): a second would have a caller sending it as one read the result of the other.

- **Name**: lowercase snake_case segments joined by dots, area first: `notes.create`, `billing.invoice_lines.list`.
- **Access**: the app's own vocabulary (`member`, `admin`, `platform-admin`); its `IAccessPolicy` decides it.
- **Errors**: the codes its handler fails with, named like operations: `notes.too_long`.
- **Subscriptions** only read: no `Effects`, no `Idempotency`, no `Errors`. Their input travels in the URL, which proxies
  and access logs keep, so it holds no `[Secret]` at any depth.
- **Typed all the way down**: no member, at any depth (fields `[JsonInclude]` adds, a base record's, a declared derived
  type's, the items of a collection of the app's own), is `object`, `dynamic`, raw JSON, `Array` or a non-generic
  collection (`ArrayList`, `Hashtable`, `ExpandoObject`). Redaction and the secret check go by type, and the wire's schema says nothing about an untyped member.
- **Contracts are written in the contract language**, small enough that a type's schema is its parameter list:
  values (strings, numbers, bool, Guid, dates and times, `Uri`, `Version`, enums, value objects); arrays, `List<T>`,
  `IReadOnlyList<T>` and their kin, and dictionaries keyed by a value; plain positional records,
  `record Line(string Sku, int Quantity)`, whose members are their parameters; and a choice of shapes, an abstract record
  with no members whose `[JsonDerivedType(typeof(Card), "card")]` subtypes are plain positional records. A contract's
  records are its own, declared beside its operations, or another Contracts project's marked `[SharedRecord]`. Anything else C# can say about a type is outside it: another
  property or field, a constructor, a base, a struct, an interface, a JSON attribute (`[JsonPropertyName]` aside). A
  checked value (an email, a positive quantity) is a value object, its converter the check. The catalog holds the same
  rule where it's made, from the wire's own metadata.
- **What the published catalog shows is what the wire does**: an enum is its members' names and nothing else, each
  written by its own name camel cased and read back as one name whatever its case, never a number or names joined by
  commas. So it isn't `[Flags]` (a set of them is a list of a plain enum), carries no System.Text.Json attribute
  (`[JsonStringEnumMemberName]`, `[JsonConverter]`) on itself or a member, and isn't carried behind a value object
  (`[ValueObject(typeof(Tier))]`: the member's type is the enum); its members each have a value of their own (an alias,
  `Big = Large`, is written by one name, so what a caller means by the other is lost) and a name of their own, told apart
  whatever its case (`Pro` and `PRO` are both `pro`); a record's members are each written under a name of their own the
  same way, and never under one the record retired (`[Retired("score")]`, which a member removed leaves behind: what was
  written with the old member, a job queued or an answer kept, would be read as the new; a choice has no members to retire);
  a choice's cases each have a discriminator of their own (two under `"x"` leave a reader no way to tell which it
  was sent; `"1"` and `1` are two), and each is a record, never a value object, an enum or another choice (the wire writes
  a case as an object carrying its `$type`, which a scalar has nowhere to put); and a member's default is a value the wire writes and reads back as itself, since `catalog.json` records it as what
  a caller that leaves the member out is read as: not a struct's zero (`Guid Id = default`, whose JSON only its converter
  knows; make it `Guid? Id = null`), not null where the member takes none (`string Note = null!`, read in as a null the
  wire refuses to write back out), not an enum value no member names, not a number JSON has none for (`double.NaN`), not
  text with half a surrogate pair.

```csharp
public enum Plan { Free, Pro, Premium = Pro }                // refused: Pro and Premium are written by one name
public enum Tier { Pro, PRO }                                // refused: both are pro on the wire
[Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }     // refused: Red | Blue has no name; a set is List<Tag>
public enum Size { Small, [JsonStringEnumMemberName("xl")] Large } // refused: a member is written by its own name, large
public sealed record Note(string Text = null!);              // refused: null where the member takes none
[Retired("score")] public sealed record Player(string Score); // refused: score is retired, so a kept int is read as this string
[Retired("score")] public sealed record Player(string Grade);  // in the language: a new shape under a name of its own
public sealed record Order(int Copies = 1, Plan Plan = Plan.Free, Guid? Batch = null, string Note = ""); // in the language
```
- **A record several modules carry is declared once**: `[SharedRecord]`, on a record (or a choice) in a Contracts project the
  others reference, whose operations then carry it as their own. It's judged in the project that declares it, whether or not
  an operation there carries it, since a constructor or a member of its own shows only in its source; every record it carries is
  marked too, a choice's cases included. It isn't Kernel's or Domain's: a type with rules of its own would be read off the wire
  without them ([a record several modules carry](value-objects.md#a-record-several-modules-carry)).

```csharp
// Acme.Contracts, which Acme.Crm.Contracts and Acme.Desking.Contracts reference
[SharedRecord] public sealed record Address(string Line1, string? Line2, string City, State State, ZipCode Zip);

// Acme.Crm.Contracts
public sealed record MoveCustomer(Guid Id, Address To) : IOperation<Unit>;
```
- **Value objects say what they write**: a type of the app's that a converter of its own writes, in the input or the
  result, declares the primitive it's written as. No schema can read a converter, so without it every client and agent
  sees the member as anything at all. A value object is one JSON scalar a schema names (a string, number, bool, Guid,
  date or time, URI; not `Unit`, which is no value, nor `Version`), one set the build, the start check and the catalog
  read (`ContractLanguage.ValueWires`), each the framework's own type, by its full name and assembly (a type of the app's
  named `Guid`, `System.Partner.Guid` or a `System.Guid` declared in the app, is the app's own): `[ValueObject(typeof(JsonElement))]` or a record would hand its converter
  whatever shape it likes, and an enum's names
  are the catalog's only where the enum is the member's own type. A value with
  members of its own is a record the serializer writes, with no converter. The converter goes on the value's type,
  never on a member, where it would outrank the type's and its check; a library's attribute deriving
  `JsonConverterAttribute` is a converter too. The contract wire holds the same at run time. The members checked, here
  and for types and secrets, are the ones System.Text.Json writes: public properties, and fields and non-public properties `[JsonInclude]`
  adds. A contract member left off the wire (`[JsonIgnore]`, with any condition) is refused: sent anyway, it would be
  skipped, not refused.

```csharp
[JsonConverter(typeof(ZipJson))]
[ValueObject(typeof(string), Pattern = "^[0-9]{5}$")]
public readonly record struct Zip(string Value);

public sealed record FindHomes([property: Description("The area's five-digit zip.")] Zip Area) : IOperation<HomeList>;
```

  A member's `[Description]` (System.ComponentModel's) is its description in every schema: the catalog's and each MCP
  tool's. A number's `[Unit]` (`[property: Unit("USD")]`: what it's counted in, the vocabulary the app's) is its unit in
  the catalog, which `dotnet levee diff` holds as it holds its type: on a member, the number's or each item's of a list of
  numbers; on a value object written as a number (`[Unit("cent")]` on its type), wherever the type is carried. One that
  names nothing, is on what isn't a number (an integer, a decimal, a floating point, a value object written as one) or a
  list of them, is on a record's type, or disagrees with its value object's own is refused, here and for a declared event
  (LEVEE119). The contract wire is Levee's, one and unconfigurable (`LeveeJson.Options`): strict, with
  numbers as numbers, so a value's JSON is its value object's own (on the type, where the build sees it) and a .NET
  type's is System.Text.Json's. A contract can't loosen it either: `[JsonNumberHandling]`,
  `[JsonUnmappedMemberHandling(Skip)]`, `[JsonExtensionData]` and `[JsonIgnore]` are refused, in the build and on the wire: a
  contract carries what's on its wire and nothing else. On the way in, a value object's converter is handed only the JSON its `[ValueObject]`
  says it writes, so a converter that would take anything can't make its schema a lie.

## LEVEE105: Operations with effects declare their idempotency

Requests are retried and jobs run at least once, so a write says what a repeat does. Almost every write has a
conventional answer:

- **An edit held to the version its caller saw** (`IVersionedOperation`) is `Idempotent`: a repeat is stale, refused
  as `store.stale`, so it changes nothing.
- **A create whose caller picks the id** is `Conflicts`: a repeat is refused, as a second insert of the same id. The
  conventional create.
- **Any other write whose repeat is harmless** (set a status, upsert by key) is `Idempotent`.
- `None` is only for a write that must never run twice and is never a job, nor sent from a process: a repeat duplicates,
  and `IJobs` and a process refuse it.
  It's the easiest way past this rule, and the wrong one: declared on every write, none of them can ever be enqueued.

```csharp
// Wrong: a write that doesn't say what a repeat does (LEVEE105)
[Operation("notes.edit", "member", Effects = Effects.Write)]
public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<NoteView>, IScopedOperation, IVersionedOperation { ... }

// Builds, but wrong too: the shortest way past the rule, and no job can ever run it
[Operation("notes.edit", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<NoteView>, IScopedOperation, IVersionedOperation { ... }

// Right: a versioned edit is Idempotent, a create with the caller's id is Conflicts
[Operation("notes.edit", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<NoteView>, IScopedOperation, IVersionedOperation { ... }

[Operation("tenants.create", "platform-admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record CreateTenant(Guid Id, string Name) : IOperation<TenantView>;
```

An operation that acts outside the platform (`Effects.External`) is `Idempotent`, always. No rollback undoes what it did
there, and everything that runs an operation runs it again: a client's retry, a job's, a process's next run, a parent
retried with what it sent. `Conflicts` and `None` hold a repeat by the database, which never sees the vendor. Through
`Levee.Http` the declaration is true by construction: an action that only reads, one idempotent by what it is, or one
held to the vendor's idempotency key taken from the operation's input. The catalog refuses the same where it's made.

```csharp
// Wrong: a charge whose repeat the database can't refuse, since the vendor has it (LEVEE105)
[Operation("cards.charge", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Conflicts)]
public sealed record ChargeCard(Guid Id, string Tenant, decimal Amount) : IOperation<Charged>, IScopedOperation { ... }

// Right: Idempotent, the vendor holding each repeat to the charge's own id as its idempotency key
[Operation("cards.charge", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ChargeCard(Guid Id, string Tenant, decimal Amount) : IOperation<Charged>, IScopedOperation { ... }
```

## LEVEE106: Every operation declares its scope

Scope is whose rows an operation may see; Postgres holds it with row-level security. Forgetting it can't silently
widen access, so each operation declares exactly one of five.

```csharp
// Scoped: the tenant (team, account) whose rows it touches
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The caller's: its credentials carry the tenant (an API key issued to one), so the input can't name another
[Operation("notes.mine", "key", CallerScoped = true)]
public sealed record MyNotes : IOperation<IReadOnlyList<NoteView>>;
// ...where the principal says it: public sealed record ApiKey(string Subject, string Tenant) : Principal(Subject), IScopedPrincipal

// Unscoped: no tenant's rows at all (a health check, a public lookup in a Shared table); anyone may run it safely
[Operation("system.ping", "anyone", Unscoped = true)]
public sealed record Ping : IOperation<string>;

// Platform: an operator's operation across every scope; the access policy decides who may
[Operation("tenants.list", "platform-admin", Platform = true)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;

// Its caller's parent's: a read of an organization's own rows, by a caller held to it (an IParentScopedPrincipal)
[Operation("texts.route", "webhook", Level = ScopeLevel.Parent)]
public sealed record RouteText(string Line, string Phone, string Keyword) : IOperation<TextRoute>;
```

`Unscoped` isn't a smaller `Platform`: platform scope sees every tenant's rows, an unscoped operation sees none.
Reaching for `Platform` because an operation touches no tenant hands every row to whoever may run it.

## LEVEE107: Every port is bound

A composition root that can't bind a port fails at the first request that needs it. Reference the Adapter project
that implements it, or write the adapter. A port that's off in some deployments gets a null-object adapter, named
and chosen by setting:

```csharp
[Port(SelectedBy = "Providers:Analytics")] public interface IAnalytics { ... }
[Adapter("posthog")] internal sealed class PostHogAnalytics(...) : IAnalytics { ... }
[Adapter("none")] internal sealed class NoAnalytics : IAnalytics { ... }
```

## LEVEE108: Every port is bound one way

- One adapter: unnamed, no `SelectedBy`.
- Several, one at a time: `[Port(SelectedBy = "Section:Key")]`, every adapter named, the setting naming one. Always
  set, never inferred: a Host's start refuses every one that's missing or names no adapter, and a Tool, which binds only
  what it uses, is refused one as the port resolves.
- Several, all at once: `[Port(Many = true)]`, taken as `IEnumerable<TPort>`; name every adapter (or none) to route
  by name with `IAdapters<TPort>`. A set has no `SelectedBy` and no `Default`: every adapter serves, so there's no one
  for a setting to choose or a fallback to stand in for.

```csharp
// Wrong
[Port(Many = true, Default = "email")] public interface IChannels { ... }

// Right: every channel serves; route by name with IAdapters<IChannels>
[Port(Many = true)] public interface IChannels { ... }
```

## LEVEE109: Named adapters adapt a port

`[Adapter]` marks an implementation of a `[Port]` (or `IRepository<T>`). On anything else it registers nothing: implement
the port it was meant to serve, or remove the attribute.

## LEVEE110: Handlers fail only with the errors their operation declares

An operation's error codes are its contract: what a client branches on, listed in the catalog beside its input and
result. A code its handler returns but doesn't declare is one no client knows to expect.

```csharp
// Contracts
[Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = [NoteErrors.TooLong, NoteErrors.Banned])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation { ... }

public static class NoteErrors
{
    public const string TooLong = "notes.too_long";
    public const string Banned = "notes.banned";
}

// Application
return Error.Validation(NoteErrors.TooLong, "A note holds 500 characters at most.");
```

Levee's own codes (`LeveeErrors`: `conflict`, `input.invalid`, `internal`, `store.contention` and the rest) need no
declaring. The build sees literal and constant codes in the handler; a code from elsewhere (a domain method, a port) that
the operation doesn't declare is logged as an error when it's returned.

In tests, `AddLeveeOperations(configuration, o => o.RefuseUndeclaredErrors = true)` turns that log into a failure: the
call answers `internal`, so the test asserting its code fails and the log says which code to declare.

Don't throw for a failure the caller should see: return it. A thrown exception is a bug: the dispatcher rolls back,
logs it once with its trace, and answers `internal` with nothing but the trace.

## LEVEE111: Access policies and admissions refuse only with the codes they declare

The access policy and admissions run before any operation, so what they refuse with can come back from every
operation. They declare it once, and the catalog lists it once (`OperationCatalog.Refusals`, `refusals` in `GET /ops`).

```csharp
[Refuses("access.tenant", "access.platform")]
internal sealed class AccessPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ...
        Error.Forbidden("access.tenant", "Not your tenant.") ...
}
```

A client that sees only Contracts (`LeveeCatalog`) doesn't see these: the policy lives where the app composes.

## LEVEE112: Every process input has one process

A queued job names only its input's type, and the worker runs the one `IProcess<TInput>` the container resolves for it.
Two processes for one input (two Application projects', a base class's subclasses, a test's beside the app's) build and
register, and which one runs an already queued job is registration order. Checked where the catalog is built, across the
composed app.

```csharp
// Wrong: two processes claim TurnStarted
internal sealed class RunTurn : IProcess<TurnStarted> { ... }
internal sealed class ScoreTurn : IProcess<TurnStarted> { ... }

// Right: one process per input; different work is a different input
internal sealed class RunTurn : IProcess<TurnStarted> { ... }
internal sealed class ScoreTurn : IProcess<TurnScored> { ... }
```

## LEVEE113: An access policy decides by scope

An input-scoped operation runs in the scope its input names, and row-level security then holds it to exactly that
scope: the one the caller picked. So the access policy decides who may act *where*, not only who may act. A policy that
grants by the access word alone (`"member" => request.Principal is Member ? null : ...`) lets any member into any tenant,
and so does one that asks only whether the scope is the platform's: `Scope.Platform` says the operation sees every
tenant's rows, not which tenant's a keyed one sees. A null `Key` is either every tenant's (`Platform`) or none
(`Unscoped`), so a policy never grants on `Key is null` alone.

```csharp
// Wrong: any member, in whatever tenant the input names
"member" => request.Principal is Member ? null : Error.Forbidden("access.members_only", "Sign in."),

// Wrong: refuses the platform's scope, then grants any member any tenant
"member" when request.Scope.Platform => Error.Forbidden("access.members_only", "Members act in a tenant."),
"member" => request.Principal is Member ? null : Error.Forbidden("access.members_only", "Sign in."),

// Right: a member, in their own tenant; the platform's scope only to its operators
"member" => request.Principal is Member m && request.Scope.Key == m.Tenant ? null : Error.Forbidden("access.tenant", "Not your tenant."),
"platform-admin" => request.Scope.Platform && request.Principal is Operator ? null : Error.Forbidden("access.platform", "Operators only."),
// Right: anyone, only where no tenant's rows are seen
"anyone" when request.Scope.Unscoped => null,
```

The build refuses a policy (outside tests) that never reads the scope's `Key`, in a member access
(`request.Scope.Key`), a property pattern (`request is { Scope.Key: var tenant }`) or a deconstruction that binds it, in its
own code: a helper of its own that takes the scope and reads `Key` counts, one elsewhere doesn't. Reading only
`Scope.Platform` doesn't count. A policy that grants nothing (every path returns one of `Error`'s refusals, or throws)
needn't read it, and neither does a grant in a branch that holds only for a caller held to a parent (a switch arm or a
condition whose pattern requires an `IParentScopedPrincipal`, never negated or or-ed with another): the database holds
that caller's work to its parent's partitions, refusing any other `scope.parent` as the unit of work opens, and Levee
never runs it across every scope ([Security](security.md#work-handed-from-a-parent-to-one-of-its-partitions)).

```csharp
// Right: an organization's line, its deliveries' caller, granted as its own case
("webhook", ConnectionUnderParent { Source: "texts" }) => null,
``` Reading it is the build's to see; comparing it rightly is the policy's, and the access
tests'.

A module's grant (`IAccessGrants`) is held the same way, by what its own `GrantsAsync` reads, or a method of its type
that it calls: a policy beside it in the same class lends it nothing. Its refusal is `false`, and a grant true only for a
caller held to a parent or a member (`request.Principal is IMemberPrincipal`) is credited as a policy's branch is. A
policy's branch that holds only where a module granted (`_ when request.ModuleGranted => null`) is credited too: the
grant was judged where it's written ([Security](security.md#a-modules-grants)).

```csharp
// Wrong: the module's system, in whatever tenant the input names
ValueTask.FromResult(request.Principal is SystemPrincipal { Subject: "acme.sso" })

// Right: the module's system, in no one's scope
ValueTask.FromResult(request.Principal is SystemPrincipal { Subject: "acme.sso" } && request.Scope is { Unscoped: true, Key: null })
```

## LEVEE114: A versioned operation writes

An edit made against what its caller saw (`IVersionedOperation<TId>`) is held to the version of one aggregate: the root
it names by its id (`RootId`). The version is the edit's precondition: the root loaded at any other version is refused
as 409 `store.stale` by the load itself, before the handler acts on it (a vendor's call, a message), and compared again
as it's written (Postgres's own `xmin` in the update's `where`). So an operation that names one has to write, since a
read can't be stale, and has to name the root, since the unit of work can't tell the root it edits from one it only
reads.

```csharp
// Wrong: a version held to nothing, on a root it doesn't name
[Operation("notes.edit", "member")]
public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<NoteView>, IScopedOperation, IVersionedOperation { ... }

// Right: it writes, names its root, and its handler loads that root, changes it through its own method, and saves
[Operation("notes.edit", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["note.empty", "note.missing"])]
public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<NoteView>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;
    uint IVersionedOperation.ExpectedVersion => Version;
    Guid IVersionedOperation<Guid>.RootId => Id;
}
internal sealed class EditNoteHandler(INotes notes, IFlush flush) : IOperationHandler<EditNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(EditNote operation, OperationContext context, CancellationToken ct)
    {
        var text = NoteText.From(operation.Text);   // the domain's own rule for a note's text
        if (!text.IsSuccess) return text.Error;
        if (await notes.FindAsync(operation.Id, ct) is not { } note) return Error.NotFound("note.missing", "There's no such note.");
        note.Edit(text.Value);
        await flush.FlushAsync(ct);   // written now, so the view carries the version just written
        return View(note);
    }
}
```

`TId` is the type the root is keyed by, and it has to key that root alone: the operation is in Contracts, which can't
name a Domain type, so the id's type is what says which root it is. Start refuses an id that keys no root, or more than
one (two roots keyed by `Guid`), or a root with a composite key; the fix is a typed id in Kernel, which Contracts may
reference:

```csharp
public readonly record struct InvoiceId(Guid Value);                              // Kernel
e.Property(i => i.Id).HasConversion(id => id.Value, value => new InvoiceId(value)); // the context
public sealed record AddLine(InvoiceId Invoice, string Item, uint Version) : ..., IVersionedOperation<InvoiceId>
{
    uint IVersionedOperation.ExpectedVersion => Version;
    InvoiceId IVersionedOperation<InvoiceId>.RootId => Invoice;
}
```

How the handler reaches the root (its repository, or a helper of Application's that holds it) is the build's to leave
alone: it's held at run time. Other roots it reads first (the customer it bills) aren't held. An edit on a version
that moved on is refused even when it would write nothing: its precondition failed. A versioned operation that creates a
root, or changes any aggregate besides the one it names, is a bug, answered `internal`: what follows in another
aggregate is an operation of its own, enqueued as a job. A change to one of the root's child rows is a change of the root:
held to the version the caller saw as the root's own is, and a child added to another root's collection changes that
aggregate, so it's refused the same way.

A write derived from a root it only read (`IReadVersionedOperation<TId>`, a summary, a recompute) is held to the version
it read the root at, as it loads and again as it commits, so an older one never lands over a newer one. It writes for
the same reason: a read answers what it read, and lands over nothing.

Wrong: a read naming the version it reads.

<!-- snippet: levee114-read-wrong -->
```csharp
// A read held to the version it reads: it writes nothing a newer version could be lost under.
[Operation("teams.roster", "member", Summary = "A team's roster, as of the version read.")]
public sealed record TeamRoster(Guid Team, string Tenant, uint Version) : IOperation<string>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Team);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}
```
<!-- end-snippet -->

Right: the write derived from it, declared a write ([Aggregates](aggregates.md#a-write-held-to-a-root-it-only-read)).

<!-- snippet: read-versioned-operation -->
```csharp
// A note of a team's roster, derived from the team as it was read: held to that version, so an older, slower one never
// lands over a newer one.
[Operation("teams.publish_roster", "member", Summary = "Writes a note of a team's roster, as of the version read.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = ["team.missing"])]
public sealed record PublishRoster(Guid Team, string Tenant, uint Version, Guid Note) : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Team);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}
```
<!-- end-snippet -->

## LEVEE115: What a job keeps is in the contract language

A process's input is stored with its job, and a step's result with its step; every later run (a retry, a snooze, a
rescue) reads them back. Outside the contract language (LEVEE104's: values, lists and dictionaries of them, plain
positional records), what's read back isn't what was stored: a property with an initializer computes again from the read
value, a member that isn't a parameter is lost, an `object` comes back as raw JSON. A step whose result can't be read back
would act on every run, since nothing it recorded holds.

```csharp
// Wrong: read back, Cents is multiplied again
public sealed record Charge(int Cents) { public int Cents { get; init; } = Cents * 100; }

// Right: the record is its parameters; what's computed is computed where it's used
public sealed record Charge(int Cents);
```

The runtime holds the same where it can see it (a constructor the wire calls, no public field), before a step acts or a
process starts.

## LEVEE116: A read answers no secret

`[Secret]` on a result means it's shown once: an issued API key, a one-time token, answered by the write that makes it
and never again. A keyed write whose result declares one is never replayed (its repeat is 409 `idempotency.replayed`),
since replaying it would show the secret twice. A read answers whatever it answers every time it's sent, so a secret in
its result (or a subscription's item), at any depth or in any subtype the contract declares, isn't shown once; and a
view a read answers is usually the one its writes answer too, so marking a member of it `[Secret]` leaves every keyed
write answering that view unreplayable, its client's retry a 409.

`[Personal]` is the other mark, and usually the one meant: personal data (a name, a phone number, a customer's
complaint) is kept out of the audit and outcomes, and answered as it is.

```csharp
// Wrong: answered by orders.get every time, and every order edit's retry is refused
public sealed record OrderView(Guid Id, [property: Personal, Secret] string Complaint, uint Version);

// Right: personal, not secret
public sealed record OrderView(Guid Id, [property: Personal] string Complaint, uint Version);

// A secret is answered by the write that makes it, in a result of its own
[Operation("keys.issue", "admin", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(Guid Id, string Tenant) : IOperation<IssuedKey>, IScopedOperation { ... }
public sealed record IssuedKey(Guid Id, [property: Secret] string Key);
```

The catalog holds the same where it's made, so one built from an assembly the build didn't judge refuses it too.

## LEVEE117: A check decides, it doesn't act

An access policy, a module's grant (`IAccessGrants`), an admission or a flag source (`IFlagSource`) decides whether a call runs. It runs for calls that are refused, for a read retried
freely, for every recheck of a stream, and for a write whose own transaction may roll back: what it sent, enqueued or
asked a vendor for would be done for a call that never ran, or done again. So it holds nothing that acts: the
dispatcher, `IJobs` (a job or a process started, or one cancelled), Oxbow's client, or a vendor's typed provider client, in its
constructor, a field or a property, alone or inside another type (`Func<IJobs>`, `Lazy<Dispatcher>`). Nor anything that
resolves services as it runs (`IServiceProvider`, `IServiceScopeFactory`, a keyed provider, an `ObjectFactory`, a class
of the app's that is one): what that reaches is whatever is asked for, which the build can't follow.

It reaches none of them through what it holds either. The rule follows the app's own classes a check takes, by their
constructors, fields and properties (`Quota(Ledger ledger)`, where `Ledger` holds `IJobs`, is refused, the message naming
the path), and a port by every adapter of it the project sees; at a composition root, a referenced project's check is
followed through the adapters only the root sees. It follows as far as the path goes, through wrappers however they
nest (`Lazy<Lazy<IJobs>>`), each type once as it's reached, so a cycle ends it. A vendor's client reached through a port is that adapter's to use: it
sends nothing but a read (`Acts.Reads`) outside an operation's handler, and a check runs as none.

What the build can't follow, the dispatcher still bounds as it runs: an interface that isn't a port (its implementation
is whatever the app registers), a port whose adapters the project doesn't reference (a check in Application, reported at
the composition root instead), a framework type's own members. A job is enqueued and a process started only from the
handler that's running; what a check sends is held to what a read may do, each check in a holder of its own; and a task a
check started acts for no call once that check returns, whatever else of its call still runs.

```csharp
// Wrong: an admission that enqueues as it admits (LEVEE117)
internal sealed class Quota(IJobs jobs, IUsage usage) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        await jobs.EnqueueAsync(new RecordUsage(context.Principal.Subject), null, ct);
        return await usage.OverAsync(context.Principal.Subject, ct) ? Error.Forbidden("quota.exceeded", "Over quota.") : null;
    }
}

// Right: the admission decides from what its port reads; the handler that does the work enqueues it
internal sealed class Quota(IUsage usage) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        await usage.OverAsync(context.Principal.Subject, ct) ? Error.Forbidden("quota.exceeded", "Over quota.") : null;
}
```

## LEVEE118: An adapter's setup is its registration's to call

What an adapter needs beyond its ports (a provider's typed client, its options, a vendor's SDK) is registered once,
wherever the app composes: a Host that composes itself, a Composition project, a Tool, a test. A method marked
`[AdapterSetup]` is that registration: the Adapter project's generated registration calls it from every root's
`AddLeveeOperations`, with the root's configuration, once per service collection however many roots compose it, so no
Host or Composition calls it, and a Host that composes itself needs no exception to LEVEE013. So it's held to what its
registration can call, and to being called by nothing else: an internal static method of an Adapter project, neither
generic nor async (the app's composition would end before what it awaits), in a type the registration can name (not a
generic type, a file-local one or one private to another), taking `(IServiceCollection services, IConfiguration
configuration)` and answering nothing or the `IServiceCollection`. A call to it written by hand, from another setup or
anywhere else in its project, is refused: it would set it up twice, and a provider registered twice is refused as the
app starts.

One taking `IConfiguration?` is handed none when the root passed none, and reads what it needs as the adapter is
resolved, so a root that never resolves the adapter (a Tool, a test of something else) composes without it. One taking
`IConfiguration` needs it: a root that passes none is told so before anything of the project is registered.

A typed client several adapters share is an Infrastructure project's, with a registration of its own that Composition,
or a Host that composes itself, calls ([providers.md](providers.md)).

```csharp
// Adapter: called by the project's registration, wherever the app composes
internal static class AcmeSetup
{
    [AdapterSetup]
    internal static void AddAcme(IServiceCollection services, IConfiguration? configuration) =>
        services.AddLeveeProvider<AcmeApi>(http => http.BaseAddress = new Uri(configuration?["Acme:Url"]
            ?? throw new InvalidOperationException("Acme:Url is Acme's base address: set it wherever Acme serves.")));
}

// Wrong: public, so a Host or Composition could register it again (LEVEE118)
[AdapterSetup]
public static IServiceCollection AddAcme(this IServiceCollection services, IConfiguration configuration) => services;
```

## LEVEE119: A product event is declared, never improvised

Every operation is a product event already: its call, committed with the audit or observed, under its catalog name.
`[ProductEvent("Invoice Issued")]` on the operation renames it, `[ProductEvent(Ignore = true)]` leaves it out (a
poll, a history read). A fact the operation doesn't say (a trial converted, a quota crossed) is an event of the
app's own, and it's a type (a first, a subject's first invoice sent, is no fact of its own: the warehouse reads it as the
earliest event of that kind): a `[ProductEvent]` record in Contracts, tracked from the handler with `context.Track`. Its
type is what the catalog names and `dotnet levee diff` holds across a deploy (a report downstream is keyed by its name
and reads its members), what the audit redacts by (`[Secret]`, `[Personal]`), and what a drain selects by. A name and a
bag of properties would compile with a typo, change shape unseen, and leak what nothing marks.

So the build holds four things:

- **`context.Track` takes a declared event, by its static type**: a `[ProductEvent]` record that isn't an operation. An
  anonymous type, `object`, a dictionary, a record without the mark, a type parameter, or an operation (whose own call
  is its event) is refused where it's tracked.
- **A declared event is a public sealed record in Contracts**, top-level and not generic, its members its parameters, in
  the contract language as an operation's are (LEVEE104's: no `object`, no raw JSON, no member besides its parameters).
  A test declares its own in its project. Its name, `[ProductEvent("Trial Converted")]` or its type's, is never empty and
  never another event's in its project; `Ignore = true` means nothing on it, since it's sent only when a handler tracks it.
- **On an operation**, a name is never empty, and never given with `Ignore = true`.
- **A drain asks an event what it is by type**: `e.Is<IssueInvoice>()`, or `o.Filter.On<IssueInvoice>()` on the
  drain, never `ProductEvent.Operation` or `ProductEvent.Event` compared to a name written by hand (`==`, `Equals`, a
  pattern, a switch). A typo compiles, and renaming the operation or its event passes the comparison by. Nor is
  `ProductEvent.SubjectKind` compared to a kind's text: the platform's own operators (the company's staff) are left out
  by `o.Filter.WithoutSubjects(SubjectKind.Operator)`, as their principal declares them. A test may compare them:
  asserting the names its events go by is what it's for.

Wrong: a name and a bag of properties, tracked as an event.

<!-- snippet: levee119-wrong -->
```csharp
public static void Imported(OperationContext context, int count) =>
    context.Track(new { Event = "Notes Imported", Count = count });
```
<!-- end-snippet -->

Right: the event declared in Contracts, and tracked by its type.

<!-- snippet: event-declared -->
```csharp
// A fact the operation itself doesn't say: a record in Contracts, its members in the contract language, marked as an input's are.
[ProductEvent("Notes Imported")]
public sealed record NotesImported(int Count, [property: Personal] string ImportedFrom);
```
<!-- end-snippet -->

<!-- snippet: event-track -->
```csharp
internal sealed class ImportNotesHandler(INotes notes) : IOperationHandler<ImportNotes, int>
{
    public async Task<Result<int>> HandleAsync(ImportNotes operation, OperationContext context, CancellationToken ct)
    {
        foreach (var line in operation.Lines)
        {
            await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, line, context.Now), ct);
        }
        // Commits with the write's audit record, so a rollback sends nothing.
        context.Track(new NotesImported(operation.Lines.Count, operation.ImportedFrom));
        return operation.Lines.Count;
    }
}
```
<!-- end-snippet -->

A drain asks by type too: `e.Is<ImportNotes>()`, or `o.Filter.On<ImportNotes>()` on the drain, never
`e.Event == "Notes Imported"`.

The catalog lists each operation's event where it isn't its catalog name (`"event": "Invoice Issued"`, or `"event":
null` when it's left out) and every declared event under `events`, its name, type and shape, and `diff` holds them as
it holds an operation's result: a renamed, removed or newly left-out event, or a change of shape a reader can't read, is
breaking ([Product events](events.md#in-the-catalog)).

## LEVEE120: Settings are a record the app's composition binds

What an app is configured with (a vendor's address and key, a limit, a feature's switch) is a record marked
`[Settings("Section")]`, its parameters its schema: each read from `Section:Parameter` (`Section__Parameter` in the
environment), required unless it's nullable or has a default, converted to its type. The project's generated
registration binds it and registers it as itself wherever the app composes, so a handler or an adapter takes it by
constructor, as it takes a port, and never reads `IConfiguration` or `IOptions`. A Host's start checks every record with
every port's setting and is refused with one message naming each key that's unset or doesn't convert
([startup checks](reference/startup-checks.md#settings)), so a deployment missing three keys finds all three before it
listens, not one at a time at their first calls.

So the build holds a record to what its registration can bind:

- **A sealed record class of its own:** top-level, internal or public, not generic, deriving nothing, its settings its
  parameters and no other property to set.
- **Each parameter one setting:** text, a number (`int`, `long`, `double`, `decimal`), a `bool`, a `TimeSpan`, a
  `Guid`, an absolute `Uri` or an enum. A part with members of its own is a record of its own, under its own section.
- **Partial, when it holds a `[Secret]`:** a record's `ToString` prints every member, so the build writes how it prints,
  each secret as `[secret]`, and a `ToString` or `PrintMembers` of its own is refused. `[Secret]` on the interface member
  a parameter implements counts as on the parameter. A secret has no default, which would be written into the source and
  the assembly and used wherever the deployment doesn't set it (a struct's `default` and `null!` included): one the app
  can do without is nullable, defaulted to `null` if at all. A secret's value
  is never in a message either, and never in a committed file ([LEVEE037](#levee037-a-secret-setting-is-never-committed)).
  A logger that writes an object's properties one by one reads the property itself: log what's needed, never the record.
- **Each key once:** the configuration reads a key whatever its case, so two parameters told apart by case (`Key`, `key`)
  are refused, and so is a name holding `__`, which the environment reads as `:` (`Acme`'s `Auth__Key` would be
  `Acme:Auth`'s `Key` there), and so is a port chosen by a key that's a record's secret (`[Port(SelectedBy = "Acme:Key")]`), whose
  refusal would quote its value.
- **Where a composition binds it:** Application (what a handler takes), the Adapter or Infrastructure project whose code
  takes it, or Composition (never a Projection, whose records a Host might reference past its Composition); a Host or a Tool only when it composes itself, since a Composition's registration doesn't
  reach a Host's records, and not in one that composes no application, where no `AddLeveeOperations` is written.
- **One record per section**, across everything the root composes, but for a provider's key
  (`KeyOf = typeof(<YourProviderApi>)`, which names a class marked `[Provider]`): it shares its section with the provider's
  other settings, so its key stays where a deployment sets it (`Acme:Key`), as long as no key is both records'
  ([LEVEE270](#levee270-a-providers-key-is-read-by-its-registration-alone)).
- **`Adapter`, when it's given, names an adapter of its own Adapter project:** the record is then bound and checked only
  where that adapter's port's setting chose it, so a deployment without the vendor sets none of its keys. While the port's
  setting is unset none is chosen, and its own refusal names the setting first.

Wrong: a record holding a secret it would print.

<!-- snippet: levee120-wrong -->
```csharp
[Settings("Acme")]
internal sealed record AcmeSettings(Uri Url, [property: Secret] string Key);
```
<!-- end-snippet -->

Right: partial, its adapter named.

<!-- snippet: provider-settings -->
```csharp
// Acme's address, and its key: each checked as the Host starts, and asked for only where Providers:ShippingRates chooses
// Acme. The key is Acme's alone (KeyOf), under the same section (Acme:Key), read by Levee for the sends that reach Acme, so
// Development, which answers Acme with its stand-in, never asks for it. A secret, it prints as one and no committed file may
// set it (LEVEE037).
[Settings("Acme", Adapter = typeof(AcmeShippingRates))]
internal sealed record AcmeSettings(Uri Url);

[Settings("Acme", KeyOf = typeof(AcmeApi), Adapter = typeof(AcmeShippingRates))]
internal sealed partial record AcmeKey([property: Secret] string Key);
```
<!-- end-snippet -->

A hosted service that takes a record is made before the start's own check runs, so resolving one that doesn't hold is
refused with the same whole message. A Tool checks its own records as it composes and the rest as it resolves them, so
one that reuses the app's composition needn't set what it never uses. A record registered by hand as
well as bound is refused, since that one would be taken unchecked: before its binding as the app composes, after it as
the app starts. Text is bound as written;
everything else is trimmed, and an enum is one of its names. A record is bound once: a changed value takes a restart.

## LEVEE121: Only a scope's read is cached

A kept result is right until a write changes what it read. Levee knows when that is for a read of one scope's rows (a
write that commits in its partition) or of what every scope shares (a write of no tenant's), so `[Cached]` is on a read
of those alone, kept from 1 second to a day (86400):

- **Not a write:** its result is what it did, once; cache the read that answers what it wrote.
- **Not a subscription:** a stream holds no one result, and its items already follow what changes.
- **Not a platform read:** it reads every scope's rows, so any write anywhere would drop it, each write contending to say
  so. Make it a read of one scope's (`CallerScoped`, `IScopedOperation`) or of what every scope shares (`Unscoped`).
- **Not found by a secret:** a kept result is found by a hash of its input, and a `[Secret]` in it (a tax id) would be in
  that hash, found again by trying each value; hashed as its marker instead, one secret's result would answer another's.
  A read found by a secret is answered each time it's asked. One whose value's own type declares a secret behind an
  interface isn't kept either.
- **Across scopes, only what no tenant owns:** `AcrossScopes = true` keeps one result for every caller in every scope,
  whatever commits, so it's on a read that's `Unscoped` and `Shared` alone; a scope's read, or one each caller is
  answered their own, would hand one tenant's or one caller's answer to all ([Caching](caching.md#kept-for-every-tenant)).

The catalog refuses the same as it's made, in the same words, for an assembly the build didn't judge.

Wrong: every tenant, cached.

<!-- snippet: levee121-wrong -->
```csharp
[Operation("tenants.list", "platform-admin", Summary = "Every tenant.", Platform = true)]
[Cached(Seconds = 300)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;
```
<!-- end-snippet -->

Right: one tenant's read, cached.

<!-- snippet: cached-read -->
```csharp
// Every dashboard asks for it as it opens: kept a minute, dropped as soon as a write in the tenant commits, and one result
// for whoever in the tenant asks.
[Operation("notes.summary", "member", Summary = "How many notes the tenant has, as its dashboard shows it.")]
[Cached(Seconds = 60, Shared = true)]
public sealed record NoteSummary(string Tenant) : IOperation<NoteSummaryView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

## LEVEE122: A contract's vocabulary describes its members

An app that keeps one vocabulary of fields declares it once, `[assembly: Vocabulary(typeof(Terms))]` on its Contracts
project, and each term describes every member of that project's contract written under its wire name, in `catalog.json`
and every schema, so no member repeats its description. A wire name then means one thing across the contract:

- **A member's own `[Description]` agrees with its term, or is left off.** One that says otherwise would show a client
  and an agent two meanings for one name. A member that means something else is named for what it is, under a wire name
  of its own.
- **`Required = true` closes the vocabulary:** every member the contract reaches (an operation's input and result, at any
  depth, and each product event) is written under one of its terms, so a new member names its term or adds one.
- **A vocabulary is a static class of `const string`s, in the project it describes,** each named as the member it
  describes is (its name camel cased, or its `[JsonPropertyName]`), each saying something, one per wire name whatever
  its case. A field that isn't a `const string` would read as a term and be none. Another project's class would be read
  from its metadata, which has none of its private terms, and the running app may load a later build of it than the
  catalog was written from.

The schemas read the same terms from the assembly as the generator reads them from the source, so `catalog.json`, MCP's
tools and `/ops` say the same of each member. A term changed is a description changed: `levee diff` lists it, never as
breaking.

Wrong: a member that says otherwise than its term.

<!-- snippet: levee122-wrong -->
```csharp
// tenant means one thing across the contract; here it says another.
[Operation("notes.count", "member", Summary = "How many notes the tenant has.")]
public sealed record CountNotes([property: Description("The tenant to count.")] string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Right: the term describes it.

<!-- snippet: vocabulary -->
```csharp
// Every member of this project's contract written as tenant or importedFrom is described by its term, in catalog.json and
// every schema, with no [Description] of its own.
[assembly: Vocabulary(typeof(Examples.Contracts.Terms))]

namespace Examples.Contracts;

public static class Terms
{
    public const string Tenant = "The tenant's key: whose rows the call reads and writes.";

    public const string ImportedFrom = "Where the notes came from, as the caller names it.";
}
```
<!-- end-snippet -->

## LEVEE123: A job's discard is an internal write of its job's scope

A job's discard (`IDiscardedAs<TDiscard>`) records what became of a job that didn't succeed, and Levee sends it once, as
the job's caller, in the scope the job was authorized in, recording it delivered as its unit commits. So it's held to
the shape that makes that true:

- **Declared on a write.** Its job's success is recorded in the job's operation's own unit, which a read doesn't commit.
- **Internal.** A client that could send it would record an end that never was.
- **A write and nothing else** (`Effects.Write`): its record covers what it did, so it acts at no vendor, and it sends no
  write of its own; what a vendor must be told is a job its handler enqueues.
- **May run again** (not `Idempotency.None`): it's sent at least once.
- **No discard of its own.**
- **The same scope kind** as its job (`IScopedOperation`, `CallerScoped`, `Unscoped`, `Platform`): the dispatcher compares
  the scope it runs in with the job's, and refuses one elsewhere.

A process declares its discard on its input, which its job stores, and is held to the same, its scope kind aside: a
process runs in the scope it was started in, whatever that was, and its discard is held to that scope as it's sent.

The catalog refuses the same as it's made, and a Host as it starts for a process's input, for an assembly the build didn't judge.

Wrong: a discard any client could send.

<!-- snippet: levee123-wrong -->
```csharp
// A client could send the discard itself, and mark a reminder failed that never was.
[Operation("notes.remind_followers", "member", Summary = "Mails the tenant's followers a reminder of a note.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RemindFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation, IDiscardedAs<RecordReminderFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    public RecordReminderFailed Discarded(JobDiscarded discarded) => new(NoteId, Tenant, discarded.ErrorCode);
}

[Operation("notes.record_reminder_failed", "member", Summary = "Records that a note's reminder didn't go out.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RecordReminderFailed(Guid NoteId, string Tenant, string Code) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Right: an internal write in the job's scope kind, made from the input and the end's codes.

<!-- snippet: job-discard -->
```csharp
// Run as a job until its attempts or its deadline run out; then the tenant is told, once, that its followers weren't.
[Operation("notes.remind_followers", "member", Summary = "Mails the tenant's followers a reminder of a note.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RemindFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation,
    IDiscardedAs<RecordReminderFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    // Made from the input and the end's codes, once: what's recorded is what every delivery sends.
    public RecordReminderFailed Discarded(JobDiscarded discarded) =>
        new(NoteId, Tenant, discarded.End, discarded.ErrorCode, discarded.MayHaveReached);
}

[Operation("notes.record_reminder_failed", "member", Summary = "Records that a note's reminder didn't go out.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordReminderFailed(Guid NoteId, string Tenant, JobEnd End, string Code, bool MayHaveReached) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

## LEVEE124: A parent's level reads, or writes the parent its input names

`Level = ScopeLevel.Parent` runs an operation at a parent's level, with no partition: the parent an
`IParentScopedPrincipal` is held to (an organization, for its webhook), or the one its input names
(`IParentScopedOperation`), which only a member of that parent reaches ([Security](security.md#membership-at-a-parents-level)).
It reads the parent's own rows (`EnableScopeParentIsolation`, `EnableScopeParentWrites`) and what every scope shares, and no
partition's:

- **A write only where its input names the parent:** a member's, held to their role there, of the parent's own rows on a
  table opened to its members (`EnableScopeParentWrites`) and its memberships and invitations
  ([Security](security.md#an-organizations-own-rows)), its records kept under the parent in columns of their own, never under
  a key a partition's records could share ([built](decisions/a-scope-at-the-parent-level.md)). A caller held to the parent by
  its credentials reads there and writes nothing: name the parent in the input for a member's write, or write in the
  partition the work goes to, which the database holds to the caller's parent.
- **Never a vendor's action:** a billed send is kept under a partition's scope, which a write at a parent's level has none of
  (`Effects.External`).
- **Not a subscription:** a stream opens no transaction for the database to hold to the parent.
- **Not `[Cached]`:** a kept read is counted by partition, and a parent's read has none.

The catalog refuses the same as it's made, in the same words, for an assembly the build didn't judge; the database and the
dispatcher hold the rest (a read's transaction is read-only and its parent pinned by the unit of work alone; a write at a
parent's level signals, sends, enqueues and starts nothing, and makes, moves or removes no partition).

Wrong: an organization's own write by its webhook, whose input names no organization.

<!-- snippet: levee124-wrong -->
```csharp
// An organization's own write at its level, sent by its webhook's hold on it: its input names no organization, so no member's
// membership there holds it, and a caller held by its credentials only reads at the organization's level.
[Operation("keywords.add", "webhook", Summary = "Adds a keyword route.", Level = ScopeLevel.Parent, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record AddKeyword(string Keyword, string Project) : IOperation<Unit>;
```
<!-- end-snippet -->

Right: a member's write naming the organization, its role there granting it; and the webhook's routing read at the
organization's level, then the write in the project it chose.

<!-- snippet: organization-rename-contract -->
```csharp
// The organization's own row, written by its member at its level: a role of theirs there grants the access, and the database writes
// only the rows of the organization their membership pins.
[Operation("organizations.rename", "owner", Summary = "Renames the organization.", Level = ScopeLevel.Parent, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RenameOrganization(string Organization, string Name) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
```
<!-- end-snippet -->

<!-- snippet: parent-level-read -->
```csharp
// What an organization's webhook sends first: at its organization's level, reading the organization's own rows (its
// keywords) and its route claims, and no project's.
[Operation("texts.route", "webhook", Summary = "Which of the organization's projects an inbound text goes to.", Level = ScopeLevel.Parent,
    Internal = true)]
public sealed record RouteText(string Line, string Phone, string Keyword) : IOperation<TextRoute>;
```
<!-- end-snippet -->

## LEVEE125: A sealed credential is a record of secrets

A credential a tenant brings (its own API key, its OAuth client) is kept on the app's own connection aggregate as
`Sealed<TCredential>`: sealed as the unit of work saves it, bound to its row, opened only as an adapter sends it
([A tenant's vendor connection](connections.md)). What's sealed is a record, and a record prints every member it has:
in a log line, an exception, a debugger's watch, a test's failure. So the record is held to one shape where it's
declared, `[Credential]`:

- **A sealed partial record:** the build writes how it prints, each `[Secret]` member as `[secret]`, as it does for a
  settings record; a `ToString` or `PrintMembers` of its own is refused.
- **Text alone, its parameters all it has:** a send reads each member from the sealed payload by name, never by running a
  getter, so every member is a `string` (`string?` where a credential may not have one) and a property no parameter sets
  (a computed `Bearer`) is refused.
- **At least one `[Secret]`:** a record with nothing secret is a setting, or a value of the entity's own.

And where it's sealed, `Sealed<T>` named or `Sealed.Of` called, its `T` is a `[Credential]` record; one from another
assembly is one Levee's generator printed there, which that assembly publishes.

Wrong: a record that prints its key, sealed on a connection.

<!-- snippet: levee125-wrong -->
```csharp
// A credential that prints its key, kept on a connection.
public sealed record AcmeAccount(string Account, string Key);

public sealed class AcmeConnection
{
    public Sealed<AcmeAccount>? Account { get; private set; }
}
```
<!-- end-snippet -->

Right: a credential record, its key a secret the build leaves out of how it prints.

<!-- snippet: credential-record -->
```csharp
// What a tenant's Acme account is, as Acme issued it: text alone, its key a secret the build leaves out of how it prints.
[Credential]
public sealed partial record AcmeAccount(string Account, [property: Secret] string Key);
```
<!-- end-snippet -->

## LEVEE126: A webhook key the connection keeps is opened by Levee

A vendor's webhook key that a connection holds (an organization's SMS line, the platform's CMS account) is a
`[Credential]` of its own on the connection's root, sealed like its API key, and the source connects from the root
(`o.ConnectFrom<TRoot, TKey>(...)`, [From a connection](inbound.md#from-a-connection)): Levee reads the row, binds the
delivery where the row's isolation puts it and opens the key there, in a transaction of its own, so no code of the app's
holds it. A `Connect` that reaches Data Protection itself (its provider, a protector, an unprotect) is how a key the app
keeps protected in a column of its own is opened by hand: a second way to the secret, beside the sealed one, with none of
its holds (the row it's bound to, where it's opened, a 503 when the key ring can't be reached).

The rule holds the shape, not the value: Data Protection reached inside the delegate assigned to `Connect` (a lambda, or
a local function or method of the same file it names or calls) fires, whatever it opens. A helper in another file, or a
port that opens the key, isn't seen; a key the app's settings hold stays `Connect`'s, read from its `[Settings]` record,
already plain where the configuration read it.

Wrong: a webhook key kept protected by the app, opened in `Connect`.

<!-- snippet: levee126-wrong -->
```csharp
// The webhook key, kept protected in a column of the app's own and opened here by hand: a second way to it, beside the seal.
public static IServiceCollection AddHooksInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<HooksInbound, VendorHook>("hooks", o => o.Connect = async (services, connection, ct) =>
        await services.GetRequiredService<IHookLines>().FindAsync(connection, ct) is ({ } organization, { } protectedKey)
            ? new InboundConnection(new HookLine($"hook/{connection}", organization), InboundBinding.UnderParent($"{connection}@{organization}", organization),
                new InboundMaterial(Convert.FromBase64String(services.GetRequiredService<IDataProtectionProvider>().CreateProtector("hooks").Unprotect(protectedKey))))
            : null);
```
<!-- end-snippet -->

Right: the key on the connection's root, sealed, and the source connecting from it.

<!-- snippet: inbound-registration -->
```csharp
// An organization's texts, read from its line: Levee binds each under the organization the line's row names, verifies it
// with the line's sealed keys and the profile it is, and processes it as the line. A line moved to another organization is
// another namespace, so what was accepted as the first's isn't processed as the second's.
public static IServiceCollection AddTextsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<TextsInbound, VendorText>("texts", o => o.ConnectFrom<TextLine, TextsWebhookKey>(
        [l => l.WebhookKeyA, l => l.WebhookKeyB], k => k.Secret, where: l => l.Enabled, account: l => l.Profile));
```
<!-- end-snippet -->

## LEVEE127: What the catalog declares, a test asserts

Strictness holds an operation's shape; only a test holds what it does, and a test can be deleted, by an agent clearing a
red build as readily as by anyone. So what must be tested follows from what's declared, and the app's PipelineTest
project is held to it, whether it references Levee.Testing or not: each operation the projects it references declare and handle (internal ones too)
sent through the dispatcher, each code an operation declares (`Errors = [...]`) asserted on that operation's send, and each
status a vendor action of a referenced adapter reads its answer by (`HttpStatusCode.NotFound => ...`) answered on that
vendor's wire. Each one no test asserts is named, with its Fix.

What counts is what a test runs, never a label: a send is `dispatcher.SendAsync(new <YourOperation>(...), ...)` (or
`SubscribeAsync`), the operation written at the send; a code is `Outcomes.Failed(result, kind, code)` on that send's result
([LEVEE128](#levee128-a-code-is-asserted-on-the-send-that-answered-it)); a status is `Answers`, `AnswersJson` or `AnswersBody` on the
wire `AddLeveeVendorWire("<provider>")` returned, kept in a field, property or local that holds nothing else. Only code a
test method runs counts (a `[Fact]`, `[Theory]`, `[Test]` or `[TestMethod]` not skipped, and the project's own methods it
calls): a helper a deleted test left behind counts for nothing.

An operation a webhook's delivery sends runs as the connection the delivery came for, which only Levee makes in
production; a test sends it as that caller, `InboundCallers.InScope(source, table, connection, scope)` (`UnderParent` for
one a parent owns; one bound to the platform runs as the system its policy grants), as [Testing it](inbound.md#testing-it)
shows. A test posting the delivery through its route counts for
none of them: processing runs whichever its payload chooses, so it would stand in for a branch it never ran
([declined](decisions/a-route-test-credits-a-hooks-operations.md)).

Wrong: the code a client branches on, asserted by no test.

```csharp
[Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["notes.too_long"])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation { ... }

// The only test sends it as it succeeds.
var created = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, ct);
Assert.True(created.IsSuccess, created.Error?.Message);
```

Right: each declared outcome asserted where a test sends it.

<!-- snippet: pipeline-test -->
```csharp
public sealed class CreateNoteTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_member_writes_a_note_in_their_own_tenant()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct);

        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal("Hello", created.Value.Text);
    }

    [Fact]
    public async Task A_member_is_refused_another_tenant()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), $"globex-{Guid.NewGuid():N}", "Hello"), ada, Ct);

        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (created.Error!.Kind, created.Error.Code));
    }

    [Fact]
    public async Task A_note_too_long_is_refused_and_nothing_is_written()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, new string('x', 2001)), ada, Ct);

        Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
        Assert.Equal(0L, await NotesIn(ada.Tenant));
    }

    // As the owner: what's there, whatever row-level security would show a caller.
    private async Task<long> NotesIn(string tenant)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from notes where \"Tenant\" = $1", owner) { Parameters = { new() { Value = tenant } } };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
```
<!-- end-snippet -->

A test project deleted whole fires nothing, so what the tests assert is in the catalog too: `dotnet levee catalog` of a
Host reads every test project of the app (unit, pipeline and browser), and `levee diff` fails when an outcome a test asserted, still declared, is
asserted by none ([What strands whom](clients.md#what-strands-whom)).

A unit or browser test is held to nothing: what an operation does is the pipeline project's to prove. A PipelineTest
project beside the app's own (Levee's own suites over a sample) sets `<LeveeSecondaryTests>true</LeveeSecondaryTests>`:
held to nothing, since the app's pipeline tests hold its outcomes, and read for the catalog all the same, so setting it
on the only pipeline project hides nothing from `diff`.

A module of Levee's own's operations (`levee.…`, [A module's operations](modules.md#a-modules-operations)) aren't the
app's to test: their handlers are its package's, tested in Levee's own suites with the release that ships them, so
composing the module adds none to what the app's pipeline tests owe. What the app decides of them (its policy's veto, an
operation it opens beyond staff) is its own code, which its tests hold as they hold the rest of its policy.

## LEVEE128: A code is asserted on the send that answered it

An operation's code is held per operation: `note.missing` asserted on a read's result says nothing of an edit that
declares it too. So `Outcomes.Failed` counts for the operation whose send answered what it's handed, and the build has
to see that send: the send itself, awaited, or a local whose declaration is the send and that nothing assigns again. A
subscription's is its `SubscribeAsync`, the call LEVEE127 names for it: a refusal as it opens is asserted on what that
answered, as a send's is. A
result handed to a helper, kept in a field, or a code that isn't a constant counts for no operation, and is refused
where it's written, so the test that thinks it holds a code doesn't stand in for one that does.

Wrong: the result handed to a helper that asserts it.

```csharp
await Refused(await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, new string('x', 2001)), ada, ct));

private static void Refused(Result<NoteView> result) => Outcomes.Failed(result, ErrorKind.Validation, "notes.too_long");
```

Right: asserted on the send's own result.

```csharp
var created = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, new string('x', 2001)), ada, ct);

Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
```

A vendor's answer is asserted through its adapter or the operation that reaches it, on the wire it was answered on; an
adapter's own test asserts what its port answers with the framework's `Assert`, since no operation was sent.

## LEVEE129: A partition is joined in its own write

`Joins = Join.Found` and `Joins = Join.Invited` make a person a member of a partition they aren't in yet, as their write's
unit of work opens: the partition's first owner, or the role an invitation to one of their verified addresses names
([Security](security.md#a-tenant-founded-by-a-person)). The membership commits with that write, in the same transaction,
pinned before anything reads, so what the handler writes is in the partition joined, by the member it made. So a joining
operation is:

- **A write:** a read commits no membership.
- **In the partition its input names:** an `IScopedOperation`, its key the partition joined, with no `CallerScoped`,
  `Unscoped`, `Platform` or `Level`: a caller's scope is a credential's, and no scope, or every one, is no partition to
  join. An invitation to an organization is accepted at its level instead (`Level = ScopeLevel.Parent` on an
  `IParentScopedOperation`, [Security](security.md#membership-at-a-parents-level)); an organization isn't founded by a
  person (`Join.Found` there), since its row is the platform's to write.
- **Not a subscription:** a stream commits nothing.

The catalog refuses the same as it's made, in the same words, for an assembly the build didn't judge; the dispatcher holds
the rest (only a person joins, `scope.member` for any other caller), and the database the turn, the collision
(`scope.taken`) and the invitation (`scope.uninvited`).

Wrong: a tenant founded in no one's scope.

<!-- snippet: levee129-wrong -->
```csharp
// A tenant founded in no one's scope: its caller would join no partition, and its first write lands in none.
[Operation("tenants.found", "person", Summary = "Founds a tenant.", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Joins = Join.Found)]
public sealed record FoundTenant(string Tenant, string Team) : IOperation<Unit>;
```
<!-- end-snippet -->

Right: the founding write in the tenant it founds.

<!-- snippet: tenant-founding-contract -->
```csharp
// A person's own new tenant: they become its owner as its unit of work opens, in the transaction its first team is formed in.
// The key is the app's to pick; one that has a member, or was ever written in, is taken (scope.taken).
[Operation("tenants.found", "person", Summary = "Founds a tenant, its caller its owner, and forms its first team.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record FoundTenant(string Tenant, string Team) : IOperation<MyTenant>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

## LEVEE130: A send id is made where the send is decided

A send id names one send the app means at a vendor, so it's made once, by the operation that decides to send, of what
durably names the send (an entity and its period, the event that calls for it), and carried as it was made: in the job's
input, through the port and the adapter, into the keyed action's key
([what a key names](providers.md#what-a-key-names)). Made anywhere on that way, it may be another each run of the send
(a job's retry, a run after a crash), and one of the entity's id alone, made in the handler that sends, takes the next
send the app means for the first: whether a note's followers hear of it once or on every edit is the decision of the
operation that queued the mail, which the handler can't see.

So every method it's carried by marks its parameter `[SendId]`: the port method's, the keyed action's (LEVEE023 refuses
a key that reads none), and a helper's between. What's passed to a marked parameter is one of:

- **A send id the method was handed:** a plain reference to a parameter of its own marked `[SendId]`.
- **In an adapter's method implementing a port's** (an Adapter or Infrastructure project, implicitly or explicitly): its
  parameter the port's method marks. The port's mark is the one its callers are held by, so a method implementing an
  interface's whose parameter isn't marked there passes on nothing handed, whatever it marks itself.
- **In an operation's handler** (Application): a member of its operation, at any depth (`operation.SendId`,
  `operation.Order.SendId`), which the operation that decided to send made.

Where text is taken, one of these that's a `Guid` is passed as its text and nothing more (`sendId.ToString()`,
`$"{sendId}"`, either in a constant format), the same each run, so an operation that carries a `Guid` keeps its contract.

Each is passed on as handed: taken by value, never written in the method (an assignment, `++`, a deconstruction,
passing it or a member of it by `ref` or `out`, a `ref` taken to it), as LEVEE023 holds a key's parameters. Anything
made there is refused: an interpolation, a `+`, a call (`Trim()`, `Guid.NewGuid()`, `context.NewId()`), a local, a
constant. The rule reads the mark, never follows values, so it holds across projects: the port is Application's, the
typed client the adapter's, and each compilation reads the other's marks. A port's parameter with no mark holds nothing
in Application, and its adapter can't pass it on to a marked action's. A call through a delegate is held by the
delegate's parameters, so a method or lambda that marks one isn't made a delegate that doesn't (a `Func` of
`payments.ChargeAsync`): call it where the send id is in hand, or declare a delegate whose parameter is marked.

Wrong: the send id made in the handler that sends.

<!-- snippet: key-made-where-sent -->
```csharp
// Wrong: the send id made where it's sent, of the note alone. Whether followers hear once per note or once per edit is
// the decision of the operation that queued this, which this handler can't see: an edit's mail would be the first's.
public Task<Result<Unit>> HandleAsync(NotifyFollowers operation, OperationContext context, CancellationToken ct) =>
    mail.SendAsync(operation.NoteId, operation.Tenant, $"note-posted:{operation.NoteId}", ct);
```
<!-- end-snippet -->

Right: the port marks it, the job's handler passes what its input carries, and the adapter passes on what the port marks.

<!-- snippet: send-id-port -->
```csharp
// What names one charge, made by the operation that decides it: every method it's carried by marks it.
[Port(SelectedBy = "Providers:Payments")]
public interface IPayments
{
    Task<Result<Unit>> ChargeAsync(Guid subscription, decimal amount, [SendId] string sendId, CancellationToken ct);
}
```
<!-- end-snippet -->

<!-- snippet: send-id-handler -->
```csharp
// The job's handler passes the send id its input carries, made where the renewal was decided.
internal sealed class ChargeSubscriptionHandler(IPayments payments) : IOperationHandler<ChargeSubscription, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChargeSubscription operation, OperationContext context, CancellationToken ct) =>
        payments.ChargeAsync(operation.Subscription, operation.Amount, operation.SendId, ct);
}
```
<!-- end-snippet -->

<!-- snippet: send-id-adapter -->
```csharp
// The adapter passes on the send id its port's method marks, as handed, to the action that keys on it.
[Adapter("acme")]
internal sealed class AcmePayments(AcmePayApi acme) : IPayments
{
    public async Task<Result<Unit>> ChargeAsync(Guid subscription, decimal amount, string sendId, CancellationToken ct) =>
        (await acme.ChargeAsync(new AcmeChargeRequest(subscription.ToString(), amount), sendId, ct)).Map(_ => Unit.Value);
}
```
<!-- end-snippet -->

## LEVEE131: An operation that names its parent runs at its level

An input that's an `IParentScopedOperation` names a parent (an organization) whose members it's for: a member reaches it
as the unit of work pins their membership of that parent, and only at its level. Declared at any other level, nothing reads
the parent it names: the operation runs in the partition, the caller's scope, no one's or every one, and the name only looks
like a check. So an input that names its parent is declared `Level = ScopeLevel.Parent`, and no other scope.

Wrong: an organization named, in no one's scope.

<!-- snippet: levee131-wrong -->
```csharp
// Names its organization, but runs in no one's scope: nothing pins the caller's membership of the organization it names.
[Operation("organizations.members", "member", Summary = "The organization's members.", Unscoped = true)]
public sealed record OrganizationMembers(string Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
```
<!-- end-snippet -->

Right: at the organization's level, its members' alone.

<!-- snippet: organization-membership-contract -->
```csharp
// An organization's own membership, at its level: its members name it, and the database pins their membership there as each
// operation opens. A role granted here reaches every project under the organization; no project's roles reach the organization.
[Operation("organizations.members", "member", Summary = "The organization's members.", Level = ScopeLevel.Parent)]
public sealed record OrganizationMembers(string Organization) : IOperation<IReadOnlyList<OrganizationMember>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

[Operation("organizations.grant", "owner", Summary = "Sets a member's roles in the organization, and so in every project under it.",
    Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantOrganizationMember(string Organization, string Subject, IReadOnlyList<MemberRole> Roles) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// The invitee's write at the organization's level, which makes them its member.
[Operation("organizations.accept", "person", Summary = "Accepts the invitation to an organization, joining it with its roles.", Level = ScopeLevel.Parent,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptOrganizationInvitation(string Organization) : IOperation<MyTenant>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// The platform's write that makes an organization: its first owner commits with it.
[Operation("organizations.create", "system", Summary = "Creates an organization, its first owner with it.", Platform = true, Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CreateOrganization(string Organization, string Owner) : IOperation<Unit>;
```
<!-- end-snippet -->

## LEVEE142: A port that runs long is called only from a long step

A port marked `[Port(RunsLong = true)]` runs for minutes outside the platform: a CLI the platform runs, a build, a
model's loop. Called from an operation's handler, it holds the handler's transaction and connection open for the whole
run; called from a process outside a step, it's unrecorded, done again on every run, and nothing tells the queue the run
is alive. So it's called only from a process's long step (`context.LongStepAsync`), which resolves its adapter for the
step alone, outside any transaction, keeps the run alive and records what it answers
([A step that runs for minutes](jobs.md#a-step-that-runs-for-minutes)).

Its value travels only as a parameter, by value: the one the step hands its lambda, or a helper's that lambda hands it
to. Nothing holds it or anything made of it (`IAdapters<IBuilds>`, `Func<IBuilds>`, a list): no field, property,
constructor's parameter, local, `ref` or `out` parameter, nor what a method answers (a factory port); no lambda or local
function captures it, since it may run once the step has ended; no locator resolves it; its adapter isn't made by hand; its members, those it inherits included, aren't made a delegate. It's handed on only as itself: not as an interface it
extends, `object` or a type parameter (a member it inherits is still called on it, `((IRuns)builds).RunAsync(t)`), since
nothing follows it there; a method or delegate handed as the step's run takes it as the port, and a pattern that names
it (`builds is { } alias`) keeps it in a local. Its instance members, those it inherits included, are only methods and
indexers, each taking a `CancellationToken`: a property's or an event's accessors can't take one, and run the adapter all
the same, so what a property would answer, or an event tell the step, is a method's (`Task<Result<string>> StartedAsync(CancellationToken ct)`).
Each method answers `Task`, `Task<T>`, `ValueTask` or `ValueTask<T>`, never `void` or anything else, so no adapter's is
`async void`, which the step couldn't wait for (an indexer's accessor is never async). A static member runs no adapter, so
it's none of this rule's: it's declared and called as any static member is. Each
is passed the token it was handed (the lambda's, or a helper's own parameter, never written: no assignment, deconstruction,
`ref` or `out`, or `ref` taken to it), as is a helper the port is handed to, never
`CancellationToken.None`, `default`, one captured from outside the step or a source of its own, so the run's timeout, the node's shutdown and the run's cancellation reach it. A
deadline of the adapter's own is linked to that token inside the adapter.

The step disposes the port's adapter as its run completes, so the port's task is the step's to wait for: awaited where
it's called, or what a function that isn't async returns, which is that function's own completion. Kept in a local,
discarded, handed to `Task.WhenAll` or `ContinueWith`, or returned where cleanup runs first (a `finally`, a `using`, a `foreach`
disposing its enumerator, which one over an array, a string or a span doesn't), it can outlive
the step: whatever runs between the call and its await may end the step first. A helper the port is handed to is
waited for the same way, so it's never `async void` or an iterator. A `nameof` names the port without running anything.

A held socket's base, `IInboundSocket`, is held the same: its port is the app's, marked, and only Levee's holder calls it
([A held socket](inbound.md#a-held-socket)).

Wrong: the build in the handler, its transaction held open for minutes. Or, in the step, the port handed on as an
interface it extends (`Run(IRuns runs, …)`), or its task left running (`_ = builds.BuildAsync(due.Repository, t);`).

<!-- snippet: levee142-wrong -->
```csharp
// Wrong: the build runs inside the handler, its transaction and connection held open for the minutes it takes.
internal sealed class RunBuildHandler(IBuilds builds) : IOperationHandler<RunBuild, string>
{
    public Task<Result<string>> HandleAsync(RunBuild operation, OperationContext context, CancellationToken ct) =>
        builds.BuildAsync(operation.Repository, ct);
}
```
<!-- end-snippet -->

Right: the port marked, called from the process's long step with the token it hands.

<!-- snippet: long-step-port -->
```csharp
// A build runs for minutes on a CLI, outside the platform: called only from a process's long step, with its token.
[Port(RunsLong = true)]
public interface IBuilds
{
    Task<Result<BuildOutcome>> BuildAsync(string repository, string commit, CancellationToken ct);
}

public sealed record BuildOutcome(string Artifact);
```
<!-- end-snippet -->

<!-- snippet: long-step -->
```csharp
internal sealed record ReleaseDue(string Tenant, string Repository, string Commit, Guid Note);

internal sealed class ShipRelease : IProcess<ReleaseDue>
{
    public async Task RunAsync(ReleaseDue due, ProcessContext context, CancellationToken ct)
    {
        // Outside any transaction, its adapter the step's own, the run kept alive as it goes and the CLI cancelled with it.
        // Recorded once it succeeds: a later run (a snooze, a rescue) gets the artifact back without building again.
        var built = await context.LongStepAsync<IBuilds, BuildOutcome>("build",
            (builds, t) => builds.BuildAsync(due.Repository, due.Commit, t), ct);
        if (!built.IsSuccess)
        {
            Fail(built.Error, context);
        }
        // What it changes in the platform is still an operation it sends.
        var noted = await context.StepAsync("note the release",
            t => context.SendAsync(new PostNote(due.Note, due.Tenant, $"Released {built.Value.Artifact}"), t), ct);
        if (!noted.IsSuccess)
        {
            Fail(noted.Error, context);
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
```
<!-- end-snippet -->

## LEVEE143: A long step calls a port marked to run long, through an adapter of its own

A long step resolves its port's adapter in a scope of its own, for the step alone, and disposes it as the step ends.
So what it calls is a port marked `[Port(RunsLong = true)]`: an ordinary port's adapter expects the unit of work an
operation's handler runs in, and a repository's aggregates are loaded and saved only in one. The adapter is the step's
own: one per step, never a set (`Many`), a singleton, an adapter that serves another port too, nor registered by hand
(an `[AdapterSetup]`'s `AddSingleton` or `Replace`), each of which would hand two steps running at once, or a handler,
the same instance and what it holds (a process it started, a credential opened into it).

The port is the one it names, never a type parameter: the step reads `[Port(RunsLong = true)]` off the port as it's
closed, which the build can't see from a generic process.

A long step is called directly, from a process's own type that no other project derives from (sealed, or not public):
the catalog publishes each process's steps from its own source, so a step made a delegate, or run from a helper type or
another project, is a result `dotnet levee diff` never holds across a deploy.

Wrong: an ordinary port in a long step.

<!-- snippet: levee143-wrong -->
```csharp
// Wrong: an ordinary port in a long step, its adapter made outside the unit of work it expects.
var quoted = await context.LongStepAsync<IQuotes, decimal>("quote", (quotes, t) => quotes.QuoteAsync(due.Sku, t), ct);
```
<!-- end-snippet -->

Right: the port marked to run long, its adapter scoped, serving it alone.

<!-- snippet: long-step-adapter -->
```csharp
// The CLI lives as long as the step: cancelled with the run, its whole tree is killed and reaped before the step ends.
[Adapter]
internal sealed class CliBuilds : IBuilds
{
    public async Task<Result<BuildOutcome>> BuildAsync(string repository, string commit, CancellationToken ct)
    {
        using var build = new Process
        {
            StartInfo = new ProcessStartInfo("make", ["release", $"REPOSITORY={repository}", $"COMMIT={commit}"]) { RedirectStandardOutput = true },
        };
        build.Start();
        try
        {
            var artifact = await build.StandardOutput.ReadToEndAsync(ct);
            await build.WaitForExitAsync(ct);
            return build.ExitCode == 0
                ? new BuildOutcome(artifact.Trim())
                : Error.Unavailable("builds.failed", $"make release exited {build.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            build.Kill(entireProcessTree: true);
            await build.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
```
<!-- end-snippet -->

## LEVEE144: A long step's result carries no secret

What a long step answers is kept with its job and read back by every later run, sealed process or not, and its adapter
is where a credential is opened. A result whose type declares a `[Secret]` would keep that credential for as long as the
job's row is kept, and hand it to the process's code on every run. So a long step answers a reference (the row its secret
is kept in, the machine's id), never the value; the adapter keeps what it opened to itself. The runtime refuses the same
before the step runs. What declares no `[Secret]` (a `string` that happens to hold one) the build can't see; a credential
handed in the step is never answered from its adapter ([LEVEE153](#levee153-whats-handed-stays-in-the-call-its-handed-to)),
and the runtime refuses a result that carries it all the same.

Wrong: the machine's access token kept as the step's result.

<!-- snippet: levee144-wrong -->
```csharp
// Wrong: the machine's access token kept as the step's result, read back by every later run.
var started = await context.LongStepAsync<IMachines, Machine>("start", (machines, t) => machines.StartAsync(due.Image, t), ct);
```
<!-- end-snippet -->

Right: the machine's id, its access token the adapter's own.

```csharp
public sealed record Machine(string Id);
```

## LEVEE145: A meter is declared by the adapter that reports it

Usage a vendor counts outside `Levee.Http` (a CLI's tokens, a socket's seconds of audio, a cost the adapter computed) is
reported through `IUsage.RecordAsync`, under a meter's name. The name is what a report downstream is keyed by and what the
`levee.usage` metric is dimensioned by, so it's a bounded set the catalog lists: each is declared, with its unit and
whether its reports are recorded, by `[Meter("assistant.tokens.input", "{token}")]` on the class that reports it, where the
vendor's units are known ([Usage an adapter meters](providers.md#usage-an-adapter-meters)).

So the build holds three things:

- **A meter is declared on an adapter-side class**: a class of an Adapter or Infrastructure project (a port's adapter, a
  provider's typed client, a transport adapters share), or a test's own. Application, the core and a web neither declare
  one nor report usage: a vendor's count is the adapter's to know.
- **It's well formed and declared once on its class**: a name of lowercase words of letters, digits and underscores
  separated by dots (at most 128 characters), a unit of printable ASCII without spaces (at most 32, OpenTelemetry's form:
  `{token}`, `s`, `USD`).
- **A name the build can see is one the reporting class declares**: a constant, either side of a conditional or a
  coalescing, a switch's arms, each declared by the class calling `RecordAsync` or one it's nested in. A shared helper
  declares what it reports itself; two classes may declare one meter, alike. A name computed at run time is held as it's
  reported, to every meter the composition declares, and refused when none does
  ([run-time checks](reference/run-time-checks.md#metered-usage)); one name declared unalike by two classes stops the
  Host's start ([startup checks](reference/startup-checks.md#metered-usage)).

Wrong: a meter the adapter doesn't declare.

<!-- snippet: levee145-wrong -->
```csharp
// Wrong: a meter the adapter doesn't declare, so nothing says its unit, and a dashboard keyed by it counts a name no one declared.
public Task<Result<Unit>> CountAsync(long tokens, CancellationToken ct) =>
    usage.RecordAsync("assistant.tokens", tokens, ct);
```
<!-- end-snippet -->

Right: each meter declared on the adapter that reports it, its unit with it.

<!-- snippet: usage-adapter -->
```csharp
// The CLI prints its answer, what it used and what that cost as JSON. The tokens are observed; the cost is recorded, so neither
// a step that fails after it nor a crash takes back what the vendor already counted.
[Meter("assistant.tokens.input", "{token}")]
[Meter("assistant.tokens.output", "{token}")]
[Meter("assistant.cost", "USD", Recorded = true)]
internal sealed class CliAssistant(IUsage usage) : IAssistant
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<Result<Draft>> DraftAsync(string prompt, CancellationToken ct)
    {
        using var cli = new Process { StartInfo = new ProcessStartInfo("assistant", ["--print", "--output-format", "json", prompt]) { RedirectStandardOutput = true } };
        cli.Start();
        AssistantAnswer answer;
        try
        {
            answer = await JsonSerializer.DeserializeAsync<AssistantAnswer>(cli.StandardOutput.BaseStream, Snake, ct)
                ?? throw new InvalidDataException("The assistant answered nothing.");
            await cli.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            cli.Kill(entireProcessTree: true);
            await cli.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        // Reported once the vendor counted it, whether or not the draft is any use. The vendor already spent it, so a report
        // that isn't recorded doesn't fail the draft: Levee logs it, counts it and says so in readiness.
        await usage.RecordAsync("assistant.tokens.input", answer.Usage.InputTokens, ct);
        await usage.RecordAsync("assistant.tokens.output", answer.Usage.OutputTokens, ct);
        // The CLI's cost is a binary double (0.0015531999999999998): read as a decimal, it's rounded once, to the
        // millionth of a dollar the app bills in, before it's reported.
        await usage.RecordAsync("assistant.cost", decimal.Round(answer.TotalCostUsd, 6, MidpointRounding.AwayFromZero), ct);
        return cli.ExitCode == 0 ? new Draft(answer.Result) : Error.Unavailable("assistant.failed", $"The assistant exited {cli.ExitCode}.");
    }

    private sealed record AssistantAnswer(string Result, decimal TotalCostUsd, AssistantUsed Usage);

    private sealed record AssistantUsed(long InputTokens, long OutputTokens);
}
```
<!-- end-snippet -->

## LEVEE150: A user's refresh token is exchanged by Levee

A refresh token is spent as it's sent: rotated by the vendor, and sent again (a retry after the wire, a job's next run,
another node refreshing at the same moment) a reuse the vendor may answer by revoking the user's grant (RFC 9700 §4.14.2).
Levee exchanges it once across nodes, its claim committed before the form leaves, and never sends one that may have
reached the vendor without an answer it could keep ([A user's consent](connections.md#a-users-consent)). A form of the
app's that sends `grant_type=refresh_token` has none of that, and keeps the token wherever the app keeps it.

The rule reads a form made where it's sent: its `grant_type` member (by `[JsonPropertyName]`, or the member's own name)
given the constant `refresh_token`. A grant Levee doesn't make (an assertion, a vendor's own) is the app's form
([A grant Levee doesn't make](providers.md#a-grant-levee-doesnt-make)).

Wrong: the member's refresh token sent by the adapter's own form.

<!-- snippet: levee150-wrong -->
```csharp
// The member's refresh token, exchanged by hand: a retry, a job's next run or another node sends it again, and the vendor
// may revoke the grant for the reuse.
[ProviderAction("token.refresh", Acts.Reads)]
public Task<Result<DriveToken>> RefreshAsync(string refreshToken, CancellationToken ct) =>
    auth.SendAsync<DriveToken>(ProviderRequest.PostForm("oauth/token", new DriveRefresh("refresh_token", refreshToken)), ct);
```
<!-- end-snippet -->

Right: the provider registered with the users' grants, and the action sending the connection's grant.

<!-- snippet: consent-client -->
```csharp
// Sent with the token Levee has for the member's consent: the action takes the grant, never a token.
[Provider("acme_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "A user's Drive is reached under their own consent, and Acme's sandbox has no consent screen to grant one")]
internal sealed partial class AcmeDriveApi(ProviderClient<AcmeDriveApi> drive)
{
    [ProviderAction("files.list", Acts.Reads)]
    public Task<Result<AcmeFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<AcmeFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal sealed record AcmeFiles(int Count);
```
<!-- end-snippet -->

## LEVEE151: A user's authorization code is exchanged by Levee

A consent's code is spent once: Levee records it before it leaves, so a callback delivered twice exchanges it once, and
keeps what it's exchanged for only while no newer consent or disconnect came. A form of the app's that sends
`grant_type=authorization_code` exchanges the code as often as the callback arrives, and keeps the refresh token it got
wherever the app keeps it. The rule reads the form as LEVEE150 does, for `authorization_code`.

Wrong: the member's code exchanged by the adapter's own form.

<!-- snippet: levee151-wrong -->
```csharp
// The member's code, exchanged by hand: a callback delivered twice exchanges it twice, and the tokens are the app's to keep.
[ProviderAction("token.code", Acts.Reads)]
public Task<Result<DriveToken>> ExchangeAsync(string code, CancellationToken ct) =>
    auth.SendAsync<DriveToken>(ProviderRequest.PostForm("oauth/token", new DriveCode("authorization_code", code, "https://app.example/drive/callback")), ct);
```
<!-- end-snippet -->

Right: the adapter begins and finishes the consent through `AuthorizationCode<TClient>`.

<!-- snippet: consent-adapter -->
```csharp
// The consent begun, finished and let go through Levee, which keeps the grant; the sends carry it.
internal sealed class AcmeDrive(AcmeDriveApi drive, AuthorizationCode<AcmeDriveApi> consents) : IDrive
{
    public Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct) => consents.BeginAsync(grant, ct);

    public Task<Result<Unit>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct) => consents.FinishAsync(callback, ct);

    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct) => consents.DisconnectAsync(grant, ct);

    public async Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct) => (await drive.FilesAsync(grant, ct)).Map(f => f.Count);
}
```
<!-- end-snippet -->

## LEVEE152: A credential is handed only to an adapter marked for it

A sealed credential that goes to what isn't an HTTP send (a CLI's environment, a socket's handshake) is handed to the
adapter that uses it, through `ICredentialHandover` ([Handed to what isn't HTTP](connections.md#handed-to-what-isnt-http)):
opened in that adapter's call, told to `ICredentialOpenings` as that adapter's, and judged as a send's is. So only an adapter
marked `[Adapter(TakesCredentials = true)]`, in an Adapter project and serving a port, takes it, in its constructor; a
handler, a process, an adapter nothing marks, or a resolution from the container that takes it would open any connection
for anything, which is the hole sealing closes. It hands the credential to itself (`this`), into a lambda written in the
call or a method of its own, and never makes `OpenAsync` a delegate: anything else is another's code handed the key while
the opening names the adapter. The runtime refuses an adapter that isn't marked, or isn't the long step's own.

Wrong: an adapter nothing marks takes the handover.

<!-- snippet: levee152-wrong -->
```csharp
// Wrong: an adapter nothing marks as trusted with the key takes the handover, so what it's handed is opened for whatever it is.
[Adapter]
internal sealed class AcmeCliExports(ICredentialHandover handover) : IAcmeExports
```
<!-- end-snippet -->

Right: the adapter marked for it, handing it to its own call.

<!-- snippet: handover-handler-adapter -->
```csharp
// In the External operation that loaded the connection, its transaction open while the CLI runs: work for seconds, not minutes.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliExports(ICredentialHandover handover) : IAcmeExports
{
    public Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct) =>
        handover.OpenAsync<AcmeAccount, string>(this, account, [a => a.Key], async (key, t) =>
        {
            using var cli = new Process { StartInfo = new ProcessStartInfo("acme", ["export", ledger]) { RedirectStandardOutput = true } };
            cli.StartInfo.Environment["ACME_KEY"] = key.Of(a => a.Key);
            cli.Start();
            var exported = await cli.StandardOutput.ReadToEndAsync(t);
            await cli.WaitForExitAsync(t);
            return cli.ExitCode == 0 ? exported.Trim() : Error.Unavailable("exports.failed", $"acme export exited {cli.ExitCode}.");
        }, ct);
}
```
<!-- end-snippet -->

## LEVEE153: What's handed stays in the call it's handed to

What a handover hands (`HandedCredential<TCredential>`, and every member read from it) lives only while the call it's
handed to runs: the adapter puts it where the vendor reads it (the environment of the process it starts, a header of the
socket it opens) and answers what it did. So a handed credential is only ever a parameter, and nothing read from it,
directly, through a local it was put in, or inside an object or a collection it was written into, is returned, kept anywhere
but that body's own locals (a field, a property, a captured local), handed to a delegate the body didn't make, or put in an
`Error` or an exception: each would answer the key to code that was never handed it. A helper of the adapter's own it's passed to is the adapter's use, trusted as the adapter
is. A long step's result that carries a handed secret is refused at run time before it's recorded, whatever its type.

Wrong: the key answered back to the handler that called the port.

<!-- snippet: levee153-wrong -->
```csharp
// Wrong: the key answered back, to the handler that called the port and whatever it answers.
handover.OpenAsync<AcmeAccount, string>(this, account, [a => a.Key], (key, t) => Task.FromResult(Result<string>.Success(key.Of(a => a.Key))), ct);
```
<!-- end-snippet -->

Right: the key in the CLI's environment, the deploy's release answered.

<!-- snippet: handover-adapter -->
```csharp
// Marked for what it's handed: the tenant's account, read as the step's caller and opened into this adapter's own call, which
// puts it in the CLI's environment and answers what it deployed, never the key.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliDeploys(ICredentialHandover handover) : IAcmeDeploys
{
    public Task<Result<Deployed>> DeployAsync(Guid connection, string commit, CancellationToken ct) =>
        handover.OpenAsync(this, connection, (TenantConnection c) => c.Account, [a => a.Account, a => a.Key],
            (account, t) => RunAsync(account, commit, t), ct);

    private static async Task<Result<Deployed>> RunAsync(HandedCredential<AcmeAccount> account, string commit, CancellationToken ct)
    {
        using var cli = new Process { StartInfo = new ProcessStartInfo("acme", ["deploy", commit]) { RedirectStandardOutput = true } };
        cli.StartInfo.Environment["ACME_ACCOUNT"] = account.Of(a => a.Account);
        cli.StartInfo.Environment["ACME_KEY"] = account.Of(a => a.Key);
        cli.Start();
        try
        {
            var release = await cli.StandardOutput.ReadToEndAsync(ct);
            await cli.WaitForExitAsync(ct);
            return cli.ExitCode == 0 ? new Deployed(release.Trim()) : Error.Unavailable("deploys.failed", $"acme deploy exited {cli.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            cli.Kill(entireProcessTree: true);
            await cli.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
```
<!-- end-snippet -->

## LEVEE154: An access word is described once, where it's declared

A person letting an app act for them reads each access word it asks for, and an operation's summary says what the code
does, not what they're allowing. So a word is described once, in the one line the consent page shows them,
`[assembly: AccessWord("member", "...")]`, beside the operations that declare it; `catalog.json` and OpenAPI
(`x-levee-access-description`) publish the same line.

- **Beside an operation of its word:** in a project at least one of whose own operations declares the word, internal
  ones included. A word several Contracts projects share is described in one of them. A line anywhere else would be
  read by a catalog that doesn't hold its operations, and missed by one that does.
- **Once:** a word described twice, in one project or in two a composition holds, would show a person one of two lines.
  The build refuses both where it sees them, and the catalog again as it's made, for an assembly the build didn't judge.
- **One line:** not blank, with no line break, written to the person consenting.

A word no line describes is built as before: most words never reach a consent page. One a third-party resource offers
(`.LeveeResource(...)`) does, so the Host doesn't start until it's described. A line changed is a description changed:
`levee diff` lists it, never as breaking.

Wrong: a line for a word no operation of the project declares.

<!-- snippet: levee154-wrong -->
```csharp
// Wrong: a line for a word no operation here declares; the notes' operations declare member.
[assembly: AccessWord("notes", "Read and change your notes.")]
```
<!-- end-snippet -->

Right: the word described beside the operations that declare it.

<!-- snippet: access-word -->
```csharp
// What a member lets a connected app do with each word a resource offers: the one line the consent page shows them.
[assembly: AccessWord("member", "Act as you in your tenant: anything a member can do there, its notes, bills, keys and connected services included.")]
```
<!-- end-snippet -->

## LEVEE158: A post fragment's [Parameter]s are its form's fields

A fragment marked `Method = FragmentMethod.Post` is rendered from its route's values and the fields its form posts: each
`[Parameter]` the route doesn't name, its own or a base's, is set from the field of its name. A form posts text, so a
field binds only what reads from text: text, a type that parses (`IParsable<T>`: a number, a `Guid`, a date, a value
object), a `Nullable<T>` of one (an empty field is null), or a `T[]`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>` or
`IEnumerable<T>` of one (a field repeated, in order). A parameter of any other type (child content, a dictionary, an
object, a `List<T>`) is never set, whatever the form posts, and nothing says so: the fragment renders as if the field
were left empty. The build refuses it, and so does the web's start ([startup checks](reference/startup-checks.md#webs)),
for a fragment the build didn't see. What isn't the form's (child content, a setting of the page) goes on the component
that renders the form, which renders the post fragment's answer in its place.

Wrong: a footer the page passed in, which the post never sets.

<!-- snippet: levee158-wrong -->
```csharp
// Wrong: the form posts its fields, and no field is ever a RenderFragment, so Footer is never set when it's posted to.
[Fragment("/{tenant}/notes/rename", Method = FragmentMethod.Post)]
public sealed partial class RenameNote : ComponentBase
{
    [Parameter] public string Tenant { get; set; } = "";

    [Parameter] public string? Text { get; set; }

    [Parameter] public RenderFragment? Footer { get; set; }
}
```
<!-- end-snippet -->

Right: the post's parameters are its route's values and its form's fields.

<!-- snippet: web-form -->
```razor
@attribute [Fragment("/{tenant}/notes", Method = FragmentMethod.Post)]
@inherits Fragment<NoteView>
@inject LeveeClient Platform

@if (Refused is not null)
{
    <NoteForm Tenant="@Tenant" Id="@Id" Text="@Text" Refused="@Refused" />
}
else
{
    <NoteForm Tenant="@Tenant" />
}

@code {
    [Parameter] public string Tenant { get; set; } = "";

    // A post's other parameters are its form's fields, by name.
    [Parameter] public Guid Id { get; set; }

    [Parameter] public string? Text { get; set; }

    // Refused by the web or by the platform (a validation failure), the form comes back as it was sent, 422, each error by
    // its field; any other failure fails the render, as OrFail does.
    protected override async Task<Result<NoteView>> LoadAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return Refuse("text", "Write something first.");
        }
        var created = await Platform.SendAsync(new CreateNote(Id, Tenant, Text), ct);
        if (created.IsSuccess)
        {
            Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))
                .Trigger(NoteEvents.Saved, new NoteSaved(created.Value.Id, created.Value.Text, created.Value.CreatedAt));
            // The overview's chart counts what was just written: its region, wherever the page shows it, fetches itself again.
            Http.Response.RefreshRegion(NoteActivity.For(Tenant));
        }
        return created;
    }
}
```
<!-- end-snippet -->

## LEVEE162: A cached read reads no verified address

`[Cached]` keeps a read's result until a write in its partition commits. What verifies an address commits in no
partition: a code redeemed on the sign-in page, a provider's latest word on a login, the Tool's persona, an account's
address confirmed elsewhere. A kept answer built from `ICallerAddresses.MineAsync` would go on saying a phone number the
person has changed, and a shared one (`Shared = true`) would say the first caller's to every caller; one built from
`IAddressHolders.HolderAsync` would name who held an address when it was filled. So the build refuses either read in the
method that handles a `[Cached]` read, its lambdas and local functions included, or in a helper of a class that handles
nothing else; a class that also handles an uncached read may read addresses in that read's method. What the handler hands
its services to, or sends, is out of the build's sight, and refused as it runs: an address read in a `[Cached]` read, or
in one its handler or admissions send, a stream's admissions send as it opens it, or a stream's handler sends as it reads
it, throws, naming the kept read.

Fix it by taking `[Cached]` off the read, or by reading the address in an operation of its own that isn't kept, beside the
cached one.

Wrong: a tenant's summary, kept for every caller, that reads the caller's addresses.

<!-- snippet: levee162-wrong -->
```csharp
internal sealed class NoteSummaryHandler(ICallerAddresses addresses) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView((await addresses.MineAsync(ct)).Count);
}
```
<!-- end-snippet -->

Right: the caller's own addresses in a read of its own, never kept.

<!-- snippet: caller-addresses-handler -->
```csharp
internal sealed class ProfileContactHandler(ICallerAddresses addresses) : IOperationHandler<ProfileContact, ProfileContactView>
{
    public async Task<Result<ProfileContactView>> HandleAsync(ProfileContact operation, OperationContext context, CancellationToken ct)
    {
        var mine = await addresses.MineAsync(ct);
        var email = mine.FirstOrDefault(a => a.Kind == AddressKind.Email);
        return new ProfileContactView(mine.FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address, email?.Address,
            email?.Verification == AddressVerification.Confirmed);
    }
}
```
<!-- end-snippet -->

## LEVEE178: Guests sign in as a record the app marks

A guest's token names its caller a guest (`levee_caller` = `guest`), and the generated mapping (`LeveeSignIn.Principal`)
makes it the app's `[SignedIn(Caller.Guest)]` record, an `IGuestPrincipal` the dispatcher holds to the guest's own
partition. An app that declares guests (`o.SignIn.Guests(...)` in its `o.Identity(...)`) and marks no guest's record still
builds and starts, and its provider still issues guests their tokens; the mapping, having no record of that kind, makes
each token no one, so every call a guest makes is answered 401. So in a Host, or a test that composes one, a `Guests(...)`
call is refused where the app maps its tokens by its `[SignedIn]` records (its own, or its Composition's) and none is a
guest's. An `IGuestPrincipal` record left unmarked is no guest's either: the message names it, and its Fix is the mark,
where the others are (moved there if it isn't), with the guest's shape where the record hasn't it.

It's judged where the build sees the mapping and the records together, by what the mapping can hand back. A guest's
principal the Host makes in a mapping of its own (a `new` of an `IGuestPrincipal`, a cast or a pattern to one, beside
`LeveeSignIn.Principal` for the rest) isn't judged, and neither is a mapping that may make one in code the build can't
see: a mapping of the Composition's or a TestSupport fixture's handed on as the Host's, a principal read from anywhere
else, a user-defined conversion. A mapping that can hand back nothing a guest's could be is: one returning only
`AnonymousPrincipal`, a person's record, or `LeveeSignIn.Principal(user) as Member`, judged as the generated mapping is
wherever it's installed (`MapLeveeOperations`, MCP's `Principal`) or reaches `LeveeSignIn.Principal`. A fixture's mapping
read and only discarded, asked about, or replaced before it's handed on maps nothing. With no mapping in the Host at all,
an unmarked record in its Composition may be made where the build can't see, so that isn't judged either.

`Guests(...)` called in a Composition or a TestSupport fixture is judged in the Host or test that calls it: the
generator publishes each member there that declares guests (directly, through another of its own, or handing a setup on
as a callback), and the refusal is at the Host's call; one that declares them only on a branch (a flag its caller passes) is
left to its caller. An app that marks no record at all, mapping by hand, isn't judged.
A guest's record with guests not declared is the app having turned them off: a token issued before still maps until it
lapses, and the provider makes no more.

```csharp
// Wrong: guests declared in the Host, and its Composition marks a person, never a guest
builder.AddLeveeHost(host => host.Identity(o => o.SignIn
    .Passkeys()
    .Guests(guest => new KeepGuestWork(guest.Partition, guest.Member))));

// Right: the guest's record, in Composition beside the others, marked
[SignedIn(Caller.Guest)] // a visitor before it verifies: its own partition, its subject, and nothing else
internal sealed record Guest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;
```

The record's shape is [LEVEE044](#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)'s, and
what a guest is, [Guests](sign-in.md#guests).

## LEVEE179: A rendered region is its fragment alone

`<HxRegion Get="..." Rendered="true">` renders its fragment with the page, as its first paint: `Get`'s component, given
the values its `For` was given, loading as the page's caller. Content written between its tags would never show, and the
region refuses it as it renders; so in a web's markup a region written `Rendered="true"` with content between its tags is
refused where it says `Rendered`.

Only what the markup proves is judged: a `Rendered` that isn't a literal `true` (`@painted`), content given as an
expression (`ChildContent="@body"`, which may be null), and markup a C# string makes are the region's to refuse as it
renders.

```razor
@* Wrong: rendered with the page, and a placeholder it would never show *@
<HxRegion Get="@NoteList.For(Tenant)" Rendered="true">
    <p>Loading</p>
</HxRegion>

@* Right: its first paint is the list itself *@
<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />

@* Right: a placeholder until the list it fetches once it's shown arrives *@
<HxRegion Get="@NoteList.For(Tenant)">
    <p>Loading</p>
</HxRegion>
```

What each kind of region shows first is in [Fragments](web.md#fragments).

## LEVEE180: Third-party clients act as a record the app marks

A token a member consents to a third-party client names its caller a delegate (`levee_caller` = `delegate`), and the
generated mapping (`LeveeSignIn.Principal`) makes it the app's `[SignedIn(Caller.Delegate)]` record, an
`IDelegatePrincipal` held to the partition and the access words the member chose. Without this rule, an app that takes
third-party clients (`o.ThirdPartyClients()` in its `o.Identity(...)`) and marks no delegate's record builds and starts,
and a client still gets its consent and its token; the mapping, having no record of that kind, makes each token no one, so the client
is listed tools and refused every call, which looks like a broken consent rather than a missing line. So in a Host, or a
test that composes one, `ThirdPartyClients(...)` is refused where the app maps its tokens by its `[SignedIn]` records
and none is a delegate's.

It's judged as [LEVEE178](#levee178-guests-sign-in-as-a-record-the-app-marks) judges guests, by what the mapping can hand
back: a delegate's principal the Host makes in a mapping of its own, or a mapping that may make one where the build
can't see, isn't judged; an `IDelegatePrincipal` left unmarked is named, its Fix the mark where the others are; a
Composition's setup that takes them is judged where the Host calls it. The Host's start doesn't judge it: it can't see
the mapping, so it would refuse a Host that makes its delegates itself.

```csharp
// Wrong: third-party clients taken, and the Composition marks a person, never a delegate
builder.AddLeveeHost(host => host.Identity(o => o.ThirdPartyClients()));

// Right: the delegate's record, in Composition beside the others, marked
[SignedIn(Caller.Delegate)] // a client a member consented to: their partition, the words they chose
internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access)
    : Principal(Subject), IDelegatePrincipal;
```

A Host that takes staff's connections (`t.Staff()`) is judged the same way for the staff delegate's record,
`[SignedIn(Caller.StaffDelegate)]`, an `IStaffDelegatePrincipal`: without it, a client staff connect is consented and refused
every call.

```csharp
// Wrong: staff's connections taken, and no record is a staff delegate's
o.ThirdPartyClients(t => t.Staff());

// Right: the staff delegate's record beside the others, an operator's
[SignedIn(Caller.StaffDelegate)]
internal sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}
```

A Host that takes a member's connection to a whole organization (`t.ParentConnections()`) is judged the same way for the
parent's delegate's record, `[SignedIn(Caller.ParentDelegate)]`, an `IParentDelegatePrincipal`: without it, a client a member
connects to their organization is consented and refused every call.

```csharp
// Wrong: whole organizations taken, and no record is a parent's delegate's
o.ThirdPartyClients(t => t.ParentConnections());

// Right: the parent's delegate's record beside the others
[SignedIn(Caller.ParentDelegate)] // a client a member connected to a whole organization of theirs
internal sealed record ConnectedOrganizationApp(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access)
    : Principal(Subject), IParentDelegatePrincipal;
```

The record's shape is [LEVEE044](#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)'s, and
what a client may do, [Third-party clients](sign-in.md#third-party-clients),
[A whole organization](sign-in.md#a-whole-organization) and
[Staff through any MCP client](sign-in.md#staff-through-any-mcp-client).

## LEVEE185: A module's model is its Adapters' to declare

A module of the app's own (its Contracts, Domain, Application and Adapters projects) keeps its records in the app's
database, in the app's one context: the unit of work, its transaction, its row-level security and its aggregates' holds
are that context's alone. The module declares its part of the model where its repositories are, in its Adapters, as a
method marked `[ModuleModel]`; its project's generated mapping publishes it, and the app's context applies it with
`modelBuilder.MapModules()` ([Postgres](postgres.md#a-modules-tables)). So it's held to what that mapping can call, and
to nothing else calling it: an internal static method of an Adapter project, neither generic nor async (a model is built
at once), in a type the mapping can name (not a generic type, a file-local one or one private to another), taking the
one `ModelBuilder` and answering nothing or that `ModelBuilder`. Public, it could be called by hand and map the module
twice, or into a model that isn't the unit of work's.

```csharp
// Wrong: public, and in reach of whatever references the module (LEVEE185)
[ModuleModel]
public static void Map(ModelBuilder modelBuilder) => modelBuilder.Entity<Checklist>(e => e.ToTable("onboarding_checklists"));

// Right: the module's Adapters, mapped by the app's context alone
internal static class OnboardingModel
{
    [ModuleModel]
    internal static void Map(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Checklist>(e =>
        {
            e.ToTable("onboarding_checklists");
            e.HasKey(c => c.Id);
            e.HasScopeIsolation(c => c.Tenant);
        });
}
```

## LEVEE186: A module's model is mapped by the app's context

A module's tables are in the unit of work only if the app's context maps them, in its own `OnModelCreating`, so that
every model of it (the Host's, the Tool's, `dotnet ef`'s as it writes a migration, `HoldAggregates`') has them. A model
customizer swapped in, a second context, or the module's mapping applied by a Host's registration would reach the Host's
model alone: `dotnet ef` would write no table for them, `HoldAggregates` hold none, and the module's repositories fail
as they run. So the Adapter project that declares the app's context references the module's Adapters, and each context
it declares (but a library's `[SeparateContext]` store) calls `modelBuilder.MapModules()` on the `ModelBuilder` its
`OnModelCreating` is given, as a statement of its body and never under a condition (one model of the context would have
the module and another not), or inherits an `OnModelCreating` that does. `MapModules()` is generated in every project
that declares the app's context, applying every module it references, none before its first: `dotnet levee new`'s
context calls it from the start, so a module's reference is the only edit its first module takes.

The same holds where the app composes: wherever `AddLeveePostgres<T>()` makes `T` the unit of work, every module the
project sees is one `T`'s project maps; and a composition root (a Composition, a Host or Tool that composes itself)
refuses a module none of the contexts it composes maps.

```csharp
// Wrong: the project references the Onboarding module, and its context maps none of it (LEVEE186)
protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();

// Right
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.AddLeveeAudit();
    modelBuilder.MapModules();
}
```

## LEVEE188: A web's client sends every Contracts catalog it references

A web's client finds each operation it sends in the catalog it was given, and one that isn't there is
`operation.unknown`, refused as it's sent, never by the build. A web that references a module's Contracts beside the
app's sends both, so a client typed by one of them (a Contracts project's `LeveeCatalog.Catalog`) compiles and then
refuses every operation of the other. So in a Web project that references more than one Contracts catalog, one of them
given to `AddLeveeClient` or a `LeveeClient` is refused. A web that runs is generated `LeveeWebCatalog.Catalog`
(`using Levee.Generated;`), every public operation of every Contracts project it references, composed from the catalog
each already publishes; a shared Web project has none, as it can't know which webs reference it, so one that registers
the client takes the catalog as a parameter, each web passing its own.

Wrong, in a web that references `Examples.Billing.Contracts` too:

<!-- snippet: levee188-wrong -->
```csharp
// The web references Examples.Billing.Contracts too: its operations would be refused as they're sent.
services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = platform);
```
<!-- end-snippet -->

Right:

<!-- snippet: web-client -->
```csharp
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
```
<!-- end-snippet -->

Only what's provably short is judged: a web referencing one catalog sends all of it, a catalog read for what it lists
(`LeveeCatalog.Catalog.All`) types no client, and one passed through a method of the app's own (a shared project's
`AddPlatform(services, catalog)`) isn't followed, in either project: the web passing its `LeveeWebCatalog.Catalog` there
is the shape. A Client project (another service, a CLI) is typed by its Contracts project's catalog as before.

## LEVEE189: An isolation's schema is named

Every isolation compares its key with the owner column's own text, byte for byte, whatever the column's type: cast to
the type, or compared under the column's collation, `01` and `1`, a uuid upper case or in braces, or text a
case-insensitive collation takes as one would each reach the same tenant's rows. So the installers take no column type
any more, and the place it had, third, is the schema Levee's functions are in. A call written before 0.15.0 still
compiles, and names a schema that isn't Levee's: its migration fails as it runs, or, replayed on a database where such a
schema exists, reads another installation's functions. So a schema given to `EnableScopeIsolation`,
`EnableScopePartitionIsolation`, `EnableScopePartitionReadOnly`, `EnableScopeParentIsolation` or the `LeveeSchema`
methods they print is given by name.

Wrong:

<!-- snippet: levee189-wrong -->
```csharp
// The column's type, as it was written before 0.15.0: the third place is now the schema Levee's functions are in.
migrationBuilder.EnableScopeIsolation("invoices", "TenantId", "uuid");
```
<!-- end-snippet -->

Right, a uuid's column or a string's alike:

<!-- snippet: scope-isolation -->
```csharp
migrationBuilder.EnableScopeIsolation("notes", "Tenant"); // a tenant's operations see and write only its rows
```
<!-- end-snippet -->

A schema of Levee's own is named, `EnableScopeIsolation("billing.invoices", "tenant_id", schema: "billing")`. The
column itself is a key's: text or varchar, a uuid, or an integer; the installer refuses another type, whose text isn't
one spelling of each value ([Postgres & RLS](postgres.md#setup-as-the-owner)).

A call written before 0.15.0 on a column of another type (`"numeric"`) can't just lose the argument: replayed on a new
database, the migration that made the column would install on it and be refused, before the later migration the Host's
start names moves the column. So the call comes out of that migration, and the later one makes it after the move: Levee's
policy dropped if it's there, the column moved to `bigint` where every owner is a whole number in its range (else `text`,
one spelling per owner), then the installer, as the start prints it. The database that ran the old migration is
unchanged by the edit.

## LEVEE193: A unit test reaches no database, container, Host or browser

A unit test runs before every commit, so it has to be fast: no Docker, no SQL, no Host, no browser. Kept in a project
of its own (`<LeveeRole>UnitTest</LeveeRole>`), that's a build guarantee rather than a trait convention that drifts. A
faked database is refused on purpose: EF Core's in-memory provider runs no row-level security, and SQLite none of
Postgres's, so a test that passes on one proves nothing about isolation. Anything that touches persistence belongs in
the pipeline project, which runs it on Postgres as the app's role.

So a UnitTest project that references `Levee.Testing`, Testcontainers, Npgsql, EF Core (any provider, in-memory and
SQLite included), another database client (`Microsoft.Data.SqlClient`, `Microsoft.Data.Sqlite`, `System.Data.*`,
MySqlConnector, MySql.Data, Oracle's, MongoDB's, Dapper), Oxbow, `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory`, the app's Host composed whole) or Playwright
fails the build, whether the project names it or a project it references brings it: a TestSupport project carrying a
`PipelineFixture` can't be a unit test's, and an Adapter project whose `DbContext` brings EF Core is the pipeline test's
to reference. A package a referenced project keeps out of the compile (`PrivateAssets="compile"`) is judged by what the
test's run loads. A UnitTest project also references no Host, Composition or Tool (LEVEE002): what composes the app is
the pipeline test's, and a unit test composes nothing.

```xml
<!-- Wrong: a unit test of a repository, on EF Core's in-memory provider (LEVEE193) -->
<PropertyGroup>
  <LeveeRole>UnitTest</LeveeRole>
</PropertyGroup>
<ItemGroup>
  <ProjectReference Include="../../src/Acme.Adapters/Acme.Adapters.csproj" />
  <PackageReference Include="Microsoft.EntityFrameworkCore.InMemory" />
</ItemGroup>
```

Right: the domain's rules, a handler's logic or a contract's shape in the unit project, referencing Application (and
what it references); the repository's test in the pipeline project, sent through the `Dispatcher` on the
`PipelineFixture` ([Testing](testing.md#three-test-projects)):

```xml
<PropertyGroup>
  <LeveeRole>UnitTest</LeveeRole>
</PropertyGroup>
<ItemGroup>
  <ProjectReference Include="../../src/Acme.Application/Acme.Application.csproj" />
</ItemGroup>
```

A fake several unit tests share (a clock, a port's in-memory stand-in) goes in a TestSupport project that references
none of these, which a unit test may reference.

## LEVEE194: A pipeline test drives no browser

The pipeline project runs in CI as a job of its own, on one container and one Host, and a browser needs its own install
(Playwright's engines) and its own job. A Playwright test in the pipeline project joins that job to a browser's, so a
PipelineTest project that references Playwright fails the build.

```xml
<!-- Wrong (LEVEE194) -->
<PropertyGroup>
  <LeveeRole>PipelineTest</LeveeRole>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Microsoft.Playwright" />
</ItemGroup>
```

Right: the test in the BrowserTest project (`<LeveeRole>BrowserTest</LeveeRole>`), beside the web's page tests, where
Playwright drives the web served on a port ([Testing](testing.md#three-test-projects)).

## LEVEE196: A Host maps each Host part it references

A module's Host part holds what only a Host may serve: its pages, the callbacks a provider or a browser comes back to,
its endpoints and middleware. Referenced alone, none of it is mapped, and whatever comes back to it is answered 404 as
the Host runs: at a tenant's first sign-in, not at its build. So a Host that references a Host part calls one of its
mappings, a public `Map…` extension of the part on `IEndpointRouteBuilder` (or `IApplicationBuilder`, for middleware),
named as ASP.NET's and Levee's are (`MapGet`, `MapLeveeOperations`). Registering its services (`AddOnboardingPages()`) or
calling another of its helpers isn't mapping it. A part with several mappings (its public pages, an admin's) is mapped
once the Host calls one: two Hosts may each serve some of it. A part that declares none is told the conventional one.

```csharp
// Wrong: the Host references Examples.Onboarding.Host, and maps nothing of it (LEVEE196)
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User));

// Right: the part's mapping, with the caller the Host makes every request's
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User));
app.MapOnboarding(http => LeveeSignIn.Principal(http.User));
```

A mapping may be generic, called with the type it maps (`MapTenantHooks<TSource>`); the Fix names it with a placeholder
for that type.

The Host side of a module of Levee's own (sign-in, API keys, a vendor's deliveries) is activated and mapped by what the
Host is generated from its references: `AddLeveeHost` where it registers its services, each side's choices in it, and
`MapLeveeHost` where it maps. A Host that references one and calls neither fails the build, and so does one that calls a
side's own `Add…` or `Map…` beside them: the side would be activated or mapped twice, each time with other choices. The
Fix says where each call's choices go. A Host side Levee doesn't generate for (a test's own module) is held as a Host part,
mapped and activated by its own calls.

```csharp
// Wrong: the Host activates sign-in and API keys itself, and maps a vendor's deliveries itself (LEVEE196)
builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, o => o.SignIn.Passkeys()).AddLeveeApiKeys();
app.MapLeveeIdentity();
app.MapLeveeWebhook<TextsInbound>("/webhooks/texts/{connection}");

// Right: the Host's generated activation, every side's choices in it
builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passkeys()).ApiKeys().Webhook<TextsInbound>("/webhooks/texts/{connection}"));
app.MapLeveeHost();
```

## LEVEE197: A grant or start check its registration can name

A module's `IAccessGrants` (in its Application) and its `IStartCheck`s (in its Application or Adapters) are composed by
its project's generated registration, as its handlers are, so nothing else registers them. One the registration can't
name (private to the type it's in, file-local, or generic with nothing to close it), or a struct, which the container
composes only as a class, would never be asked, and nothing would say so: a grant whose words every call is then
refused, a check that never runs.

```csharp
// Wrong: private to the type it's in, so the registration can't register it (LEVEE197)
internal static class Billing
{
    private sealed class CurrencyAtStart : IStartCheck { ... }
}

// Right
internal sealed class CurrencyAtStart : IStartCheck { ... }
```

## LEVEE198: A Host part's module is composed

A Host part sends its module's operations through the `Dispatcher`, which knows only what the Host's composition root
(its Composition, or the Host itself) composed. A Host referencing the part and not the module (the one reference to its
Adapters left out) builds, maps the part, and refuses each send as it's made (`operation.unknown`). So every public
operation of each Contracts project a Host part sends is one the Host's root serves.

```xml
<!-- Wrong: the Host references the module's Host part, and nothing composes the module (LEVEE198) -->
<ProjectReference Include="../Acme.Billing.Host/Acme.Billing.Host.csproj" />

<!-- Right: and the module composed, from the project declaring the app's context where it has tables, else the root -->
<ProjectReference Include="../Acme.Billing.Adapters/Acme.Billing.Adapters.csproj" />
```

The Host side of a module of Levee's own serves that module, so the Host's composition root (its Composition, or the Host
itself) composes it, by the one reference to the module's package from the project that declares the app's context;
otherwise what the Host side serves finds none of it.

## LEVEE205: A provider declares what it uses in dev

Every app ends up needing its vendors answered on a developer's machine, and the shape it converges on without a rule is
a branch in the handler (`if (IsDevelopment())`, an `enabled` flag) that production never runs and a reader has to find.
So a provider says on its declaration what its sends reach in Development: a stand-in its adapter declares beside it, the
default, whose interface Levee generates from the actions (an action without an answer doesn't build); or one of five
other ways, each seen where the provider is declared and by the architecture model
([In development](providers.md#in-development)).

The rule reads each `[Provider]` of a project that ships: with `Dev` unset (or `DevUses.StandIn`), the project declares
a `[StandIn(typeof(TheProvider))]` class with no scenario. A provider whose every action is a declared delivery is
answered by its captures, and needs none.

Wrong: nothing says what answers it in Development.

<!-- snippet: levee205-wrong -->
```csharp
// Wrong: nothing says what answers it in Development, so a handler grows an if (IsDevelopment()) around it.
[Provider("zip_lookup")]
internal sealed class ZipApi(ProviderClient<ZipApi> zips)
{
    [ProviderAction("zips.find", Acts.Reads)]
    public Task<Result<ZipPlace>> FindAsync(string zip, CancellationToken ct) =>
        zips.SendAsync<ZipPlace>(ProviderRequest.Get($"zips/{Uri.EscapeDataString(zip)}"), ct);
}
```
<!-- end-snippet -->

Right: a stand-in beside it, each action answered as the vendor would answer it.

<!-- snippet: provider-standin -->
```csharp
// Acme in Development: each action answered as Acme would answer it, back through the provider's pipeline (its retries,
// records and logs), so no handler asks which environment it's in.
[StandIn(typeof(AcmeApi))]
internal sealed class AcmeStandIn : IAcmeApiStandIn
{
    public StandInAnswer<AcmeRate> Rate(StandInRequest request) => request.Path switch
    {
        "rates/000" => Vendor.NotFound(),
        var path => new AcmeRate(path["rates/".Length..], 4.95m),
    };
}

// Another answer a run chooses, with no code changed: dotnet levee dev --scenario acme=rate_limited.
[StandIn(typeof(AcmeApi), Scenario = "rate_limited")]
internal sealed class AcmeRateLimited : IAcmeApiStandIn
{
    public StandInAnswer<AcmeRate> Rate(StandInRequest request) => Vendor.RateLimited(TimeSpan.FromSeconds(30));
}
```
<!-- end-snippet -->

## LEVEE206: Drop is for a provider that answers nothing

`DevUses.Drop` answers every action as sent and sends nothing: right for a pixel or a beacon, whose caller reads nothing
back. An action that answers a record would hand its caller a success with nothing in it, which is neither what the
vendor does nor what an outage does; and an SDK reads its answer itself, so no answer Levee makes up is one it's held to.
`DevUses.Off` and `Drop` promise opposite things to the caller (one fails, one succeeds), so which one a provider takes
is its declaration's to say, and `Drop` only where nothing is read.

The rule reads every action of a provider declaring `Dev = DevUses.Drop`: each answers `Unit`, and none is sent through
its vendor's SDK.

Wrong: a dropped provider with an action that answers a count.

<!-- snippet: levee206-wrong -->
```csharp
// Wrong: dropped, the count answers its caller as sent, with no count to read.
[Provider("acme_pixel", Dev = DevUses.Drop)]
internal sealed class AcmePixelApi(ProviderClient<AcmePixelApi> pixel)
{
    [ProviderAction("visits.track", Acts.Idempotently)]
    public Task<Result<Unit>> TrackAsync(AcmeVisit visit, CancellationToken ct) =>
        pixel.SendAsync<Unit>(ProviderRequest.Put($"visits/{Uri.EscapeDataString(visit.Id)}", visit), ct);

    [ProviderAction("visits.count", Acts.Reads)]
    public Task<Result<AcmeVisits>> CountAsync(CancellationToken ct) =>
        pixel.SendAsync<AcmeVisits>(ProviderRequest.Get("visits/count"), ct);
}
```
<!-- end-snippet -->

Right: the reads answered by a stand-in ([LEVEE205](#levee205-a-provider-declares-what-it-uses-in-dev)), or every action
failed as the vendor down, `Dev = DevUses.Off`.

## LEVEE207: Development reaching the real vendor says why

Development stands in for what the app doesn't own; reaching the vendor itself with a developer's credential is the
exception (a valuation no sandbox models, a lookup a recording can't cover), and an exception nobody explained is one
nobody can judge or retire. So `DevUses.Real` carries its reason, seen where the provider is declared, in the model and
in a PR's diff.

Wrong: Development reaches the vendor itself, and nothing says why.

<!-- snippet: levee207-wrong -->
```csharp
// Wrong: Development reaches the vendor itself, and nothing says why no stand-in, sandbox or emulator would do.
[Provider("acme_values", Dev = DevUses.Real)]
internal sealed class AcmeValuesApi(ProviderClient<AcmeValuesApi> values)
{
    [ProviderAction("values.estimate", Acts.Reads)]
    public Task<Result<AcmeEstimate>> EstimateAsync(string address, CancellationToken ct) =>
        values.SendAsync<AcmeEstimate>(ProviderRequest.Get("estimates").WithQuery("address", address), ct);
}
```
<!-- end-snippet -->

Right: the reason beside it.

```csharp
[Provider("acme_values", Dev = DevUses.Real, Because = "Acme's sandbox values every address the same, and a valuation is what's being tried")]
```

## LEVEE208: A delivery's capture names a delivery

Under `dotnet levee dev` a provider action marked `[Delivers]` is captured into the inbox instead of sent, answered with
what its capture (`AddLeveeDelivery`) declares. A capture is only ever for a declared delivery: nothing is taken for one
by its name, its vendor or its body. A capture naming an action that isn't marked would capture nothing, and the Host
refuses it as it registers; the rule says so where it's written, for a client named by its type and an action by
`nameof` or a constant.

Wrong: a capture for an action nothing declares a delivery.

<!-- snippet: levee208-wrong -->
```csharp
// A capture for an action that isn't declared a delivery: nothing says SendAsync delivers, so nothing is captured.
public static void AddAcmeTexts(IServiceCollection services) =>
    services.AddLeveeDelivery<AcmeTextsApi, AcmeText>(nameof(AcmeTextsApi.SendAsync), text => new DevDelivery([text.To]) { Text = text.Body });
```
<!-- end-snippet -->

Right: the action declares what it is, and its capture names it.

<!-- snippet: mail-capture -->
```csharp
// What the inbox shows of each message, read from the body the action sends; it reads no answer, so none is declared.
services.AddLeveeDelivery<AcmeMailApi, AcmeMessage>(nameof(AcmeMailApi.SendAsync),
    message => new DevDelivery([message.To ?? message.Account]) { Subject = message.Subject, Text = message.Text });
```
<!-- end-snippet -->

<!-- snippet: mail-provider -->
```csharp
// A message is one act at the vendor, held to the key it's sent with, and a delivery: under dotnet levee dev, captured.
[Provider("acme_mail", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeMailApi(ProviderClient<AcmeMailApi> acme)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(AcmeMessage message, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(sendId), ct);
}

internal sealed record AcmeMessage(string Account, string Subject, string Text, string? To);

// Acme Mail's key, its alone: Development captures every message, so a Host there starts without it.
[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi), Adapter = typeof(AcmeMailer))]
internal sealed partial record AcmeMailKey([property: Secret] string Key);

[Adapter("acme")]
internal sealed class AcmeMailer(AcmeMailApi acme) : IMailer
{
    public Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct) =>
        acme.SendAsync(new AcmeMessage(mail.Tenant, mail.Subject, mail.Body, mail.To), key, ct);
}
```
<!-- end-snippet -->

## LEVEE209: A delivery is a provider action

`[Delivers]` says an action of the vendor's delivers to someone; what it does at the vendor, and so how a repeat is held
to one send, is its `[ProviderAction]`. On a method that isn't an action, nothing sends it through the provider's
pipeline, so there's nothing to capture. Which `Acts` is the vendor's to say: `ByKey` where it holds a send to the
idempotency key it carries, `Once` (with its landed read) where it holds it to none.

Wrong: a delivery that isn't an action.

<!-- snippet: levee209-wrong -->
```csharp
// Marked a delivery, and not an action: nothing says what it does at the vendor, so nothing sends it.
[Delivers(DeliveryChannel.Push)]
public Task<Result<Unit>> NotifyAsync(AcmePush push, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
```
<!-- end-snippet -->

Right:

<!-- snippet: mail-provider -->
```csharp
// A message is one act at the vendor, held to the key it's sent with, and a delivery: under dotnet levee dev, captured.
[Provider("acme_mail", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeMailApi(ProviderClient<AcmeMailApi> acme)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(AcmeMessage message, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(sendId), ct);
}

internal sealed record AcmeMessage(string Account, string Subject, string Text, string? To);

// Acme Mail's key, its alone: Development captures every message, so a Host there starts without it.
[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi), Adapter = typeof(AcmeMailer))]
internal sealed partial record AcmeMailKey([property: Secret] string Key);

[Adapter("acme")]
internal sealed class AcmeMailer(AcmeMailApi acme) : IMailer
{
    public Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct) =>
        acme.SendAsync(new AcmeMessage(mail.Tenant, mail.Subject, mail.Body, mail.To), key, ct);
}
```
<!-- end-snippet -->

## LEVEE210: A module of Levee's own is referenced where the app's context is

A module of Levee's own that keeps tables in the app's database (one whose package declares a schema) is installed by the
owner's deploy step, `LeveeSchema.Modules(LeveeComposition.Modules)` in the Tool, from the modules the Tool composes; and
the Tool, `dotnet levee new`'s, composes through the Adapter project that declares the app's context. A module referenced
from the Composition or the Host alone is one every Host composes and the Tool never installs: each Host then refuses to
start, its schema missing. So the module's package is referenced where an app's own module with tables is, from the
Adapter project that declares the app's context, whose generated code publishes it as composed. Wherever
`AddLeveePostgres<T>()` makes `T` the unit of work, `T`'s project publishes every module with tables the project composes;
and a composition root composing one with tables that no project of the app's context publishes fails the build. A module
with no tables may be referenced from the root alone. A module's Host side (`Levee.Identity.Host`, `Levee.ApiAccess.Host`,
`Levee.Inbound.Host`) is what a Host or the Tool references in the module's place, where it calls what that declares
(`AddLeveeIdentity`, `MapLeveeIdentity`, `LeveeIdentitySetup`, `AddLeveeApiKeys`, `MapLeveeWebhook<TSource>`), and a side's choice in the Host's
`AddLeveeHost` (`o.Identity(...)`, `o.ApiKeys()`, `o.Webhook<TSource>(...)`), whose slot is generated only where the side is referenced.

```xml
<!-- Wrong: the Composition references the module's package, and the context's project doesn't (LEVEE210) -->
<PackageReference Include="Levee.<YourModule>" />

<!-- Right: in the Adapter project that declares the app's context -->
<PackageReference Include="Levee.<YourModule>" />
```

## LEVEE211: A test's database that installs the app's modules says which drains it grants

A pipeline test's database (`LeveePostgres.StartAsync`) grants a drain's role only as it's told, as the owner's Tool
grants only the drains the app declares: `Plan`, the app's registration as the Tool reads it
(`LeveeOwnerPlan.Of(services)` after the Composition's `services.Add<YourApp>(configuration, environment)`), makes and
grants each drain's login; `DrainRole` names one role, granted by hand, for a drain kept on a connection string of its
own. Before 0.18 a database installing the modules made a `drain` role from them alone, whichever drains the app
declared; a fixture written for that grants none now, and a Host under test that composes a drain is refused as it
starts. So where `Levee.Events`, the module a drain reads, is referenced, an options initializer that sets `Modules` sets
`Plan` or `DrainRole` beside it: `DrainRole = null` where no Host under test runs a drain. The build reads the options
where it sees them made: an initializer, or a `with` on options it sees made (a `new`, or a field or property of the
project's own initialized with one), each `with` judged with what it changes; options kept only to be changed by a
`with` are judged as each of those. A `with` on options it can't see made (a method's answer, another project's) is
the start's to refuse, and a list of no modules (`Modules = []`) installs none.

Wrong: the modules installed, the drains left unsaid.

```csharp
await LeveePostgres.StartAsync(new LeveePostgresOptions { Modules = LeveeComposition.Modules });
```

Right: the drains the app declares, granted as its Tool grants them.

```csharp
await LeveePostgres.StartAsync(new LeveePostgresOptions
{
    Modules = LeveeComposition.Modules,
    Plan = LeveeOwnerPlan.Of(new ServiceCollection().AddYourApp(configuration, environment)),
});
```

## LEVEE212: A composition that delivers a partition's invitations delivers an organization's

Where an app composes Levee.Invitations, its staff invite to an organization (`levee.invitations.invite`), and a member's
write at a parent's level may too. An organization's invitation is delivered by `DeliverToParents`, an operation of its
own, never the partition's `Deliver`, so a partition's email is never sent for an organization. A composition that
declares `Deliver` alone would make an organization's invitation and never send it, so the Host refuses to start, and the
build says so first where it sees the whole configuration: each `o.Invitations(i => ...)` a lambda handing its options to
nothing but their own methods, and no `DeliverToParents` anywhere in the project. One configured in a helper or a method
group is the start's to refuse.

Wrong: a partition's invitations delivered, an organization's left unsent.

```csharp
services.AddLeveeOperations(configuration, o => o.Invitations(i => i
    .Deliver(invite => new SendInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy))));
```

Right: each declared, an operation of its own.

```csharp
services.AddLeveeOperations(configuration, o => o.Invitations(i => i
    .Deliver(invite => new SendInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy))
    .DeliverToParents(invite => new SendOrganizationInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires,
        invite.InvitedBy))));
```

## LEVEE213: A stand-in answers as its interface asks

A stand-in of [another Levee platform](providers.md#another-levee-platform) implements the interface Levee generates from
the client `connect` wrote, a member per operation, each typed by what the operation is asked and answers:
`StandInAnswer<InvoicesView>? InvoicesFind(InvoicesFind input, StandInRequest request)`. Each member answers nothing unless
the stand-in writes it, since most of a platform's operations are never called in Development. So an answer written in
another shape, against an earlier Levee's untyped member or before a rerun of `connect` changed the operation's types,
would compile as a method of the class's own, the interface's member would still answer nothing, and Development would
refuse the call it was written for. The rule refuses a public method named as one of the interface's members, answering a
stand-in's answer and taking its request, that doesn't implement it. An operation the stand-in leaves out stays out.

Wrong: an answer in the untyped shape an earlier interface had.

<!-- snippet: levee213-wrong -->
```csharp
// Written against an earlier interface: nothing calls it, so invoices.find answers nothing and Development refuses it.
public StandInAnswer InvoicesFind(StandInRequest request) =>
    StandInAnswer.Json(HttpStatusCode.OK, new InvoicesView(request.Body<InvoicesFind>().Id, "ada"));
```
<!-- end-snippet -->

Right: the member as the interface asks it, its input read for it from where it travels.

<!-- snippet: platform-standin -->
```csharp
// Billing answered in Development as its contract has it, chosen for a run with no code changed:
// dotnet levee dev --scenario billing=demo. An operation not written here answers nothing, and a call to it is refused.
[StandIn(typeof(BillingApi), Scenario = "demo")]
internal sealed class BillingDemo : IBillingApiStandIn
{
    public StandInAnswer<InvoicesInvoiceView>? InvoicesRaise(InvoicesRaise input, StandInRequest request) => input.Customer switch
    {
        "nobody" => Vendor.Refuses(Error.NotFound(BillingErrors.CustomerUnknown, "No such customer.")),
        _ => new InvoicesInvoiceView(input.Id, input.Customer, input.Amount, input.Currency, InvoicesState.Paid, new InvoicesCard("4242")),
    };

    // A list is answered as its contract's interface, which no conversion takes.
    public StandInAnswer<IReadOnlyList<InvoicesInvoiceView>>? InvoicesList(InvoicesList input, StandInRequest request) =>
        StandInAnswer<IReadOnlyList<InvoicesInvoiceView>>.Success([]);

    // A subscription's items, then its end; or .ThenFails(error) to end as the platform would with a failure.
    public StandInItems<SupportMessageView>? SupportWatch(SupportWatch input, StandInRequest request) =>
        StandInItems<SupportMessageView>.Of(new SupportMessageView(Guid.NewGuid(), "support", $"Hello, {input.Customer}.", DateTimeOffset.UnixEpoch));
}
```
<!-- end-snippet -->

## LEVEE215: A holder named by the input is the platform's own operation's

A holder (an app's agent, a source, a connection inside a project) holds rows its siblings never reach, and a client's
holder is who its credentials say it is: its caller, an `IHeldPrincipal`. An input that names a holder
(`IHeldOperation`) names whatever its sender writes, so Levee refuses it to every caller but the platform's own work (a
`SystemPrincipal`, or a job it enqueued), `scope.holder`. An operation a client can call with such an input is refused on
every call that names one, and written to work it would let one agent name another. So an input that names its holder is
the platform's own operation's, `Internal = true`; a client's operation takes its holder from its caller. A null or empty
`HolderKey` names no holder, for any caller; one that's always so (`=> null`, `=> ""`) names none, and the rule passes it.

Wrong: the agent names itself.

<!-- snippet: levee215-wrong -->
```csharp
// The agent says which agent it is: any agent's client could name a sibling's, so Levee refuses every client's call.
[Operation("agents.connections", "agent", Summary = "The agent's connections.")]
public sealed record AgentConnections(string Project, Guid Agent) : IOperation<IReadOnlyList<string>>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Project;

    string? IHeldOperation.HolderKey => $"agent:{Agent}";
}
```
<!-- end-snippet -->

Right: the agent is its caller, and the operation doesn't name it.

<!-- snippet: held-principal -->
```csharp
// An app's agent, as the Host authenticates its credential: its project is its scope and the agent its holder there, so every
// table held by holder shows it its own rows and the project's unheld ones, never a sibling agent's.
internal sealed record AgentCaller(string Project, Guid Agent) : Principal($"agent/{Agent}"), IScopedPrincipal, IHeldPrincipal
{
    string IScopedPrincipal.ScopeKey => Project;

    string IHeldPrincipal.Holder => $"agent:{Agent}";
}
```
<!-- end-snippet -->

What manages every holder's rows (an admin listing or rotating each agent's connections) declares it,
`[Operation(..., Holders = Holders.Any)]`, and is refused to a caller holding one
([a holder inside a scope](postgres.md#a-holder-inside-a-scope)).

A person's consent for a holder that has no browser (an owner connecting an agent's account) is the one client's operation
that names its holder in its input: it declares `Holders = Holders.Consent`, and Levee takes the holder from the input only
for a signed-in caller holding none, who consents for that holder's grant and does nothing else of the holder's. So this
rule passes it, and fires instead where such an operation doesn't name the holder and the partition it consents in (an
input that isn't an `IHeldOperation`, or isn't scoped by its own `IScopedOperation`), or where it's a subscription, which
reads the holder's stream, never consents: either would refuse every call `scope.holder`
([a person's consent for a holder](connections.md#a-persons-consent-for-a-holder)).

## LEVEE216: A held credential is opened by its holder's call

A credential on a held row (an agent's connection inside a project) is its holder's: Levee opens it for a call holding
that holder, or for the platform's own `Internal = true` operation whose input names it (`IHeldOperation`), and refuses
it to a call reaching every holder's rows (`Holders = Holders.Any`), whatever row it's on. What reaches every holder
manages credentials (lists, rotates, disconnects) and opens none. A handler of such an operation handing a credential it
read from a row (`connection.Key`, a local it initialized, a pattern's variable) to a port (`[Port]`, whose adapter
opens what it's handed), to `ProviderCredential` or to `ICredentialHandover` is sending with it: refused as it runs, a 500
to the client. So the build refuses it where it's handed. A helper of the handler's own or an interface that isn't a port,
which only look at it, and a credential newly sealed (`Sealed.Of(...)`, a rotation), pass.

Wrong: the operation reaching every holder sends with one holder's credential.

<!-- snippet: levee216-wrong -->
```csharp
// It reaches every holder's rows, and sends with one holder's credential: Levee refuses the send as it runs.
internal sealed class EveryBalanceHandler(IAgentConnections connections, ILedger ledger) : IOperationHandler<EveryBalance, decimal>
{
    public async Task<Result<decimal>> HandleAsync(EveryBalance operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { LedgerClient: { } client }
            ? await ledger.BalanceAsync(operation.Account, client, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no Acme ledger client connected.");
}
```
<!-- end-snippet -->

Right: the connection loaded in an operation its holder calls (its caller an `IHeldPrincipal`), its credential down the
port as it is.

<!-- snippet: connection-read -->
```csharp
// The connection loaded in the operation that sends: its credential goes down the port as it is, opened by the adapter.
internal sealed class FindAccountRateHandler(ITenantConnections connections, IAccountRates rates) : IOperationHandler<FindAccountRate, decimal>
{
    public async Task<Result<decimal>> HandleAsync(FindAccountRate operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { Enabled: true } connection
            ? await rates.RateAsync(new Zip3(operation.Zip3), connection.Account, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
}
```
<!-- end-snippet -->

The platform's own send for one holder is an `Internal = true` operation whose input names it,
`IHeldOperation.HolderKey` ([LEVEE215](#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations)).

## LEVEE235: What a module of Levee's own provides is composed with it

Levee's core declares the ports a module of Levee's own provides (`IWebhooks`, `IApiKeys`, `IRegisteredClients`,
`IInboundDeliveries`, `IPlans`, `IInvitations`, `IStaff`), and each module's options on `LeveeOptions`
(`o.Webhooks(...)`, `o.Events(...)`, `o.Invitations(...)`, `o.Staff()`); the module, one package reference, provides
them. An app using one without composing its module compiles against core alone: the port resolves to a stand-in that
refuses every call as it runs (a 500 to the client, its Fix only in the log), and an options call doesn't bind, a bare
CS1061 that names no package. So the build asks the same of each, by what the module provides, never its name:

- a composition root composing a handler, a process, a helper, a check, a grant or an adapter that takes a port no module
  it composes provides fails the build, naming the port, what takes it, and the package that provides it (each project's
  build publishes what it takes, so the root sees its internal types too). An adapter a setting chooses isn't registered
  where it isn't chosen, so it's left to the stand-in, whose message names the package;
- an operation joining its caller by an invitation (`Joins = Join.Invited`) is composed with a module providing
  `IInvitations`: Levee's core decides the join as the write opens, and the module holds the invitations it's decided
  against;
- a module's options configured where its package isn't referenced say which package declares them, beside the
  compiler's CS1061; and what a module's Host side declares, called from a Host or the Tool that doesn't reference it
  (`AddLeveeIdentity`, `MapLeveeIdentity` and `LeveeIdentitySetup` without `Levee.Identity.Host`, `AddLeveeApiKeys`
  without `Levee.ApiAccess.Host`, `MapLeveeWebhook<TSource>` without `Levee.Inbound.Host`), names the Host side, beside
  the compiler's CS1061 or CS0103.

The module is referenced where every module of Levee's own with tables is, from the Adapter project that declares the
app's context, and the Tool installs it with `LeveeSchema.Modules(LeveeComposition.Modules)` before the grants
([LEVEE210](#levee210-a-module-of-levees-own-is-referenced-where-the-apps-context-is)).

```xml
<!-- Wrong: a handler takes IWebhooks, the Composition configures o.Webhooks(...), and nothing references Levee.Webhooks (LEVEE235) -->

<!-- Right: in the Adapter project that declares the app's context -->
<PackageReference Include="Levee.Webhooks" />
```

## LEVEE240: A plan, a flag and a tenant's settings are declared records

What the platform decides for a tenant (the plan it's on, the flags that turns on, the settings it's given) is kept by
`Levee.Plans` under a name, and read and written by the type that declares it: `[Plan("pro")]`, `[Flag("exports.csv")]`,
`[TenantSettings("retention")]`, each on a public sealed record in Contracts, beside the operations it's for. A string
improvised in a handler, or a record that isn't one of these, would compile with a typo, keep its value where nothing
reads it, and turn nothing on.

So the build holds two things:

- **What names one names a declared record, by its type**: `[Gated(typeof(...))]` and a plan's `Flags = [typeof(...)]`
  a `[Flag]` record, `IFlags.IsOnAsync<...>` and `IPlans.IsOnAsync<...>` one too, and `IPlans.SettingsAsync<...>` and
  `SetSettingsAsync` a `[TenantSettings]` record. A type parameter, which the build can't follow to what it is, is
  refused as well.
- **A declaration is a public sealed record, top-level and not generic, in a project that declares an operation**:
  Contracts, or a test's own project. The Host finds plans, flags and settings where it finds the operations, so one
  declared anywhere else would be a plan whose limits hold no quota, and a Host without `Levee.Plans` would start
  without refusing it.

Wrong: settings read as a record nothing declares a tenant's.

<!-- snippet: levee240-wrong -->
```csharp
public static Task<Exports> AllowedAsync(IPlans plans, CancellationToken ct) =>
    plans.SettingsAsync<Exports>(ct);
```
<!-- end-snippet -->

Right: the record declared in Contracts, every member defaulted, and read by its type.

<!-- snippet: tenant-settings -->
```csharp
// What the platform decides for each tenant beyond its plan: every member defaulted, which a tenant the platform set nothing for reads.
[TenantSettings("retention")]
public sealed record Retention(int Days = 30);
```
<!-- end-snippet -->

## LEVEE250: A user's authorization request is begun by Levee

A user's consent at a vendor begins with an authorization request: its client and redirect URI, a `state` that ties the
callback to the browser that began it, and PKCE's challenge, whose verifier the code's exchange sends. Each is
security-sensitive (a `state` unchecked lets another browser's or another member's callback finish the consent, a verifier
that leaks lets a stolen code be spent), so Levee makes the request on the platform (`AuthorizationCode<TClient>.BeginAsync`),
keeps the attempt and its verifier sealed in its store, and a web's `LeveeConsent.Begin` binds the browser to it
([A user's consent](connections.md#a-users-consent)). The rule reads what builds an outbound request (a redirect, a `Uri`
or `UriBuilder`, `QueryHelpers.AddQueryString`, `QueryString.Create`, `QueryBuilder.Add`, a `KeyValuePair`, an assignment to
`Query` or `Location`) for an authorization request's text (`response_type=code`, `code_challenge=`) or its keys; a log
line or a set of names an inbound request is read by isn't one.

Wrong: the web writes the authorization request itself.

<!-- snippet: levee250-wrong -->
```csharp
// The authorization request written by the web: its state and PKCE challenge are this code's to make, keep and check.
public static IResult Connect(string state, string challenge) =>
    Results.Redirect($"https://auth.acme.example/oauth/authorize?response_type=code&client_id=app&state={state}&code_challenge={challenge}");
```
<!-- end-snippet -->

Right: the connect operation begins the consent, and the web sends the browser on.

<!-- snippet: consent-web -->
```csharp
// Levee makes the authorization request and keeps the attempt; this web binds the member's browser to it and back. The
// form's page is the web's own, at the member's connection; its POST there sends the connect operation, from the route's
// values, and the browser comes back to that page. Acme's way back is the redirect URI's path.
public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<DriveConsentForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
        "/connections/drive/callback", callback => new ConsentDrive(callback));
    return app;
}
```
<!-- end-snippet -->

## LEVEE251: A user's PKCE verifier is made and kept by Levee

A consent's PKCE verifier proves, at the code's exchange, that whoever spends the code began the request. One the app
makes has to be carried from the begin to the callback (in the browser's `state`, a cookie, a row), where it's read by
whatever reads those; Levee makes it as it begins the consent, seals it in its store with the attempt, and hands it to the
exchange itself as the callback is finished. So a verifier handed to `AuthorizationCode<TClient>.ConsentAsync` is one the
app made: the rule refuses it. `ConsentAsync` with no verifier stays the app's, for a vendor's code it takes some other way.

Wrong: the adapter hands Levee the verifier the app carried through the browser.

<!-- snippet: levee251-wrong -->
```csharp
// The verifier the app made and carried through the browser's state, handed to Levee's exchange.
public static Task<Result<Unit>> ConsentAsync(AuthorizationCode<AcmeDriveApi> consents, OAuthGrant grant, string code, string verifier, CancellationToken ct) =>
    consents.ConsentAsync(grant, code, ct, verifier);
```
<!-- end-snippet -->

Right: the adapter begins and finishes through `AuthorizationCode<TClient>`, which keeps the verifier.

<!-- snippet: consent-adapter -->
```csharp
// The consent begun, finished and let go through Levee, which keeps the grant; the sends carry it.
internal sealed class AcmeDrive(AcmeDriveApi drive, AuthorizationCode<AcmeDriveApi> consents) : IDrive
{
    public Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct) => consents.BeginAsync(grant, ct);

    public Task<Result<Unit>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct) => consents.FinishAsync(callback, ct);

    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct) => consents.DisconnectAsync(grant, ct);

    public async Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct) => (await drive.FilesAsync(grant, ct)).Map(f => f.Count);
}
```
<!-- end-snippet -->

## LEVEE252: A consent's callback is mapped by Levee

The vendor sends the browser back with the attempt's `state` and a code. `MapLeveeConsent` takes that only where this
browser began the attempt (its cookie, compared in constant time) and on the path the attempt named, then hands it on as an
`OAuthConsentCallback` to the finish operation. One the app makes by hand skipped that check, so a callback another browser
was sent to (a code the attacker's own consent made) would finish a consent there. The platform still finishes only the
caller's own attempt; the rule keeps the browser's check from being skipped. A test makes one as it likes.

Wrong: the web reads the vendor's callback itself.

<!-- snippet: levee252-wrong -->
```csharp
// A callback the web reads by hand: nothing checked that this browser began the attempt its state names.
public static OAuthConsentCallback Read(string tenant, string state, string code) => new(tenant, state, code);
```
<!-- end-snippet -->

Right: the callback mapped, its operation carrying what the mapping checked.

<!-- snippet: consent-web -->
```csharp
// Levee makes the authorization request and keeps the attempt; this web binds the member's browser to it and back. The
// form's page is the web's own, at the member's connection; its POST there sends the connect operation, from the route's
// values, and the browser comes back to that page. Acme's way back is the redirect URI's path.
public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<DriveConsentForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
        "/connections/drive/callback", callback => new ConsentDrive(callback));
    return app;
}
```
<!-- end-snippet -->

## LEVEE253: A consent's form, begin and callback are mapped by one call

A user's consent at a vendor has three steps in the browser: the page whose form begins it, the begin that form posts to,
and the vendor's callback. Before 0.18 an app wrote the first two itself and mapped the callback alone, and every app wrote
the same traps: a begin route left to the host's own antiforgery (an expired form never reached the app's page, and a
begin binding its form was checked against the bearer scheme's no one), a form page that didn't require the session the
begin acts for (its token then held for no one), and a return address built by hand from the path base. One call now
maps all three: `MapLeveeConsent<TPage>(path, begin, callback, finish)` in a web, the session's scheme and mapper after it
in a Host. `LeveeConsent.Begin` and the callback-only `MapLeveeConsent` are gone, so a call to either no longer binds;
the compiler says only that (CS0103, CS0234, CS1501), and this rule names the shape it moved to, however the call was
spelled: bare, under `Levee.Web` or `Levee.AspNetCore`, through an alias, or as the extension's static call; and as the
project's package takes it: a web's (Levee.Web), or a Host's (Levee.AspNetCore) with `LeveeIdentitySession.Scheme,
LeveeSignIn.Principal` where it serves Levee.Identity, else its own session cookie's scheme and mapper; each, where a
project references both.

Wrong: 0.17's three pieces.

```csharp
// The form's page, its begin and the callback mapped apart (LEVEE253 on the begin and on the callback).
app.MapPost("/{tenant}/drive/{connection:guid}/connect", (string tenant, Guid connection, HttpContext http) =>
    LeveeConsent.Begin(new ConnectDrive(connection, tenant), $"{http.Request.PathBase}/{Uri.EscapeDataString(tenant)}/drive/{connection}"))
    .DisableAntiforgery();
app.MapLeveeConsent("/connections/drive/callback", callback => new ConsentDrive(callback));
```

Right: one call, at the form's path, its page the app's component.

<!-- snippet: consent-web -->
```csharp
// Levee makes the authorization request and keeps the attempt; this web binds the member's browser to it and back. The
// form's page is the web's own, at the member's connection; its POST there sends the connect operation, from the route's
// values, and the browser comes back to that page. Acme's way back is the redirect URI's path.
public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<DriveConsentForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
        "/connections/drive/callback", callback => new ConsentDrive(callback));
    return app;
}
```
<!-- end-snippet -->

## LEVEE254: A person's consent for a holder is begun and finished under one access word

A person's consent for a holder (an owner connecting one of the tenant's agents to a vendor, `Holders = Holders.Consent`)
is begun by one operation and finished, at the vendor's callback, by another, each authorized by its own access word. The
attempt Levee keeps is bound to the word it was begun under, so a finish under another word finds none; and an attempt
begun consenting for a holder is finished only by an operation that consents for it too. A mapping that pairs a begin with
a finish that differs in either would answer every callback `provider.consent_unknown`, or, written the other way round,
leave the step that admits fewer callers guarding nothing. So `MapLeveeConsent` (a web's or a Host's) is checked for each
begin it maps, its own and each one `.Form(...)` adds, on the call or on the builder it returned: the operation each
delegate makes (a lambda's returned type, a method group's declared one) against the finish. Where either consents for a
holder, both must, under one word; one that can't be told (a delegate returning `IOperation<Unit>`) beside one that
consents can't be proven to match, and fires too. Equal words don't make the caller still admitted: each step is
authorized as it's sent, so an owner demoted between the begin and the callback is refused at the finish, nothing spent.

Wrong: an owner's consent for an agent, finished by the members' callback.

<!-- snippet: levee254-wrong -->
```csharp
// An owner's consent for an agent, finished by the members' callback: anyone its access word admits could finish one an owner began.
app.MapLeveeConsent<AgentDriveForm>("/{tenant}/agents/{agent:guid}/drive/{connection:guid}",
    (string tenant, Guid agent, Guid connection) => new ConnectAgentDrive(tenant, agent, connection),
    "/connections/agent-drive/callback", callback => new ConsentDrive(callback));
```
<!-- end-snippet -->

Right: both steps consent for the agent, under one word.

<!-- snippet: agent-consent-contract -->
```csharp
// An owner connects one of the tenant's agents to Acme Drive by their own consent, for the agent, which has no browser: both
// steps consent for the agent the input names (Holders = Holders.Consent), under one access word, and the owner's call holds
// no agent of its own.
[Operation("agents.drive_connect", "owner", Summary = "Starts connecting an agent's Acme Drive by the owner's own consent: where their browser goes.",
    Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)]
public sealed record ConnectAgentDrive(string Tenant, Guid Agent, Guid Connection) : IOperation<OAuthConsentRequest>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => $"agent:{Agent}";
}

// The callback's: the scope and the agent it was begun for, as the mapping checked them.
[Operation("agents.drive_consent", "owner", Summary = "Finishes connecting an agent's Acme Drive, once the account it reached is the one it had.",
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent,
    Errors = ["agents.drive_other_account"])]
public sealed record ConsentAgentDrive(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;

    string? IHeldOperation.HolderKey => Callback.Holder;
}
```
<!-- end-snippet -->

<!-- snippet: agent-consent-web -->
```csharp
// An owner connects one of the tenant's agents: the same one call, its begin and its finish both consenting for the agent
// (LEVEE254), the form's page at the agent's connection and Acme's way back its own path.
public static IEndpointRouteBuilder MapAgentDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<DriveConsentForm>("/{tenant}/agents/{agent:guid}/drive/{connection:guid}",
        (string tenant, Guid agent, Guid connection) => new ConnectAgentDrive(tenant, agent, connection),
        "/connections/agent-drive/callback", callback => new ConsentAgentDrive(callback));
    return app;
}
```
<!-- end-snippet -->

## LEVEE260: A destructive operation is a write a person approves

`Destructive = true` says a write can't be taken back (a deletion, a revocation, a replay): each call of it runs only once
a person approved that very call (its operation, its whole input, its caller), whoever sends it and from wherever (a
client, an agent through MCP, a handler's send, the platform). The approval is spent in the call's own transaction, so a
call that fails leaves it for its retry. So the declaration must be one an approval can hold: a write, never a read or a
subscription; `Idempotency.Idempotent` or `Conflicts`, since a call whose answer was lost is approved again and runs again,
and it keeps no answer under an idempotency key; and no `[Secret]` in its input, which the person approving reads. A
destructive operation is never a job: its enqueue is refused, since no one approves a job's run.

Wrong: a destructive read, and a destructive write that would do it twice.

```csharp
[Operation("notes.purged", "admin", Platform = true, Destructive = true)]
public sealed record ListPurged : IOperation<IReadOnlyList<NoteView>>;

[Operation("notes.purge", "admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None, Destructive = true)]
public sealed record PurgeNotes(string Tenant) : IOperation<Unit>;
```

Right: a write that does it once however often it runs, its input what the person reads.

```csharp
[Operation("notes.purge", "admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record PurgeNotes(string Tenant) : IOperation<Unit>;
```

## LEVEE261: Levee's own operations are named for Levee

A module of Levee's own contributes operations to the app's catalog where the app composes it (see
[A module's operations](modules.md#a-modules-operations)), each named `levee.<module>.<verb>` and granted by an access word
`levee.<set>.read` or `levee.<set>.write`, its MCP tool name (each dot an underscore) at most 64 characters. Those names
and words are Levee's: an app's operation named `levee.…` (or `levee_…`, the same MCP tool) would share a name with one,
and an app's word `levee.…` a consent with one, so a person consenting to the app's word would hand over Levee's admin
operations. An app names its own for its own area.

Wrong: the app's operation in Levee's names.

```csharp
[Operation("levee.notes.create", "levee.notes.write", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation { ... }
```

Right: the app's own area and words.

```csharp
[Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation { ... }
```

## LEVEE270: A provider's key is read by its registration alone

A provider's own key is a record of its own, marked whose it is: `[Settings("Acme", KeyOf = typeof(AcmeApi))]`. Levee
reads it for that provider's registration alone (`.AddLeveeKey(ProviderKey.Bearer<AcmeKey>(key => key.Key))`, or
`AddLeveeClientCredentials<TSettings, TKey>` for a client it exchanges), from the values the record was bound with, as a
send that reaches the vendor is handed to the wire, and puts it on that send alone. That's what lets Development start
without it: a provider whose every send Development answers itself (a delivery captured, a stand-in, `Off`, `Drop`)
never has a send that reaches the vendor, so the record is neither bound nor asked for
([In development](providers.md#in-development)). A key the app's code could take would be a key Levee can't say where
it goes, so the container refuses the record to anything else, and the build refuses a constructor's parameter or a
service lookup of it. What else the provider needs (its address, a limit) is its settings record, taken as ever.

Wrong: an authentication handler that takes the provider's key.

<!-- snippet: levee270-wrong -->
```csharp
// An authentication handler that takes the provider's key: it would run, and hold the key, for a send Development captures.
public sealed class AcmeMailAuth(AcmeMailKey key) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", key.Key);
        return base.SendAsync(request, cancellationToken);
    }
}
```
<!-- end-snippet -->

Right: the key sent by the registration, from its own record.

<!-- snippet: provider-setup -->
```csharp
// Called by the project's generated registration wherever the app composes (LEVEE118).
[AdapterSetup]
internal static void AddAcme(IServiceCollection services, IConfiguration configuration)
{
    services.AddLeveeProvider<AcmeApi, AcmeSettings>(settings => settings.Url, options => configuration.GetSection("Acme:Calls").Bind(options))
        // Every attempt that reaches Acme carries its key, read by Levee from the record as the attempt leaves: no handler.
        .AddLeveeKey(ProviderKey.Bearer<AcmeKey>(key => key.Key));
}
```
<!-- end-snippet -->

A vendor that reads a signature of its own making (a request signed by a scheme Levee doesn't know) still takes a
handler, from its settings record: Levee can't then say where its key goes, and Development asks for it.


## LEVEE280: A Host that adds an external sign-in scheme declares external logins

An external login (Google, a company's own OpenID Connect provider, any OAuth 2.0 handler) is offered on the sign-in page
only where the Host's sign-in declares external logins, `o.SignIn.ExternalLogins()`. A scheme added without it has no
page to reach it, and a request it's asked for fails on its options, a client id never set, under `dotnet levee dev`
every one. So the Host refuses to start, naming the scheme; the build says so first, where it sees the scheme added (one
of ASP.NET Core's own registrations whose options are a remote handler's, `AddGoogle`, `AddOpenIdConnect`, `AddOAuth`,
`AddRemoteScheme` and their like, on sign-in's authentication or the Host's own) and sees that the start would offer it:
a scheme is offered by its display name, so one registered with a null or empty display name is neither the start's nor
the build's to refuse, and one whose display name is read as the app runs is the start's alone. The Fix moves the
registration as written, its scheme's name and display name kept. A scheme added only as the app runs, or through a
helper of the app's or a vendor's package, which the build can't see add one, is still the start's to refuse.

Wrong: Google added, no external logins declared.

```csharp
builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passkeys(), auth => auth.AddGoogle(google =>
{
    google.ClientId = builder.Configuration["Google:ClientId"]!;
    google.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
})));
```

Right: the external logins declared beside it.

```csharp
builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passkeys().ExternalLogins(), auth => auth.AddGoogle(google =>
{
    google.ClientId = builder.Configuration["Google:ClientId"]!;
    google.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
})));
```

## LEVEE290: A kept answer is a read's

A kept action's answer is looked up at the send and answered without sending, for the time its reply decides
([A vendor's answer kept](providers.md#a-vendors-answer-kept)). Only a read's answer is the same when it's asked again:
a change kept would be done once and answered after as if it were done again, its later changes never sent. So `Keeps`
goes on an `Acts.Reads` action alone, and `KeepsAcrossScopes` and `KeepsVersion`, which say how a kept answer is kept, on
one marked `Keeps = true`. Registering the provider refuses the same.

Wrong: an upsert kept.

<!-- snippet: levee290-wrong -->
```csharp
// Wrong: an upsert kept, so a second one answers the first's contact without sending its change.
[ProviderAction("contacts.upsert", Acts.Idempotently, Keeps = true)]
public Task<Result<AcmeContact>> UpsertAsync(AcmeContact contact, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Put($"contacts/{Uri.EscapeDataString(contact.Id)}", contact),
        static reply => reply.Read<AcmeContact>().KeepFor(TimeSpan.FromDays(1)), ct);
```
<!-- end-snippet -->

Right: a read kept for as long as its answer stays true.

<!-- snippet: kept-action -->
```csharp
// A valuation is paid for and good for two weeks; "none" for a day. The reply decides, since a vendor may say "not found"
// inside a 200. Asked again within it, by any call of the scope's, it sends nothing.
[ProviderAction("valuations.find", Acts.Reads, Billed = true, Keeps = true)]
public Task<Result<AvmValuation?>> ValuationAsync(string address, bool fresh, CancellationToken ct) =>
    avm.SendAsync(Valuation(address, fresh), static reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AvmValuation>().Map<AvmValuation?>(v => v).KeepFor(TimeSpan.FromDays(14)),
        HttpStatusCode.NotFound => reply.KeepFor<AvmValuation?>(null, TimeSpan.FromDays(1)),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

## LEVEE291: A kept answer's time is its reply's

How long a vendor's answer stays true is the reply's to say, since a vendor may say "not found" inside a 200: `KeepFor`, in
the kept action's own read, on each answer it keeps. A `KeepFor` anywhere else keeps nothing while reading as if it did, and
a kept action with none keeps nothing at all. The read is static: an answer kept from one call's read is every later
call's, so what a read took of its caller (a label, a permission) would be answered to the next caller; and it's a
lambda in the send, so the read is the action's own. What's the
caller's goes after `SendAsync` returns, which runs on every hit.

Wrong: a read that writes its caller into the answer it keeps.

<!-- snippet: levee291-wrong -->
```csharp
// Wrong: the read writes the caller's own label into the answer it keeps, which the next caller is then answered.
[ProviderAction("valuations.find", Acts.Reads, Keeps = true)]
public Task<Result<AcmeValuation>> ValuationAsync(string address, string label, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}"),
        reply => reply.Read<AcmeValuation>().Map(v => v with { Label = label }).KeepFor(TimeSpan.FromDays(14)), ct);
```
<!-- end-snippet -->

Right: a static read, each answer kept for its own time.

<!-- snippet: kept-action -->
```csharp
// A valuation is paid for and good for two weeks; "none" for a day. The reply decides, since a vendor may say "not found"
// inside a 200. Asked again within it, by any call of the scope's, it sends nothing.
[ProviderAction("valuations.find", Acts.Reads, Billed = true, Keeps = true)]
public Task<Result<AvmValuation?>> ValuationAsync(string address, bool fresh, CancellationToken ct) =>
    avm.SendAsync(Valuation(address, fresh), static reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AvmValuation>().Map<AvmValuation?>(v => v).KeepFor(TimeSpan.FromDays(14)),
        HttpStatusCode.NotFound => reply.KeepFor<AvmValuation?>(null, TimeSpan.FromDays(1)),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

## LEVEE292: A kept request carries no secret

A kept answer's key is made of its request: its path, its query, its headers and its body. The key is hashed under the
installation's secret, but a secret in it would still be the input of every key kept for weeks, and a request that
carries one is the credential's job: `WithCredential`, whose value is never part of the key (its row is). So a kept
action reads no `[Secret]` member outside what makes its credential, in its own body or a method of its class it calls,
and sends no body record holding one; at run time a body whose type can't be told free of one is refused too.

Wrong: a token in the query.

<!-- snippet: levee292-wrong -->
```csharp
// Wrong: the token in the query, so every kept answer's key is made of it.
[ProviderAction("valuations.find", Acts.Reads, Keeps = true)]
public Task<Result<AcmeValuation>> ValuationAsync(string address, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}").WithQuery("token", settings.Token),
        static reply => reply.Read<AcmeValuation>().KeepFor(TimeSpan.FromDays(14)), ct);
```
<!-- end-snippet -->

Right: the vendor's key sent by the provider's registration (or a tenant's, as the action's credential sealed on its
connection's row), never part of the request.

<!-- snippet: kept-fresh -->
```csharp
// The same request every time, the vendor's key the registration's (never part of it): Fresh() skips the lookup for this
// call, and what it keeps replaces what was kept.
private static ProviderRequest Valuation(string address, bool fresh)
{
    var request = ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}");
    return fresh ? request.Fresh() : request;
}
```
<!-- end-snippet -->

## LEVEE293: A partition is ended by its own write

`EndsPartition = true` declares the write that may end its partition with `IMemberships.EndAsync`
([Security](security.md#a-partition-ended)): its unit of work holds the partition from every other write as it opens, so
nothing commits into it between the ending and its commit. So an ending is:

- **A write** (`Effects.Write`, with `Effects.External` beside it where it acts at a vendor too): a read commits nothing.
- **In a partition:** its input's (`IScopedOperation`) or its caller's (`CallerScoped`), never `Platform`, `Unscoped` or a
  parent's level, which hold no partition.
- **Joining no one:** a partition is joined by one write and ended by another.
- **Not a subscription:** a stream commits nothing.

The catalog refuses the same as it's made, in the same words, for an assembly the build didn't judge; `EndAsync` holds the
rest as it runs (the partition's own key, a caller bound to all of it, no write sending it), and the database the ending.

Wrong: an account closed across every scope.

<!-- snippet: levee293-wrong -->
```csharp
// An account closed across every scope: no partition is its write's, so none is held from other writes as it ends.
[Operation("accounts.close", "platform-admin", Summary = "Closes an account.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccount(string Account) : IOperation<Unit>;
```
<!-- end-snippet -->

Right: the account's own write.

<!-- snippet: own-account-close-contract -->
```csharp
// A person's own account closed, by its owner: its write ends the partition, holding it from every other write as it opens.
[Operation("accounts.close", "owner", Summary = "Closes the caller's own account.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
```
<!-- end-snippet -->

A platform's write ending a partition isn't built, nor staff deleting a person's account
([its decision](decisions/staff-deleting-another-persons-account.md)): the partition's own write ends it, and who may send it
is the app's policy.
