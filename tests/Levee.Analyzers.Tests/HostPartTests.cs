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
        namespace Microsoft.AspNetCore.Mvc
        {
            [Controller] public abstract class ControllerBase { public Microsoft.AspNetCore.Http.HttpContext HttpContext => new(); }
            public abstract class Controller : ControllerBase { }
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class ControllerAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class NonControllerAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Method)] public sealed class NonActionAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Parameter | System.AttributeTargets.Property)] public sealed class FromServicesAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Parameter | System.AttributeTargets.Property)] public sealed class FromBodyAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Property)] public sealed class BindPropertyAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Parameter | System.AttributeTargets.Property)] public class ModelBinderAttribute : System.Attribute, Microsoft.AspNetCore.Mvc.ModelBinding.IBinderTypeProviderMetadata { public ModelBinderAttribute(System.Type binderType) { } }
        }
        namespace Microsoft.AspNetCore.Mvc.ModelBinding
        {
            public interface IBinderTypeProviderMetadata { }
        }
        namespace Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure
        {
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class PageModelAttribute : System.Attribute { }
        }
        namespace Microsoft.AspNetCore.Mvc.RazorPages
        {
            public abstract class PageModel { public Microsoft.AspNetCore.Http.HttpContext HttpContext => new(); }
            public abstract class Page { }
            [System.AttributeUsage(System.AttributeTargets.Method)] public sealed class NonHandlerAttribute : System.Attribute { }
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
    // An endpoint's hook, from the container: no request binds a delegate.
    [InlineData("public static class Routes { public static IEndpointRouteBuilder MapBilling(this IEndpointRouteBuilder e) => e.MapPost(\"/sweep\", (HttpContext http, Func<HttpContext, Principal?> caller) => caller(http)?.Subject); }", false)]
    // A controller's action and a page's handler, found by convention rather than mapped: ASP.NET binds their parameters from the request too.
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Sweep(SystemPrincipal caller) => caller.Subject; }", true)]
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.Controller { public string Sweep([Microsoft.AspNetCore.Mvc.FromBody] Principal caller) => caller.Subject; }", true)]
    [InlineData("public sealed class InvoicesController { public string Sweep(Principal[] callers) => callers[0].Subject; }", true)]
    [InlineData("[Microsoft.AspNetCore.Mvc.Controller] public class Invoices { public string Sweep(Principal caller) => caller.Subject; }", true)]
    [InlineData("public sealed class InvoicesPage : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public void OnPostSweep(Principal caller) { } }", true)]
    [InlineData("public sealed class Invoicescontroller { public string Sweep(Principal caller) => caller.Subject; }", true)]
    [InlineData("public abstract class Swept : Microsoft.AspNetCore.Mvc.ControllerBase { public string Sweep(Principal caller) => caller.Subject; } public sealed class Invoices : Swept { }", true)]
    [InlineData("public abstract class Swept<T> : Microsoft.AspNetCore.Mvc.ControllerBase { public string Sweep(T caller) => \"\"; } public sealed class Invoices : Swept<SystemPrincipal> { }", true)]
    [InlineData("[Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure.PageModel] public sealed class InvoicesPage { public void OnGetAsync(Principal caller) { } }", true)]
    [InlineData("public sealed class InvoicesPage : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { [Microsoft.AspNetCore.Mvc.BindProperty] public Principal? Caller { get; set; } }", true)]
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.ControllerBase { [Microsoft.AspNetCore.Mvc.FromBody] public Principal? Caller { get; set; } }", true)]
    [InlineData("public abstract class Bound<T> : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { [Microsoft.AspNetCore.Mvc.BindProperty] public T? Caller { get; set; } } "
        + "public sealed class InvoicesPage : Bound<SystemPrincipal> { }", true)]
    // A collection MVC binds element by element, a class of the app's own deriving from one too.
    [InlineData("public sealed class SystemCallers : System.Collections.Generic.List<SystemPrincipal>; public sealed class InvoicesController { public int Sweep(SystemCallers callers) => callers.Count; }", true)]
    [InlineData("public sealed class Callers : System.Collections.Generic.Dictionary<string, Principal>; public sealed class InvoicesController { public int Sweep(Callers callers) => callers.Count; }", true)]
    [InlineData("public sealed class InvoicesController { public int Sweep(System.Collections.Generic.List<System.Collections.Generic.List<SystemPrincipal>> callers) => callers.Count; }", true)]
    // A delegate a binder of its own makes from the request isn't the Host's.
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.ControllerBase { public string? Sweep([Microsoft.AspNetCore.Mvc.ModelBinder(typeof(object))] Func<Principal?> caller) => caller()?.Subject; }", true)]
    // Routed both ways: a page model's handler is Razor's whatever MVC is told of it.
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { [Microsoft.AspNetCore.Mvc.NonAction] public void OnPost(Principal caller) { } }", true)]
    // The Host's delegate, taken by the constructor or from the container: the caller the Host maps.
    [InlineData("public sealed class InvoicesController(Func<HttpContext, Principal?> caller) : Microsoft.AspNetCore.Mvc.ControllerBase { public string? Sweep() => caller(HttpContext)?.Subject; }", false)]
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.ControllerBase { public string? Sweep([Microsoft.AspNetCore.Mvc.FromServices] Func<HttpContext, Principal?> caller) => caller(HttpContext)?.Subject; }", false)]
    [InlineData("public sealed class InvoicesPage(Func<HttpContext, Principal?> caller) : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public string? OnPost() => caller(HttpContext)?.Subject; }", false)]
    // A collection of itself, or of one that grows with each element, holds no principal however far it's read.
    [InlineData("public sealed class Nodes : System.Collections.Generic.List<Nodes>; public sealed class InvoicesController { public int Sweep(Nodes nodes) => nodes.Count; }", false)]
    [InlineData("public class Rows<T> : System.Collections.Generic.List<Rows<T[]>>; public sealed class InvoicesController { public int Sweep(Rows<int> rows) => rows.Count; }", false)]
    [InlineData("public delegate Next Next(); public sealed class InvoicesController { public int Sweep(System.Collections.Generic.List<Next> next) => next.Count; }", false)]
    // Not routed: a method MVC is told isn't an action or a handler, a page's method that isn't a handler, a class that isn't a controller.
    [InlineData("public sealed class InvoicesController : Microsoft.AspNetCore.Mvc.ControllerBase { [Microsoft.AspNetCore.Mvc.NonAction] public string Named(Principal caller) => caller.Subject; }", false)]
    [InlineData("[Microsoft.AspNetCore.Mvc.NonController] public sealed class InvoicesController { public string Named(Principal caller) => caller.Subject; }", false)]
    [InlineData("public sealed class InvoicesPage : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public string Named(Principal caller) => caller.Subject; "
        + "[Microsoft.AspNetCore.Mvc.RazorPages.NonHandler] public string OnNamed(Principal caller) => caller.Subject; }", false)]
    [InlineData("internal sealed class InvoicesController { public string Named(Principal caller) => caller.Subject; }", false)]
    [InlineData("public static class Billing { public sealed class HelperController { public string Named(Principal caller) => caller.Subject; } }", false)]
    [InlineData("public abstract class Swept : Microsoft.AspNetCore.Mvc.ControllerBase { public virtual string Sweep(Principal caller) => caller.Subject; } "
        + "public sealed class Invoices : Swept { [Microsoft.AspNetCore.Mvc.NonAction] public override string Sweep(Principal caller) => caller.Subject; }", false)]
    [InlineData("public sealed class InvoicesPage : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public void On(Principal caller) { } public void OnAsync(Principal caller) { } }", false)]
    [InlineData("public static class Invoices { public static string Named(Principal caller) => caller.Subject; }", false)]
    public async Task A_Host_part_takes_its_callers_from_the_Host(string code, bool refused)
    {
        var output = await Compile("HostPart", "Acme.Billing.Host", "namespace Acme.Billing.Host;\n" + code);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE021"));
        if (refused)
        {
            Assert.Contains("in a Host part, deciding there who a request's caller is", Message(Assert.Single(output.Errors)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_page_whose_model_is_another_assemblys_is_judged_by_that_models_handlers()
    {
        var shared = await Probe.CompileAsync("", "namespace Acme.Shared;\npublic class InvoicesModel : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public void OnPost(Levee.Principal caller) { } }",
            "Acme.Shared", [GeneratorTests.Levee, await AspNet.Value]);

        var output = await Compile("HostPart", "Acme.Billing.Host",
            "namespace Acme.Billing.Host;\npublic sealed class Invoices : Microsoft.AspNetCore.Mvc.RazorPages.Page { public Acme.Shared.InvoicesModel Model => new(); }", shared.Reference());

        Assert.StartsWith("The handler InvoicesModel.OnPost's caller, a Principal ASP.NET binds from the request, in a Host part",
            Message(Assert.Single(output.Errors, e => e.Id == "LEVEE021")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Acme.Shared")]
    // A library's own namespace, whatever it shares with ASP.NET's, is no framework base.
    [InlineData("Microsoft.AspNetCore.Acme")]
    public async Task An_action_a_Host_part_inherits_from_another_assembly_is_judged_where_its_controller_exposes_it(string @namespace)
    {
        var shared = await Probe.CompileAsync("", $"namespace {@namespace};\npublic abstract class Swept<T> : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Sweep(T caller) => \"\"; }}",
            "Acme.Shared", [GeneratorTests.Levee, await AspNet.Value]);

        var output = await Compile("HostPart", "Acme.Billing.Host", $"namespace Acme.Billing.Host;\npublic sealed class Invoices : {@namespace}.Swept<SystemPrincipal> {{ }}", shared.Reference());

        Assert.StartsWith("The action Invoices.Sweep's caller, a SystemPrincipal ASP.NET binds from the request, in a Host part",
            Message(Assert.Single(output.Errors, e => e.Id == "LEVEE021")), StringComparison.Ordinal);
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
    [InlineData("internal struct Hidden : IStartCheck { public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]); }", true)]
    // A class in a struct is a class: the registration names it through the struct.
    [InlineData("internal struct Outer { internal sealed class Hidden : IStartCheck { public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]); } }", false)]
    public async Task A_start_check_its_registration_cant_name_is_refused(string declaration, bool refused)
    {
        var output = await Compile("Adapter", "Acme.Billing.Adapters", "namespace Acme.Billing.Adapters;\n" + declaration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE197"));
        Assert.Equal(!refused, output.Compilation.SyntaxTrees.Any(t => t.ToString().Contains("global::Levee.IStartCheck, global::Acme.Billing.Adapters.", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("internal readonly record struct", true)]
    [InlineData("internal sealed record", false)]
    public async Task A_grant_the_container_cant_compose_is_refused_with_the_class_it_takes(string kind, bool refused)
    {
        // A grant and a start check at once: told once.
        var output = await Compile("Application", "Acme.Billing.Application", "namespace Acme.Billing.Application;\n" + kind + """
             BillingGrants : IAccessGrants, IStartCheck
            {
                public System.Collections.Generic.IReadOnlyCollection<string> Words => ["billing"];
                public System.Threading.Tasks.ValueTask<bool> GrantsAsync(AccessRequest request, System.Threading.CancellationToken ct) => System.Threading.Tasks.ValueTask.FromResult(false);
                public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<StartProblem>> ProblemsAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<StartProblem>>([]);
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE197"));
        if (refused)
        {
            Assert.StartsWith("Acme.Billing.Application.BillingGrants is a struct, which the container composes only as a class, and its project's generated registration",
                Message(Assert.Single(output.Errors, e => e.Id == "LEVEE197")), StringComparison.Ordinal);
        }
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
