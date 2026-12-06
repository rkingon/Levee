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

A Web is a process serving pages, beside Client: an app has as many as it serves (a site, the app, an admin), sharing
their plumbing through a Web project of its own. It references Kernel, Contracts, Client and other webs (LEVEE002),
packages only of ASP.NET Core's, `Levee.Client`'s and OpenTelemetry's, and pure libraries it allows by name (LEVEE008),
and does no I/O of its own (LEVEE012): what a page shows, the platform answered, through `Levee.Client`.

Outside the app's own projects, Kernel, Contracts, Domain and Application reference nothing but the BCL,
`Microsoft.Extensions.*.Abstractions` and `Levee` (LEVEE008). Configuration isn't theirs: a settings record, which the
generated registration binds ([below](#settings)), is what Application takes. What Application's handlers share (a store holding several repositories, a calculation over ports) is
an internal class of its own that they take in their constructors: the generated registration finds and registers it,
scoped, so nothing registers Application's classes by hand. A package that is pure (no I/O, no framework) can be allowed by name or prefix:

```xml
<LeveeAllowedReferences>NodaTime;Vogen*</LeveeAllowedReferences>
```

## Ports and adapters

Hexagonal, by construction. What the application needs from outside it (data, a vendor, a store) is a port, declared in
Application; handlers depend on ports, and nothing in Contracts, Domain or Application does I/O of its own (LEVEE012).
Adapters implement ports in Adapter projects and register themselves: the app's generated composition binds every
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
gives one by name, made only when asked for (a launcher per workbench). A set whose members a deployment may go without
(a vendor it has no account with) says which setting lists those it offers,
`[Port(Many = true, OfferedBy = "Texting:Offered")]` with `Texting:Offered` = `sandbox, acme` (or an array): an adapter it
doesn't list isn't registered, `IAdapters<TPort>` doesn't name it, and its settings aren't asked for; unset, the
deployment offers none, and a name the set doesn't have refuses the Host's start. Never a dummy key for a vendor the
deployment doesn't offer, and never a setting made nullable to dodge the start check. An adapter serving several ports is one instance. An adapter is scoped to the operation unless it says
`[Adapter(Lifetime = AdapterLifetime.Singleton)]` (a client a vendor's SDK wants kept). A connection of its own, even
one the container hands it (to a constructor, a minimal API handler's or an action's parameter, an injected property, `GetService`),
is outside every operation (LEVEE018): a listener that truly needs one suppresses at that
line, with why. The Host composes and
drives: it names nothing of Application's or Domain's, and reaches them only through the dispatcher (LEVEE013).

An adapter calls a vendor over HTTP through a typed provider client (`Levee.Http`): the vendor's records and
actions, each declared by what it does at the vendor (it reads, acts idempotently, or acts by the vendor's idempotency key), mapped into the app's own types by the adapter, so none of the vendor's
leaves it ([Vendor calls](providers.md)).

## Settings

What the app is configured with is a record marked `[Settings("Section")]`, its parameters its schema: each read from
`Section:Parameter` (`Section__Parameter` in the environment), required unless it's nullable or has a default, and
converted to its type. It's declared where it's taken: in Application for a handler, in the Adapter project for an
adapter, in Composition for what the app composes there.

<!-- snippet: settings-record -->
```csharp
// The settings a handler needs, as a record: each parameter a key under its section (Trials:Days, Trials__Days in the
// environment), required unless it's nullable or has a default, converted to its type, and checked with every other
// setting as the Host starts.
[Settings("Trials")]
internal sealed record TrialSettings(int Days, string? Banner = null);
```
<!-- end-snippet -->

The project's generated registration binds it and registers it as itself, so whatever needs it takes the record:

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

A Host's start checks every record, with every port's setting, before anything listens, and refuses with one message
naming each key that's unset or doesn't convert, in both its forms, then `Fix:`
([startup checks](reference/startup-checks.md#settings)); a Host built but never started checks them before its first
operation, and a Tool its own records as it composes and the rest as it resolves them. A key, a token or a password is
`[property: Secret]`, with no default: the record is then `partial`, so the build writes how it prints with the secret left out, and a
committed `appsettings*.json` that sets it fails the build (LEVEE037); it comes from the environment, the secret store
the configuration reads, or in Development `dotnet user-secrets`. A vendor's record names the adapter it's for, and is
asked for only where its port's setting chose that adapter, or its set's `OfferedBy` setting offers it
([Vendor calls](providers.md#you-write)). LEVEE120 holds the
shape: a sealed record, each parameter one value (text, a number, a `bool`, a `TimeSpan`, a `Guid`, an absolute `Uri`,
an enum), one record per section. A setting read by name, outside an `[AdapterSetup]` or what a Composition, Host or Tool
composes with (its `Program`, a method taking a builder or the service collection), fails the build (LEVEE039).

## An operation, end to end

A contract in Contracts, its handler in Application, and the registration where the app composes taking what the generator wrote: [Operations & the
pipeline](operations.md#you-write) has the three, and what the pipeline does with them.
