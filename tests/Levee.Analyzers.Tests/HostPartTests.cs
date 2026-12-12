using System.Globalization;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A module of the app's own: its Host part, referenced by a Host alone (LEVEE002) and mapped there (LEVEE196), taking its
/// callers from the Host (LEVEE021); and its grants and start checks, composed by its projects' generated registration.
/// </summary>
public sealed class HostPartTests
{
    /// <summary>ASP.NET Core's routing and pipeline, by the names the rules read them by.</summary>
    private static readonly Lazy<Task<MetadataReference>> AspNet = new(async () => (await Probe.CompileAsync("", """
        namespace Microsoft.AspNetCore.Http { public sealed class HttpContext { } }
        namespace Microsoft.AspNetCore.Routing { public interface IEndpointRouteBuilder { } }
        namespace Microsoft.AspNetCore.Builder
        {
            public interface IApplicationBuilder { }
            public sealed class WebApplication : IApplicationBuilder, Microsoft.AspNetCore.Routing.IEndpointRouteBuilder { }
            public static class EndpointRouteBuilderExtensions
            {
                public static Microsoft.AspNetCore.Routing.IEndpointRouteBuilder MapPost(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, System.Delegate handler) => endpoints;
            }
        }
        """, "Microsoft.AspNetCore.Routing")).Reference());

