namespace Levee.Analyzers.Tests;

public sealed partial class RuleTests
{
    private const string Wiring = """
        using Microsoft.Extensions.DependencyInjection;
        public static class Wiring
        {
            public static IServiceCollection AddZipCodes(this IServiceCollection services) => services;
            public static void AddMaps(this IServiceCollection services) { }
            public static int CountDescriptors(this IServiceCollection services) => services.Count;
        }
        """;

    [Theory]
    [InlineData("services.AddZipCodes();", false)]
    [InlineData("services.AddMaps();", false)]
    [InlineData("services.AddZipCodes().AddMaps();", false)]
    [InlineData("services.AddZipCodes().Clear();", false)]
    [InlineData("return services.AddZipCodes();", false)]
    [InlineData("var count = services.CountDescriptors();", true)]
    [InlineData("services.CountDescriptors();", true)]
    [InlineData("var held = services.AddZipCodes();", true)]
    [InlineData("System.Console.WriteLine(services.AddZipCodes());", true)]
    public async Task Composition_calls_an_adapters_registration_to_register_and_nothing_else(string call, bool refused)
    {
        var adapter = await CompileNamedByRole("Adapter", Wiring);
        Assert.Empty(adapter.Errors);

        var composition = await CompileNamedByRole("Composition", $$"""
            using Microsoft.Extensions.DependencyInjection;
            public static class Root
            {
                public static IServiceCollection AddApp(this IServiceCollection services)
                {
                    {{call}}
                    return services;
                }
            }
            """, "App", adapter.Reference());

        Assert.DoesNotContain(composition.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, composition.Ids.Contains("LEVEE015"));
    }

    [Fact]
    public async Task Composition_hands_out_none_of_the_applications_types()
    {
        var application = await CompileWithTasks("Application", "namespace App;\npublic sealed class TicketSteps;", "App.Application");
        var output = await CompileWithTasks("Composition", """
            public static class Wiring
            {
                public static App.TicketSteps Steps(this IServiceProvider services) => new();
            }
            """, "App.Composition", application.Reference());

        Assert.Contains("LEVEE014", output.Ids);
    }

