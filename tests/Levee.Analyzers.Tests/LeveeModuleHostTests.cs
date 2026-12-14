using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// The Host side of a module of Levee's own: referenced by a Host alone (LEVEE002), activated and mapped there (LEVEE196),
/// its module composed where the Host composes (LEVEE198).
/// </summary>
public sealed class LeveeModuleHostTests
{
    /// <summary>A module of Levee's own and its Host side, named as Levee's core lets derive its modules.</summary>
    private static readonly Lazy<Task<(MetadataReference Module, MetadataReference Host)>> Packages = new(async () =>
    {
        var module = await HostPartTests.Compile("", "Levee.Fixtures.Tally", """
            [assembly: LeveeModule(typeof(Levee.Fixtures.Tally.TallyModule), "tally")]
            namespace Levee.Fixtures.Tally;
            public sealed class TallyModule : LeveeModule { }
            """);
        var host = await HostPartTests.Compile("", "Levee.Fixtures.Tally.Host", """
            [assembly: LeveeModuleHost("tally")]
            namespace Levee;
            public static class TallyHost
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddLeveeTally(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
                public static IEndpointRouteBuilder MapLeveeTally(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller) => endpoints;
            }
            """, module.Reference());
        // Built as Levee's packages are, where no analyzer runs: no role is asked of either.
        Assert.All([.. module.Errors, .. host.Errors], e => Assert.Equal("LEVEE001", e.Id));
        return (module.Reference(), host.Reference());
    });

    private const string Root = "namespace Acme.Composition;\ninternal static class Nothing { }";

    private static async Task<MetadataReference> Composition(bool composesTally)
    {
        var (module, _) = await Packages.Value;
        var composition = await HostPartTests.Compile("Composition", "Acme.Composition", Root, composesTally ? [module] : []);
        Assert.Empty(composition.Errors);
        return composition.Reference();
    }

    private static async Task<Probe.Output> HostAsync(string body, bool composesTally = true)
    {
        var (module, host) = await Packages.Value;
        return await HostPartTests.Compile("Host", "Acme.Host", $$"""
            namespace Acme.Host;
            internal static class Program
            {
                public static void Serve(Microsoft.Extensions.DependencyInjection.IServiceCollection services, WebApplication app)
                {
                    {{body}}
                }
            }
            """, module, host, await Composition(composesTally));
    }