    internal static async Task<Probe.Output> Compile(string role, string assembly, string code, params MetadataReference[] more) =>
        await Probe.CompileAsync(role, "using System;\nusing Levee;\nusing Microsoft.AspNetCore.Http;\nusing Microsoft.AspNetCore.Routing;\nusing Microsoft.AspNetCore.Builder;\n" + code,
            assembly, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, await AspNet.Value, .. more]);

    private const string Part = """
        namespace Acme.Billing.Host;
        public static class BillingHost
        {
            public static IEndpointRouteBuilder MapBilling(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller) => endpoints;
            public static IEndpointRouteBuilder DescribeBilling(this IEndpointRouteBuilder endpoints) => endpoints;
            public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddBillingPages(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
        }
        """;

    internal static async Task<MetadataReference> PartAsync(string code = Part, params MetadataReference[] more)
    {
        var part = await Compile("HostPart", "Acme.Billing.Host", code, more);
        Assert.Empty(part.Errors);
        return part.Reference();
    }

    private static string Message(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("Composition")]
    [InlineData("Tool")]
    [InlineData("Projection")]
    [InlineData("Web")]
    public async Task Only_a_Host_references_a_Host_part(string role)
    {
        var output = await Compile(role, "Acme." + role, "namespace Acme;\npublic static class Nothing { }", await PartAsync());

        Assert.Contains(output.Errors, e => e.Id == "LEVEE002" && Message(e).Contains("Acme.Billing.Host (HostPart)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Host_part_sees_Kernel_and_Contracts_alone()
    {
        var application = await Compile("Application", "Acme.Billing.Application", "namespace Acme.Billing.Application;\npublic static class Nothing { }");
        var contracts = await Compile("Contracts", "Acme.Billing.Contracts", "namespace Acme.Billing.Contracts;\npublic static class Nothing { }");

        var seesApplication = await Compile("HostPart", "Acme.Billing.Host", Part, application.Reference());
        var seesContracts = await Compile("HostPart", "Acme.Billing.Host", Part, contracts.Reference());
        var reachesVendors = await Compile("HostPart", "Acme.Billing.Host", Part,
            MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location));

        Assert.Contains(seesApplication.Errors, e => e.Id == "LEVEE002" && Message(e).Contains("Acme.Billing.Application (Application)", StringComparison.Ordinal));
        Assert.Empty(seesContracts.Errors);
        Assert.Contains(reachesVendors.Errors, e => e.Id == "LEVEE002" && Message(e).Contains("Levee.Http", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public static class Callers { public static Principal System() => new SystemPrincipal(\"acme.billing\"); }", true)]
    [InlineData("public sealed class Held(SystemPrincipal system) { public SystemPrincipal System { get; } = system; }", true)]
    [InlineData("public sealed class Hook(Func<HttpContext, Principal?> caller) { public Principal? Of(HttpContext http) => caller(http); }", false)]
    // An endpoint's parameter ASP.NET binds from the request: the request would name its own caller.
    [InlineData("public static class Routes { public static IEndpointRouteBuilder MapBilling(this IEndpointRouteBuilder e) => e.MapPost(\"/sweep\", (SystemPrincipal system) => system.Subject); }", true)]
    [InlineData("public static class Routes { public static IEndpointRouteBuilder MapBilling(this IEndpointRouteBuilder e) => e.MapPost(\"/sweep\", Sweep); private static string Sweep(Principal caller) => caller.Subject; }", true)]
    [InlineData("public static class Routes { public static IEndpointRouteBuilder MapBilling(this IEndpointRouteBuilder e, Func<HttpContext, Principal?> caller) => e.MapPost(\"/sweep\", (HttpContext http) => Named(caller(http))); "
        + "private static string? Named(Principal? caller) => caller?.Subject; }", false)]
    public async Task A_Host_part_takes_its_callers_from_the_Host(string code, bool refused)
    {
        var output = await Compile("HostPart", "Acme.Billing.Host", "namespace Acme.Billing.Host;\n" + code);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE021"));
        if (refused)
        {
            Assert.Contains("in a Host part, deciding there who a request's caller is", Message(Assert.Single(output.Errors)), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("public static class Program { public static void Map(WebApplication app) => app.MapBilling(http => null); }", false)]
    [InlineData("public static class Program { public static void Map(IEndpointRouteBuilder app) => Acme.Billing.Host.BillingHost.MapBilling(app, http => null); }", false)]
    // Its services registered, or another of its helpers called on the endpoints, isn't its mapping.
    [InlineData("public static class Program { public static void Map(WebApplication app, Microsoft.Extensions.DependencyInjection.IServiceCollection services) { services.AddBillingPages(); app.DescribeBilling(); } }", true)]
    [InlineData("public static class Program { }", true)]
    // A mapping kept for later, never called, maps nothing.
    [InlineData("public static class Program { public static void Map(WebApplication app) { Func<IEndpointRouteBuilder, Func<HttpContext, Principal?>, IEndpointRouteBuilder> later = BillingHost.MapBilling; } }", true)]
    public async Task A_Host_maps_each_Host_part_it_references(string code, bool refused)
    {
        var output = await Compile("Host", "Acme.Host", "using Acme.Billing.Host;\nnamespace Acme.Host;\n" + code, await PartAsync());

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE196"));
        if (refused)
        {
            Assert.Equal("Acme.Host references Acme.Billing.Host, a module's Host part, and calls none of its mappings (a public Map… extension on IEndpointRouteBuilder): "
                + "its pages, callbacks and endpoints aren't mapped, so the browser or provider coming back to them is answered 404. "
                + "Fix: call its mapping where the Host maps its surfaces, beside MapLeveeOperations: app.MapBilling(<YourCaller>) (dotnet levee explain LEVEE196)",
                Message(Assert.Single(output.Errors, e => e.Id == "LEVEE196")));
        }
    }

    [Fact]
    public async Task A_Host_part_with_several_mappings_is_told_them_as_alternatives()
    {
        var part = await PartAsync(Part.Replace("DescribeBilling(this IEndpointRouteBuilder endpoints)", "MapBillingAdmin(this IEndpointRouteBuilder endpoints)", StringComparison.Ordinal));

        var output = await Compile("Host", "Acme.Host", "namespace Acme.Host;\npublic static class Program { }", part);

        Assert.Contains("beside MapLeveeOperations: app.MapBilling(<YourCaller>), or app.MapBillingAdmin()", Message(Assert.Single(output.Errors, e => e.Id == "LEVEE196")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_Host_part_whose_module_isnt_composed_where_the_Host_composes_is_refused(bool composed, bool refused)
    {
        var contracts = await Compile("Contracts", "Acme.Billing.Contracts", """
            namespace Acme.Billing.Contracts;
            [Operation("billing.open", "member")]
            public sealed record OpenInvoice(Guid Id) : IOperation<Unit>;
            """);
        var application = await Compile("Application", "Acme.Billing.Application", """
            namespace Acme.Billing.Application;
            internal sealed class OpenInvoiceHandler : IOperationHandler<Acme.Billing.Contracts.OpenInvoice, Unit>
            {
                public System.Threading.Tasks.Task<Result<Unit>> HandleAsync(Acme.Billing.Contracts.OpenInvoice operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<Unit>>(Unit.Value);
            }
            """, contracts.Reference());
        // What it sends: a part that names none of the module's operations sends none.
        var part = await PartAsync(Part.Replace("public static class BillingHost\n{", "public static class BillingHost\n{\n    public static object Opened() => new Acme.Billing.Contracts.OpenInvoice(Guid.Empty);", StringComparison.Ordinal),
            contracts.Reference());

        var output = await Compile("Host", "Acme.Host", "using Acme.Billing.Host;\nnamespace Acme.Host;\npublic static class Program { public static void Map(WebApplication app) => app.MapBilling(http => null); }",
            [part, contracts.Reference(), .. composed ? new[] { application.Reference() } : []]);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE198"));
        if (refused)
        {
            Assert.StartsWith("Acme.Host references Acme.Billing.Host, a Host part sending Acme.Billing.Contracts's operations, and Acme.Host, where it composes, serves none of OpenInvoice",
                Message(Assert.Single(output.Errors, e => e.Id == "LEVEE198")), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("internal static class Outer { private sealed class Hidden : IStartCheck { public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]); } }", true)]
    [InlineData("file sealed class Hidden : IStartCheck { public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]); }", true)]
    [InlineData("internal sealed class Hidden<T> : IStartCheck { public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]); }", true)]
    [InlineData("internal sealed class Hidden : IStartCheck { public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]); }", false)]
    public async Task A_start_check_its_registration_cant_name_is_refused(string declaration, bool refused)
    {
        var output = await Compile("Adapter", "Acme.Billing.Adapters", "namespace Acme.Billing.Adapters;\n" + declaration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE197"));
    }

    [Fact]
    public async Task A_Host_part_with_no_mapping_is_told_the_conventional_one()
    {
        var part = await PartAsync("namespace Acme.Billing.Host;\npublic static class Pages { public static int Count => 0; }");

        var output = await Compile("Host", "Acme.Host", "namespace Acme.Host;\npublic static class Program { }", part);

        Assert.Contains("Fix: declare its mapping in Acme.Billing.Host, public static IEndpointRouteBuilder Map<YourPart>(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)",
            Message(Assert.Single(output.Errors, e => e.Id == "LEVEE196")), StringComparison.Ordinal);
    }

    private const string Asked = """
        namespace Acme.Billing;
        internal sealed class BillingGrants : IAccessGrants
        {
            public System.Collections.Generic.IReadOnlyCollection<string> Words => ["billing"];
            public System.Threading.Tasks.ValueTask<bool> GrantsAsync(AccessRequest request, System.Threading.CancellationToken ct) => System.Threading.Tasks.ValueTask.FromResult(false);
        }
        internal sealed class LedgerAtStart : IStartCheck
        {
            public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) =>
                System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]);
        }
        """;

    [Theory]
    [InlineData("Application", true, true)]
    [InlineData("Adapter", false, true)]
    [InlineData("Composition", false, false)]
    public async Task A_modules_grants_and_checks_are_composed_by_its_projects_registration(string role, bool grant, bool check)
    {
        var output = await Compile(role, "Acme.Billing", Asked);

        var registration = output.Compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("Levee.Assembly.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Equal(grant, registration.Contains("ServiceDescriptor.Singleton<global::Levee.IAccessGrants, global::Acme.Billing.BillingGrants>()", StringComparison.Ordinal));
        Assert.Equal(check, registration.Contains("ServiceDescriptor.Scoped<global::Levee.IStartCheck, global::Acme.Billing.LedgerAtStart>()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_grant_and_a_check_are_registered_once_however_many_roots_run_their_registration()
    {
        var output = await Compile("Application", "Acme.Billing", Asked);
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var assembly = new AssemblyLoadContext("billing", isCollectible: true).LoadFromStream(new MemoryStream(image.ToArray()));
        var register = assembly.GetTypes().Single(t => t.Name.StartsWith("LeveeRegistration_", StringComparison.Ordinal)).GetMethod("Register")!;
        var services = new ServiceCollection();

        register.Invoke(null, [services, null]);
        register.Invoke(null, [services, null]);

        Assert.Single(services, d => d.ServiceType == typeof(IAccessGrants));
        Assert.Single(services, d => d.ServiceType == typeof(IStartCheck));
    }
}
