# Roles

<!-- generated from the analyzer's role graph, src/Levee.Analyzers/Roles.cs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

Every project that references Levee declares one role in its project file (`<LeveeRole>Application</LeveeRole>`), or
the build fails (LEVEE001); a project may reference only the roles its own may (LEVEE002).
[The shape of an app](../shape.md#roles) has why.

| Role | May reference | Holds |
|---|---|---|
| `Kernel` | Kernel | The shared kernel: typed ids and value types every layer may share. |
| `Contracts` | Kernel, Contracts | Operations and their views. What clients see. |
| `Domain` | Kernel, Domain | Aggregates and invariants. |
| `Application` | Kernel, Contracts, Domain, Application | Handlers and the ports they need. |
| `Adapter` | Kernel, Contracts, Domain, Application, Infrastructure | Ports' implementations: the DbContext, repositories, vendors, static data. Never each other, but for a module's: the project that declares the app's context references a module's Adapters for its model (`[ModuleModel]`), mapped by `modelBuilder.MapModules()`, and names nothing of it (LEVEE002, LEVEE186). |
| `Infrastructure` | Kernel, Infrastructure | Plumbing several adapters share: a vendor transport, `DelegatingHandler`s. May do I/O; sees nothing of the application's; declares no ports or operations. |
| `Composition` | Kernel, Contracts, Domain, Application, Adapter, Infrastructure, Client, Projection | The composition root hosts share: hosted services, the settings records of what it composes, the generated catalog. Optional: without one, the Host is the root. |
| `Host` | Kernel, Contracts, Domain, Application, Adapter, Infrastructure, Composition, Client, Projection | A process: it composes (or takes the Composition project's) and drives. It names nothing of Application's or Domain's. A Host that sees no Application (it calls one through an SDK) composes nothing. |
| `Client` | Kernel, Contracts, Client | Thin consumers over the wire, through `Levee.Client`. |
| `Web` | Kernel, Contracts, Client, Web | A process serving pages, or the plumbing several webs share. Reaches the platform only through `Levee.Client`: no `Levee.Http`, `Levee.AspNetCore` or `Levee.Mcp` (LEVEE002); packages only of ASP.NET Core's, `Levee.Client`'s and OpenTelemetry's, and pure libraries allowed by name (LEVEE008); no I/O of its own but data protection's key ring (LEVEE012). Composes its own process; sees no Application, so drives none. |
| `Projection` | Kernel, Contracts, Projection | The app's own public API: routes it designs (resources, versions), grouped by `MapLeveeApi`, each returning the operation it sends for the `Dispatcher` to answer, documented by `AddLeveeOpenApi`; a route that sends more than one sends through the `Dispatcher` and fails through `LeveeProblems`. It can't see Application, Domain or adapters, so it holds no logic of theirs. A Host or Composition maps it, supplying the caller as a delegate (`MapSharedNote(http => ...)`, as `MapLeveeOperations` takes one): a Projection makes no principal (LEVEE021), even for a link's token, which the delegate turns into a principal scoped to what it opens. |
| `Tool` | Kernel, Contracts, Domain, Application, Adapter, Infrastructure, Composition | A process run as the database's owner: migrations, the role bootstrap. Owns its transaction (LEVEE004 doesn't apply); otherwise held like a Host, but binds only the ports it references, as a test does, and needs the setting only of a port it resolves. One that sends the app's operations references the Composition and calls its registration (`AddX`) alone, never its mapping (`MapX`): a Composition that maps a Projection is still the Tool's to reference, so long as the Tool names nothing of the Projection's (LEVEE002, which holds what the Tool's own code names: a Composition method that maps on its behalf isn't seen). Nothing references it (LEVEE017). |
| `Test` | Kernel, Contracts, Domain, Application, Adapter, Infrastructure, Composition, Host, Client, Web, Projection, Tool, Test, TestSupport | Also a composition root. |
| `TestSupport` | Kernel, Contracts, Domain, Application, Adapter, Infrastructure, Composition, Host, Client, Web, Projection, Tool, TestSupport | What several test projects share: fixtures, fakes, a harness. Held to no code rule, like a test, and referenced by tests alone, so nothing that ships carries it. |
