using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Analyzers;

internal enum Role
{
    None,
    Kernel,
    Contracts,
    Domain,
    Application,
    Adapter,
    Infrastructure,
    Composition,
    Host,
    HostPart,
    Client,
    Web,
    Projection,
    Tool,
    UnitTest,
    PipelineTest,
    BrowserTest,
    TestSupport,
}

internal static class Roles
{
    public const string Property = "build_property.LeveeRole";

    /// <summary>
    /// What each role may reference among roled assemblies. A pipeline or browser test may reference anything, a unit test
    /// nothing that composes the app; nothing references a test.
    /// </summary>
    private static readonly ImmutableDictionary<Role, ImmutableHashSet<Role>> Allowed = new Dictionary<Role, ImmutableHashSet<Role>>
    {
        // The shared kernel: what every layer may share (typed ids, value types), depending on nothing of the app's.
        [Role.Kernel] = ImmutableHashSet.Create(Role.Kernel),
        [Role.Contracts] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts),
        [Role.Domain] = ImmutableHashSet.Create(Role.Kernel, Role.Domain),
        [Role.Application] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application),
        // Adapters never depend on each other: what several share is Infrastructure, and only composition wires them.
        [Role.Adapter] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Infrastructure),
        // Plumbing adapters share (a vendor transport): it may do I/O, and sees nothing of the application's.
        [Role.Infrastructure] = ImmutableHashSet.Create(Role.Kernel, Role.Infrastructure),
        // The composition root hosts share: the only place that wires the application, its adapters and its settings.
        [Role.Composition] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure, Role.Client,
            Role.Projection),
        [Role.Host] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure, Role.Composition,
            Role.HostPart, Role.Client, Role.Projection),
        // What a module ships for the Host to map: it sees what clients see, and reaches the module through the Dispatcher.
        [Role.HostPart] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts),
        [Role.Client] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Client),
        // A process serving pages, beside Client: it reaches the platform over the wire, and shares plumbing with other webs.
        [Role.Web] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Client, Role.Web),
        // An app's own public API: it sees the contract and reaches the application only through the dispatcher.
        [Role.Projection] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Projection),
        // A process run as the database's owner (migrations, role bootstrap): it sees what a Host does, and nothing that ships sees it.
        [Role.Tool] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure, Role.Composition),
        // Pure code, run before every commit: what composes the app (and reaches its database) is the pipeline test's.
        [Role.UnitTest] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure, Role.HostPart,
            Role.Client, Role.Web, Role.Projection, Role.TestSupport),
        [Role.PipelineTest] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure,
            Role.Composition, Role.Host, Role.HostPart, Role.Client, Role.Web, Role.Projection, Role.Tool, Role.TestSupport),
        [Role.BrowserTest] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure,
            Role.Composition, Role.Host, Role.HostPart, Role.Client, Role.Web, Role.Projection, Role.Tool, Role.TestSupport),
        // What several test projects share (fixtures, fakes, a harness): held to no code rule, as a test isn't, and
        // referenced by tests alone, so nothing that ships can carry it.
        [Role.TestSupport] = ImmutableHashSet.Create(Role.Kernel, Role.Contracts, Role.Domain, Role.Application, Role.Adapter, Role.Infrastructure,
            Role.Composition, Role.Host, Role.HostPart, Role.Client, Role.Web, Role.Projection, Role.Tool, Role.TestSupport),
    }.ToImmutableDictionary();

    /// <summary>What each role holds, beside what it may reference: the roles reference page is read from both.</summary>
    public static readonly ImmutableDictionary<Role, string> Holds = new Dictionary<Role, string>
    {
        [Role.Kernel] = "The shared kernel: typed ids and value types every layer may share.",
        [Role.Contracts] = "Operations and their views. What clients see.",
        [Role.Domain] = "Aggregates and invariants.",
        [Role.Application] = "Handlers and the ports they need.",
        [Role.Adapter] = "Ports' implementations: the DbContext, repositories, vendors, static data. Never each other, but for a module's: the project that declares the app's context references a module's Adapters for its model (`[ModuleModel]`), mapped by `modelBuilder.MapModules()`, and names nothing of it (LEVEE002, LEVEE186).",
        [Role.Infrastructure] = "Plumbing several adapters share: a vendor transport, `DelegatingHandler`s. May do I/O; sees nothing of the application's; declares no ports or operations.",
        [Role.Composition] = "The composition root hosts share: hosted services, the settings records of what it composes, the generated catalog. Optional: without one, the Host is the root.",
        [Role.Host] = "A process: it composes (or takes the Composition project's) and drives. It names nothing of Application's or Domain's. A Host that sees no Application (it calls one through an SDK) composes nothing.",
        [Role.HostPart] = "What a module ships for the Host to map: its pages, callbacks, endpoints and middleware, on ASP.NET Core. Sees Kernel and Contracts alone, so it reaches the module through the `Dispatcher`; referenced by a Host alone (not a Composition or a Tool, which would carry what only a Host may), which maps it (LEVEE196): `app.Map<YourPart>(...)`, an extension on `IEndpointRouteBuilder` the part declares. Makes no principal: it takes the caller as a delegate the Host supplies, as a Projection does (LEVEE021). It may not reference Levee.Http (LEVEE002): a vendor the module calls is its Adapters', behind a port.",
        [Role.Client] = "Thin consumers over the wire, through `Levee.Client`.",
        [Role.Web] = "A process serving pages, or the plumbing several webs share. Reaches the platform only through `Levee.Client`: no `Levee.Http`, `Levee.AspNetCore` or `Levee.Mcp` (LEVEE002); packages only of ASP.NET Core's, `Levee.Client`'s and OpenTelemetry's, and pure libraries allowed by name (LEVEE008); no I/O of its own but data protection's key ring (LEVEE012). Composes its own process; sees no Application, so drives none.",
        [Role.Projection] = "The app's own public API: routes it designs (resources, versions), grouped by `MapLeveeApi`, each returning the operation it sends for the `Dispatcher` to answer, documented by `AddLeveeOpenApi`; a route that sends more than one sends through the `Dispatcher` and fails through `LeveeProblems`. It can't see Application, Domain or adapters, so it holds no logic of theirs. A Host or Composition maps it, supplying the caller as a delegate (`MapSharedNote(http => ...)`, as `MapLeveeOperations` takes one): a Projection makes no principal (LEVEE021), even for a link's token, which the delegate turns into a principal scoped to what it opens.",
        [Role.Tool] = "A process run as the database's owner: migrations, the role bootstrap. Owns its transaction (LEVEE004 doesn't apply); otherwise held like a Host, but binds only the ports it references, as a test does, and needs the setting only of a port it resolves. One that sends the app's operations references the Composition and calls its registration (`AddX`) alone, never its mapping (`MapX`): a Composition that maps a Projection is still the Tool's to reference, so long as the Tool names nothing of the Projection's (LEVEE002, which holds what the Tool's own code names: a Composition method that maps on its behalf isn't seen). Nothing that ships references it (LEVEE002): a pipeline or browser test may, to run its verbs in process, and TestSupport. It's built as a process (LEVEE017).",
        [Role.UnitTest] = "Pure code's tests, run before every commit: the domain's rules, a handler's logic, a contract's shape. No container, database, app Host or browser, by what it references (LEVEE193): no Levee.Testing, Testcontainers, Npgsql, EF Core (in-memory and SQLite included), `WebApplicationFactory` or Playwright, nor through a TestSupport. Composes nothing.",
        [Role.PipelineTest] = "Operations sent through the `Dispatcher` of the Host's own composition, on Postgres as the app's role (`PipelineFixture`, one container and one Host for the run, each test on a tenant of its own); held to what the catalog declares (LEVEE127). A composition root. No browser (LEVEE194).",
        [Role.BrowserTest] = "A web's pages: through `WebApplicationFactory` against the platform stubbed on the wire, and in a browser with Playwright. A composition root.",
        [Role.TestSupport] = "What several test projects share: fixtures, fakes, a harness. Held to no code rule, like a test, and referenced by tests alone, so nothing that ships carries it.",
    }.ToImmutableDictionary();

    /// <summary>Every role, in the order the roles reference lists them, with the roles it may reference.</summary>
    public static IEnumerable<(Role Role, IEnumerable<Role> MayReference)> Graph =>
        Allowed.Keys.OrderBy(r => r).Select(r => (r, (IEnumerable<Role>)Allowed.Keys.Where(Allowed[r].Contains).OrderBy(x => x)));

    /// <summary>Tests and what they share: the code rules don't hold them, and nothing that ships references them.</summary>
    public static bool IsTest(Role role) => TestRoles.Includes(role.ToString());

    /// <summary>A test project: what runs tests, each of the three a test is split into by what it needs.</summary>
    public static bool RunsTests(Role role) => role is Role.UnitTest or Role.PipelineTest or Role.BrowserTest;

    /// <summary>The tests that compose the app, as a Host does: a unit test composes nothing.</summary>
    public static bool ComposesTests(Role role) => role is Role.PipelineTest or Role.BrowserTest;

    /// <summary>The roles that are the app's core: pure, no I/O, nothing past the BCL and abstractions.</summary>
    public static bool IsInner(Role role) => role is Role.Kernel or Role.Contracts or Role.Domain or Role.Application;

    /// <summary>
    /// The roles that compose: they alone may take the system clock and locate services. A Web composes its own process,
    /// though there's no application in it to compose.
    /// </summary>
    public static bool Composes(Role role) => role is Role.Composition or Role.Host or Role.Tool or Role.Web;

    /// <summary>
    /// The roles that may reference Levee.Http: an adapter calls a vendor, Infrastructure holds what several share, and what
    /// composes them sees it through them. The core, a client and a web reach no vendor; a Projection reaches only the dispatcher.
    /// </summary>
    public static bool MayReachVendors(Role role) =>
        role is Role.Adapter or Role.Infrastructure or Role.Composition or Role.Host or Role.Tool || IsTest(role);
    /// <summary>What a Tool may have among its references, through a Composition, so long as it names nothing of it (LEVEE002).</summary>
    public static bool ToolMayCarry(Role role) => role is Role.Client or Role.Projection;

    /// <summary>
    /// The processes: they drive the application only through the dispatcher (LEVEE013). A Web drives none: it sees no
    /// Application, and sends over the wire.
    /// </summary>
    public static bool Drives(Role role) => role is Role.Host or Role.Tool;

    public static string? Declared(AnalyzerConfigOptions options) =>
        options.TryGetValue(Property, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    public static Role Parse(string? value) =>
        value is not null && Enum.TryParse<Role>(value, ignoreCase: false, out var role) && role != Role.None ? role : Role.None;

    public static Role Of(AnalyzerOptions options) => Parse(Declared(options.AnalyzerConfigOptionsProvider.GlobalOptions));

    public static bool MayReference(Role from, Role to) => Allowed.TryGetValue(from, out var allowed) && allowed.Contains(to);

    public static string MayReferenceOf(Role from) =>
        Allowed.TryGetValue(from, out var allowed) ? string.Join(", ", Allowed.Keys.Where(allowed.Contains)) : "";

    public static string Names => string.Join(", ", Allowed.Keys.Select(r => r.ToString()));

    /// <summary>The role an assembly declared, from its generated <c>[assembly: LeveeRole]</c>; None for anything not built with Levee.</summary>
    public static Role Of(IAssemblySymbol assembly) =>
        assembly.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == Known.RoleAttribute && a.ConstructorArguments.Length == 1)
            .Select(a => Parse(a.ConstructorArguments[0].Value as string))
            .FirstOrDefault();

    public static bool UsesLevee(Compilation compilation) => compilation.GetTypeByMetadataName(Known.Operation) is not null;
}

