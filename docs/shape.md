# The shape of an app

An app on Levee is a solution of projects, each in one role, around a catalog of operations every call goes through. This
page is that shape; the guides take each part in turn.

## Roles

Every project that references Levee declares one, or the build fails (LEVEE001):

```xml
<LeveeRole>Application</LeveeRole>
```

[The roles reference](reference/roles.md) has what each may reference and what it holds, read from the analyzer's own role graph.

Every project in the app declares a role: one without Levee that a Levee project references fails the build.

Kernel, Contracts, Domain and Application reference nothing else but the BCL, `Microsoft.Extensions.*.Abstractions` and
`Levee` (LEVEE008). Configuration isn't theirs: the Composition project binds settings into plain records, and Application
takes the record. What Application's handlers share (a store holding several repositories, a calculation over ports) is
an internal class of its own that they take in their constructors: the generated registration finds and registers it,
scoped, so nothing registers Application's classes by hand. A record or a public class they take is settings, left to
Composition to bind and register. A package that is pure (no I/O, no framework) can be allowed by name or prefix:

```xml
<LeveeAllowedReferences>NodaTime;Vogen*</LeveeAllowedReferences>
```

## Ports and adapters

Hexagonal, by construction. What the application needs from outside it (data, a vendor, a store) is a port, declared in
Application; handlers depend on ports, and nothing in Contracts, Domain or Application does I/O of its own (LEVEE012).
Adapters implement ports in Adapter projects and register themselves: the Host's generated composition binds every
port, or the build fails (LEVEE107–108). What an adapter needs beyond its ports (a provider's typed client, its options,
a vendor's SDK) is an internal static method of its project marked `[AdapterSetup]`, which that registration calls
wherever the app composes, a Host that composes itself included (LEVEE118).

<!-- snippet: port -->
```csharp
// What's needed, not where it comes from: a setting names the adapter, never inferred.
[Port(SelectedBy = "Providers:HomePrices")]
public interface IHomePrices
{
    Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct);
}
```
<!-- end-snippet -->

<!-- snippet: adapters -->
```csharp
// Where it comes from: each adapter named, the setting choosing one.
[Adapter("embedded")]
internal sealed class EmbeddedHomePrices : IHomePrices
{
    public Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<HomePrice>>(new HomePrice(area, 350_000m));
}

[Adapter("fixed")]
internal sealed class FixedHomePrices : IHomePrices
{
    public Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<HomePrice>>(Error.NotFound("prices.unknown", $"No prices for {area.Value}."));
}
```
<!-- end-snippet -->

`Providers:HomePrices` names the adapter: set, never inferred. A Host checks every port's setting as it starts (with
`AddLeveePostgres`'s checks), and any process but a Tool before its first operation, naming each one that's wrong; a Tool
checks only a port it resolves, as it resolves it, so one that reuses the app's composition needn't set what it never uses. An optional port names its null object as the fallback, `[Port(SelectedBy = "App:Mail", Default = "none")]`,
so a deployment that doesn't use it needn't say so; the null object is the domain's own answer to "not here". A port without `SelectedBy` has exactly one adapter; a repository (`IRepository<T>`) is a port without the
attribute, and only an aggregate root has one. `[Port(Many = true)]` is a set every adapter serves (integrations,
channels), taken as `IEnumerable<TPort>`; name its adapters (`[Adapter("ecs")]`) and it's routed too: `IAdapters<TPort>`
gives one by name, made only when asked for (a launcher per workbench). An adapter serving several ports is one instance. An adapter is scoped to the operation unless it says
`[Adapter(Lifetime = AdapterLifetime.Singleton)]` (a client a vendor's SDK wants kept). A connection of its own, even
one the container hands it (to a constructor, a minimal API handler's or an action's parameter, an injected property, `GetService`),
is outside every operation (LEVEE018): a listener that truly needs one suppresses at that
line, with why. The Host composes and
drives: it names nothing of Application's or Domain's, and reaches them only through the dispatcher (LEVEE013).

An adapter calls a vendor over HTTP through a typed provider client (`Levee.Http`): the vendor's records and
actions, each declared by what it does at the vendor (it reads, acts idempotently, or acts by the vendor's idempotency key), mapped into the app's own types by the adapter, so none of the vendor's
leaves it ([Vendor calls](providers.md)).

## An operation, end to end

A contract in Contracts, its handler in Application, and the Host composing what the generator wrote.
[Operations & the pipeline](operations.md) has what the pipeline does with it.

<!-- snippet: operation-contract -->
```csharp
[Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = ["notes.too_long"])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("tenants.list", "platform-admin", Summary = "Every tenant.", Platform = true)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;
```
<!-- end-snippet -->

<!-- snippet: operation-handler -->
```csharp
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Text.Length > Note.MaxLength)
        {
            return Error.Validation("notes.too_long", $"A note holds at most {Note.MaxLength} characters.");
        }
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
```
<!-- end-snippet -->

<!-- snippet: host -->
```csharp
builder.Services.AddLeveeOperations(builder.Configuration); // generated: the catalog, the dispatcher, every handler and adapter, ports bound
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(                            // Oxbow in the operation's transaction, enqueued as the runtime role;
        _ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Jobs")!), // its queue worked as the jobs role, never the app's
        o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddDrains(builder.Configuration);                      // product events, to the app's drains
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.MapLeveeOperations(Authentication.Principal);           // the caller, from the request: the app's authentication
```
<!-- end-snippet -->