    private static IEnumerable<string> Messages(Probe.Output output, string id) =>
        output.Errors.Where(d => d.Id == id).Select(d => d.GetMessage(CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("Composition", true)]
    [InlineData("Adapter", true)]
    [InlineData("Host", false)]
    [InlineData("Tool", false)]
    [InlineData("PipelineTest", false)]
    [InlineData("BrowserTest", false)]
    [InlineData("UnitTest", false)]
    [InlineData("TestSupport", false)]
    public async Task Only_a_Host_or_its_Tool_references_a_modules_Host_side(string role, bool refused)
    {
        var (module, host) = await Packages.Value;

        var output = await HostPartTests.Compile(role, "Acme.Referencing", Root, module, host);

        Assert.Equal(refused, Messages(output, "LEVEE002").Any(m => m.Contains("Levee.Fixtures.Tally.Host, the Host side of Levee's module tally", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_Host_that_activates_and_maps_the_Host_side_of_a_module_it_composes_is_held()
    {
        var output = await HostAsync("services.AddLeveeTally();\napp.MapLeveeTally(_ => null);");

        Assert.DoesNotContain(output.Ids, id => id is "LEVEE196" or "LEVEE198");
    }

    [Fact]
    public async Task A_Host_that_neither_activates_nor_maps_a_modules_Host_side_is_refused_for_each()
    {
        var output = await HostAsync("");

        Assert.Collection(Messages(output, "LEVEE196").Order(StringComparer.Ordinal),
            m => Assert.Contains("and calls none of its mappings", m, StringComparison.Ordinal),
            m => Assert.Contains("and doesn't activate it", m, StringComparison.Ordinal));
        Assert.Contains(Messages(output, "LEVEE196"), m => m.Contains("Fix: call its activation where the Host registers its services: builder.Services.AddLeveeTally()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Host_whose_composition_doesnt_compose_the_module_its_Host_side_serves_is_refused()
    {
        var output = await HostAsync("services.AddLeveeTally();\napp.MapLeveeTally(_ => null);", composesTally: false);

        Assert.Contains(Messages(output, "LEVEE198"), m => m.StartsWith("Acme.Host references Levee.Fixtures.Tally.Host, the Host side of Levee's module tally, and Acme.Composition", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("app.MapLeveeTally(_ => null);", false, true)]
    [InlineData("services.AddLeveeTally();", true, false)]
    public async Task Mapped_and_activated_are_each_held_apart(string body, bool unmapped, bool inactive)
    {
        var output = await HostAsync(body);

        Assert.Equal(unmapped, Messages(output, "LEVEE196").Any(m => m.Contains("calls none of its mappings", StringComparison.Ordinal)));
        Assert.Equal(inactive, Messages(output, "LEVEE196").Any(m => m.Contains("doesn't activate it", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_Host_side_that_declares_no_activation_is_held_to_its_mapping_alone_and_a_generic_one_is_an_activation()
    {
        var (module, _) = await Packages.Value;
        var endpoints = await HostPartTests.Compile("", "Levee.Fixtures.Tally.Host", """
            [assembly: LeveeModuleHost("tally")]
            namespace Levee;
            public static class TallyHost
            {
                public static IEndpointRouteBuilder MapLeveeTally(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller) => endpoints;
            }
            """, module);
        var generic = await HostPartTests.Compile("", "Levee.Fixtures.Tally.Host", """
            [assembly: LeveeModuleHost("tally")]
            namespace Levee;
            public static class TallyHost
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddLeveeTally<TStore>(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
                public static IEndpointRouteBuilder MapLeveeTally(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller) => endpoints;
            }
            """, module);
        static string Serving(string body) => $$"""
            namespace Acme.Host;
            internal static class Program
            {
                public static void Serve(Microsoft.Extensions.DependencyInjection.IServiceCollection services, WebApplication app) { {{body}} }
            }
            """;

        var mappedOnly = await HostPartTests.Compile("Host", "Acme.Host", Serving("app.MapLeveeTally(_ => null);"), module, endpoints.Reference(), await Composition(composesTally: true));
        var genericUnactivated = await HostPartTests.Compile("Host", "Acme.Host", Serving("app.MapLeveeTally(_ => null);"), module, generic.Reference(), await Composition(composesTally: true));
        var genericActivated = await HostPartTests.Compile("Host", "Acme.Host", Serving("services.AddLeveeTally<object>();\napp.MapLeveeTally(_ => null);"), module, generic.Reference(),
            await Composition(composesTally: true));

        Assert.DoesNotContain("LEVEE196", mappedOnly.Ids);
        Assert.Contains(Messages(genericUnactivated, "LEVEE196"), m => m.Contains("builder.Services.AddLeveeTally<<YourStore>>()", StringComparison.Ordinal));
        Assert.DoesNotContain("LEVEE196", genericActivated.Ids);
    }

    [Fact]
    public async Task A_Host_that_composes_itself_composes_the_module_its_Host_side_serves()
    {
        var (module, host) = await Packages.Value;
        var contracts = await HostPartTests.Compile("Contracts", "Acme.Contracts", """
            namespace Acme.Contracts;
            [Operation("acme.ping", "member")]
            public sealed record Ping(Guid Id) : IOperation<Unit>;
            """);
        var application = await HostPartTests.Compile("Application", "Acme.Application", """
            namespace Acme.Application;
            internal sealed class PingHandler : IOperationHandler<Acme.Contracts.Ping, Unit>
            {
                public System.Threading.Tasks.Task<Result<Unit>> HandleAsync(Acme.Contracts.Ping operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<Unit>>(Unit.Value);
            }
            """, contracts.Reference());
        static string Serving(string body) => $$"""
            namespace Acme.Host;
            internal static class Program
            {
                public static void Serve(Microsoft.Extensions.DependencyInjection.IServiceCollection services, WebApplication app) { {{body}} }
            }
            """;

        var composing = await HostPartTests.Compile("Host", "Acme.Host", Serving("services.AddLeveeTally();\napp.MapLeveeTally(_ => null);"),
            module, host, contracts.Reference(), application.Reference());
        var notComposing = await HostPartTests.Compile("Host", "Acme.Host", Serving("services.AddLeveeTally();\napp.MapLeveeTally(_ => null);"),
            host, contracts.Reference(), application.Reference());

        Assert.DoesNotContain("LEVEE198", composing.Ids);
        Assert.Contains("[assembly: global::Levee.LeveeComposedModule(\"tally\", 0)]", composing.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        Assert.Contains(Messages(notComposing, "LEVEE198"), m => m.Contains("and Acme.Host, where it composes, doesn't compose tally", StringComparison.Ordinal));
    }
}