    [Theory]
    [InlineData("services.AddZipCodes()", false)]
    [InlineData("App.Adapters.ZipCodeOptions.Parse(\"x\")", true)]
    [InlineData("App.Adapters.ZipCodes.Warm()", true)]
    public async Task Composition_calls_an_adapters_own_registration_and_nothing_else_of_it(string expression, bool refused)
    {
        var adapters = await CompileWithTasks("Adapter", """
            namespace App.Adapters;
            public static class ZipCodes
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddZipCodes(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
                public static int Warm() => 1;
            }
            public sealed record ZipCodeOptions(string Key) { public static ZipCodeOptions Parse(string key) => new(key); }
            """, "App.Adapters");
        var output = await CompileWithTasks("Composition", $"using App.Adapters;\ninternal static class Wiring {{ public static void Go(Microsoft.Extensions.DependencyInjection.IServiceCollection services) => {expression}; }}",
            "App.Composition", adapters.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE015"));
    }

    [Theory]
    [InlineData("App.Rules.Decide()", true)]
    [InlineData("new App.Settings(3)", false)]
    [InlineData("(System.Func<int>)App.Rules.Decide", true)]
    public async Task Composition_wires_the_application_and_never_drives_it(string expression, bool refused)
    {
        var application = await CompileWithTasks("Application", "namespace App;\npublic static class Rules { public static int Decide() => 1; }\npublic sealed record Settings(int Limit);",
            "App.Application");
        var output = await CompileWithTasks("Composition", $"internal static class Wiring {{ public static object Go() => {expression}; }}", "App.Composition", application.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE015"));
    }

    [Theory]
    [InlineData(false, "moves into a Composition project, which this app has none of yet: a project with <LeveeRole>Composition</LeveeRole> referencing the Adapters project")]
    [InlineData(true, "wiring that needs Ticket moves into App.Composition, beside the app's registration")]
    public async Task A_hosts_wiring_that_names_a_domain_type_is_told_where_it_moves_with_or_without_a_Composition_project(bool composed, string fix)
    {
        var domain = await CompileWithTasks("Domain", "namespace App;\npublic sealed class Ticket;", "App.Domain");
        var composition = await CompileWithTasks("Composition", "public static class Wiring { public static void Add() { } }", "App.Composition");
        var host = await CompileWithTasks("Host", "public static class Program { public static Type Root() => typeof(App.Ticket); }", "App.Host",
            [domain.Reference(), .. composed ? new[] { composition.Reference() } : []]);

        var refused = Assert.Single(host.Errors, e => e.Id == "LEVEE013").GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(fix, refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_reaches_nothing_of_the_applications_through_var()
    {
        var application = await CompileWithTasks("Application", "namespace App;\npublic sealed class TicketSteps { public void Report() { } }", "App.Application");
        var kernel = await CompileWithTasks("Kernel", "public static class Smuggle { public static object Steps() => new(); }", "App.Kernel");
        var composition = await CompileWithTasks("Composition", """
            public static class Wiring
            {
                public static App.TicketSteps Steps(this IServiceProvider services) => new();
            }
            """, "App.Composition", application.Reference());
        var host = await CompileWithTasks("Host", """
            public static class Program
            {
                public static void Run(IServiceProvider services)
                {
                    var steps = services.Steps();
                    steps.Report();
                }
            }
            """, "App.Host", application.Reference(), composition.Reference(), kernel.Reference());

        Assert.Contains("LEVEE013", host.Ids);
    }

    [Fact]
    public async Task A_host_reaches_no_application_method_through_a_delegate()
    {
        var application = await CompileWithTasks("Application", "namespace App;\npublic static class Rules { public static int Decide() => 1; }", "App.Application");
        var host = await CompileWithTasks("Host", """
            public static class Program
            {
                public static int Run() { System.Func<int> f = App.Rules.Decide; return f(); }
            }
            """, "App.Host", application.Reference());

        Assert.Contains("LEVEE013", host.Ids);
    }

    [Theory]
    [InlineData("App.Kernel.IWorkDesk", true)]
    [InlineData("App.IOwnDesk", false)]
    public async Task Application_implements_nothing_of_Kernels_that_would_hand_it_out(string contract, bool refused)
    {
        var kernel = await CompileWithTasks("Kernel", "namespace App.Kernel;\npublic interface IWorkDesk { int Next(); }", "App.Kernel");
        var application = await CompileWithTasks("Application", $$"""
            namespace App;
            public interface IOwnDesk { int Next(); }
            internal sealed class JobBroker : {{contract}} { public int Next() => 1; }
            """, "App.Application", kernel.Reference());

        Assert.Equal(refused, application.Ids.Contains("LEVEE016"));
    }

    [Theory]
    [InlineData("Vendor.IHealthCheck", true)]
    [InlineData("IEquatable<Probe>", false)]
    public async Task Application_implements_no_packages_interface(string contract, bool refused)
    {
        var vendor = await Probe.CompileAsync(new Probe.Settings(""), "namespace Vendor; public interface IHealthCheck { void Check(); }", "Vendor.Abstractions");
        var output = await CompileAgainstLevee("Application", $"public sealed class Probe : {contract} {{ public void Check() {{ }} public bool Equals(Probe? other) => true; }}", "App",
            vendor.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE016"));
    }

    [Theory]
    [InlineData("public abstract class Desk { public abstract void Next(); }", "public override void Next() { }", true)]
    [InlineData("public abstract class Desk { public void Next() => NextCore(); protected abstract void NextCore(); }", "protected override void NextCore() { }", true)]
    [InlineData("public class Desk { public virtual void Next() { } }", "public override void Next() { }", true)]
    [InlineData("public abstract class ValueObject { protected abstract System.Collections.Generic.IEnumerable<object> GetEqualityComponents(); }", "protected override System.Collections.Generic.IEnumerable<object> GetEqualityComponents() => [];", false)]
    public async Task A_shared_base_with_anything_to_override_is_a_way_in(string kernel, string member, bool refused)
    {
        var shared = await CompileAgainstLevee("Kernel", $"namespace App.Kernel;\n{kernel}", "App.Kernel");
        var name = kernel.Contains("ValueObject", StringComparison.Ordinal) ? "ValueObject" : "Desk";
        var output = await CompileAgainstLevee("Application", $"namespace App;\npublic sealed class Thing : App.Kernel.{name} {{ {member} }}", "App.Application", shared.Reference());

        Assert.True(refused == output.Ids.Contains("LEVEE016"), string.Join("\n", output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Fact]
    public async Task A_records_own_value_semantics_are_no_way_in()
    {
        var shared = await CompileAgainstLevee("Kernel", "namespace App.Kernel;\npublic abstract record Id(Guid Value);", "App.Kernel");
        var output = await CompileAgainstLevee("Domain", "namespace App;\npublic sealed record OrderId(Guid Value) : App.Kernel.Id(Value);", "App.Domain", shared.Reference());

        Assert.DoesNotContain("LEVEE016", output.Ids);
    }

    [Fact]
    public async Task A_shared_bases_indexer_is_a_way_in()
    {
        var shared = await CompileAgainstLevee("Kernel", "namespace App.Kernel;\npublic abstract class Lookup { public abstract string this[string key] { get; } }", "App.Kernel");
        var output = await CompileAgainstLevee("Application", "namespace App;\npublic sealed class Thing : App.Kernel.Lookup { public override string this[string key] => key; }", "App.Application", shared.Reference());

        Assert.Contains("LEVEE016", output.Ids);
    }

    [Fact]
    public async Task An_operation_carrying_a_shared_marker_is_data_not_a_way_in()
    {
        var kernel = await Compile("Kernel", "namespace App.Kernel;\npublic interface ITenantScoped { string TenantId { get; } }", "App.Kernel");
        var application = await Compile("Application", """
            namespace App.Engine;
            [Operation("engine.read", "runtime", Internal = true)]
            public sealed record ReadCredentials(string TenantId) : IOperation<int>, App.Kernel.ITenantScoped, IScopedOperation
            {
                string IScopedOperation.ScopeKey => TenantId;
            }
            """, "App.Application", kernel.Reference());

        Assert.DoesNotContain("LEVEE016", application.Ids);
    }

    [Theory]
    [InlineData("public sealed class Live { }", true)]
    [InlineData("public static class Wiring { public static int Count => 1; }", true)]
    [InlineData("public static class Wiring { public static void Run() { } }", true)]
    [InlineData("public static class Wiring { public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddApp(this Microsoft.Extensions.DependencyInjection.IServiceCollection s) => s; }", false)]
    [InlineData("internal sealed class Live { }", false)]
    public async Task Composition_exposes_only_registration(string declaration, bool refused)
    {
        var output = await CompileWithCollections("Composition", declaration, "App.Composition");

        Assert.Equal(refused, output.Ids.Contains("LEVEE014"));
    }
}