internal static class Known
{
    /// <summary>
    /// The mark on each type Levee generates, naming the release that generated it: the analyzer's own version, which every
    /// package shares, without its build metadata.
    /// </summary>
    public static readonly string GeneratedCode = "[global::System.CodeDom.Compiler.GeneratedCode(\"Levee\", \""
        + (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Known).Assembly)?.InformationalVersion.Split('+')[0] ?? "0.0.0")
        + "\")]";

    /// <summary>Levee's own generated output, by where the generator puts it: everything else generated is held to the rules.</summary>
    public static bool IsLeveeGenerated(SyntaxTree? tree) =>
        tree?.FilePath.Replace('\\', '/') is { } path
        && (path.Contains("Levee.Analyzers.OperationGenerator/") || path.Contains("Levee.Analyzers.FragmentGenerator/") || path.Contains("Levee.Analyzers.EventGenerator/")
            || path.Contains("Levee.Analyzers.ComponentImageGenerator/"));

    // .NET's own source generators, each assembly with its generator types. Their output silences warnings wholesale (the
    // regex generator's is a bare #pragma warning disable) and holds none of the app's code.
    private static readonly Dictionary<string, string[]> FrameworkGenerators = new()
    {
        ["System.Text.RegularExpressions.Generator"] = ["System.Text.RegularExpressions.Generator.RegexGenerator"],
        ["System.Text.Json.SourceGeneration"] = ["System.Text.Json.SourceGeneration.JsonSourceGenerator"],
        ["Microsoft.Extensions.Logging.Generators"] = ["Microsoft.Extensions.Logging.Generators.LoggerMessageGenerator"],
        ["Microsoft.Extensions.Options.SourceGeneration"] = ["Microsoft.Extensions.Options.Generators.OptionsValidatorGenerator"],
        ["Microsoft.Extensions.Configuration.Binder.SourceGeneration"] = ["Microsoft.Extensions.Configuration.Binder.SourceGeneration.ConfigurationBindingGenerator"],
        ["Microsoft.Interop.LibraryImportGenerator"] = ["Microsoft.Interop.LibraryImportGenerator"],
        ["Microsoft.Interop.ComInterfaceGenerator"] = ["Microsoft.Interop.ComInterfaceGenerator", "Microsoft.Interop.ComClassGenerator", "Microsoft.Interop.VtableIndexStubGenerator"],
        ["Microsoft.AspNetCore.Http.RequestDelegateGenerator"] = ["Microsoft.AspNetCore.Http.RequestDelegateGenerator.RequestDelegateGenerator"],
    };

    /// <summary>
    /// Output of one of .NET's own source generators, by the path the compiler gives it: &lt;base&gt;/&lt;generator
    /// assembly&gt;/&lt;generator type&gt;/&lt;file&gt;, where the base is nothing in memory, the intermediate output directory in a
    /// build (obj/Debug/net10.0/), or obj/.../generated/ when the files are emitted. The file sits directly in the type's
    /// directory, so a directory of the app's own named like a generator matches nothing.
    /// </summary>
    public static bool IsFrameworkGenerated(SyntaxTree? tree)
    {
        var segments = tree?.FilePath.Replace('\\', '/').Split('/');
        return segments is { Length: >= 3 } && FrameworkGenerators.TryGetValue(segments[segments.Length - 3], out var types)
            && types.Contains(segments[segments.Length - 2]) && segments[segments.Length - 1].EndsWith(".cs", StringComparison.Ordinal);
    }

    /// <summary>Runs <paramref name="check"/> unless the operation is in Levee's own generated code.</summary>
    public static void Unless(Microsoft.CodeAnalysis.Diagnostics.OperationAnalysisContext context, Action check)
    {
        if (!IsLeveeGenerated(context.Operation.Syntax.SyntaxTree))
        {
            check();
        }
    }

    public const string Operation = "Levee.IOperation";
    public const string OperationAttribute = "Levee.OperationAttribute";

    /// <summary>On a first-party contract: the module of Levee's own contributing it. Internal to Levee, so an app can't write it.</summary>
    public const string ModuleOperationAttribute = "Levee.LeveeModuleOperationAttribute";
    public const string RoleAttribute = "Levee.LeveeRoleAttribute";
    public const string RegistrationAttribute = "Levee.LeveeRegistrationAttribute";
    public const string AdaptsAttribute = "Levee.LeveeAdaptsAttribute";
    public const string PortAttribute = "Levee.PortAttribute";
    public const string AdapterAttribute = "Levee.AdapterAttribute";
    public const string HandlesAttribute = "Levee.LeveeHandlesAttribute";
    public const string AggregateRoot = "Levee.IAggregateRoot";

    /// <summary>A port: an interface with <c>[Port]</c>, or one deriving <c>IRepository&lt;T&gt;</c>.</summary>
    public static bool IsPort(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Interface
        && !Is(type, "IRepository", 1)
        && (type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == PortAttribute) || type.AllInterfaces.Any(i => Is(i, "IRepository", 1)));

    public static string? SelectedBy(INamedTypeSymbol port) =>
        port.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PortAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "SelectedBy").Value.Value as string;

    public static string? OfferedBy(INamedTypeSymbol port) =>
        port.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PortAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "OfferedBy").Value.Value as string;

    public static string? DefaultAdapter(INamedTypeSymbol port) =>
        port.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PortAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "Default").Value.Value as string;

    public static string? AdapterName(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == AdapterAttribute)?
            .ConstructorArguments.FirstOrDefault().Value as string;

    public static bool IsNamedAdapter(INamedTypeSymbol type) =>
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == AdapterAttribute);

    /// <summary>0 scoped, 1 singleton, 2 transient, as <c>AdapterLifetime</c>.</summary>
    public static int AdapterLifetime(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == AdapterAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "Lifetime").Value.Value is int lifetime ? lifetime : 0;

    public static bool IsMany(INamedTypeSymbol port) =>
        port.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PortAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "Many").Value.Value is true;

    public const string MetadataAttribute = "Levee.OperationMetadataAttribute";

    public const string SharedRecordAttribute = "Levee.SharedRecordAttribute";

    public const string ProductEventAttribute = "Levee.ProductEventAttribute";

    /// <summary>
    /// An operation as the dispatcher counts one, for what a <c>[ProductEvent]</c> on it means: it implements <c>IOperation</c>,
    /// or says it's one (<c>[Operation]</c>), however else it's malformed (LEVEE104).
    /// </summary>
    public static bool IsOperation(INamedTypeSymbol type) =>
        type.AllInterfaces.Any(i => i.ToDisplayString() == Operation) || type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == OperationAttribute);

    /// <summary>Levee's own generic interface <paramref name="name"/> of <paramref name="arity"/>, constructed or not.</summary>
    public static bool Is(INamedTypeSymbol type, string name, int arity) =>
        type.Name == name && type.Arity == arity && type.ContainingNamespace is { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true };
}
