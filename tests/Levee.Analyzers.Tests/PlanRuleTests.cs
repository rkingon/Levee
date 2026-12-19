using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A plan, a flag and a tenant's settings are records the app declares, in Contracts beside its operations: named by type
/// where a gate, a plan or <c>IPlans</c> names one, never improvised (LEVEE240).
/// </summary>
public sealed class PlanRuleTests
{
    private static Task<Probe.Output> Compile(string role, string code, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\n" + code, "App." + role,
            [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    private const string Declared = """
        namespace App;
        [Flag("exports.csv")] public sealed record CsvExports;
        [Plan("free", Default = true)] public sealed record Free;
        [Plan("pro", Flags = [typeof(CsvExports)])] public sealed record Pro;
        [TenantSettings("branding")] public sealed record Branding(string Accent = "#0a66c2", int Seats = 5);
        public sealed record Unmarked;
        [Operation("exports.csv", "member")] [Gated(typeof(CsvExports))]
        public sealed record ExportCsv(string Tenant) : IOperation<string>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }
        """;

    [Fact]
    public async Task Declared_beside_an_operation_and_named_by_type_is_held()
    {
        var output = await Compile("Contracts", Declared);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE240");
    }

    [Theory]
    [InlineData("[Gated(typeof(Unmarked))]", "Gate's [Gated(typeof(Unmarked))] names Unmarked, which isn't a [Flag] record")]
    [InlineData("[Plan(\"team\", Flags = [typeof(Unmarked)])]", "Gate's [Plan(Flags = [typeof(Unmarked)])] names Unmarked, which isn't a [Flag] record")]
    public async Task A_gate_or_a_plan_naming_what_isnt_a_flag_is_refused(string attribute, string refused)
    {
        var output = await Compile("Contracts", Declared + $$"""

            [Operation("exports.gate", "member")] {{attribute}}
            public sealed record Gate(string Tenant) : IOperation<string>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);

        Assert.StartsWith(refused, Message(Assert.Single(output.Errors, e => e.Id == "LEVEE240")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plans.IsOnAsync<CsvExports>(ct)", null)]
    [InlineData("plans.SettingsAsync<Branding>(ct)", null)]
    [InlineData("plans.SetSettingsAsync(\"acme\", new Branding(), ct)", null)]
    [InlineData("flags.IsOnAsync<CsvExports>(ct)", null)]
    [InlineData("plans.IsOnAsync<Unmarked>(ct)", "IPlans.IsOnAsync<Unmarked> names Unmarked, which isn't a [Flag] record")]
    [InlineData("flags.IsOnAsync<Unmarked>(ct)", "IFlags.IsOnAsync<Unmarked> names Unmarked, which isn't a [Flag] record")]
    [InlineData("plans.IsOnAsync<Branding>(ct)", "IPlans.IsOnAsync<Branding> names Branding, which isn't a [Flag] record")]
    [InlineData("plans.SettingsAsync<Unmarked>(ct)", "IPlans.SettingsAsync<Unmarked> names Unmarked, which isn't a [TenantSettings] record")]
    [InlineData("plans.SetSettingsAsync(\"acme\", new Unmarked(), ct)", "IPlans.SetSettingsAsync<Unmarked> names Unmarked, which isn't a [TenantSettings] record")]
    public async Task IPlans_and_IFlags_read_and_write_a_declared_record_by_its_type(string call, string? refused)
    {
        var contracts = await Compile("Contracts", Declared);
        Assert.Empty(contracts.Errors);

        var output = await Compile("Application", $$"""
            namespace App.Application;
            internal static class Reads
            {
                public static Task Read(IPlans plans, IFlags flags, CancellationToken ct) => {{call}};
            }
            """, contracts.Reference());

        var found = output.Errors.Where(e => e.Id == "LEVEE240").ToList();
        if (refused is null)
        {
            Assert.Empty(found);
            return;
        }
        Assert.StartsWith(refused, Message(Assert.Single(found)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_type_parameter_the_build_cant_follow_is_refused()
    {
        var output = await Compile("Application", """
            namespace App.Application;
            internal static class Reads
            {
                public static Task<bool> Read<TFlag>(IPlans plans, CancellationToken ct) => plans.IsOnAsync<TFlag>(ct);
            }
            """);

        Assert.Contains("a type parameter, which the build can't follow", Message(Assert.Single(output.Errors, e => e.Id == "LEVEE240")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Contracts", "[Flag(\"exports.csv\")] public sealed class CsvExports;", "CsvExports is a [Flag], but it isn't a public sealed record")]
    [InlineData("Contracts", "[Flag(\"exports.csv\")] internal sealed record CsvExports;", "CsvExports is a [Flag], but it isn't a public sealed record")]
    [InlineData("Application", "[Plan(\"free\", Default = true)] public sealed record Free;", "Free is a [Plan], but it's declared in Application")]
    public async Task A_declaration_is_a_public_sealed_record_in_Contracts(string role, string declaration, string refused)
    {
        var output = await Compile(role, $$"""
            namespace App;
            {{declaration}}
            [Operation("app.ping", "member", Unscoped = true)] public sealed record Ping : IOperation<int>;
            """);

        Assert.StartsWith(refused, Message(Assert.Single(output.Errors, e => e.Id == "LEVEE240")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_abstract_operation_the_catalog_never_lists_doesnt_count_as_one()
    {
        var output = await Compile("Contracts", """
            namespace App;
            [Plan("free", Default = true)] public sealed record Free;
            public abstract record Ping : IOperation<int>;
            """);

        Assert.StartsWith("Free is a [Plan] in a project that declares no operation", Message(Assert.Single(output.Errors, e => e.Id == "LEVEE240")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_declaration_in_a_project_with_no_operation_is_refused()
    {
        var output = await Compile("Contracts", """
            namespace App;
            [Plan("free", Default = true)] public sealed record Free;
            """);

        Assert.StartsWith("Free is a [Plan] in a project that declares no operation", Message(Assert.Single(output.Errors, e => e.Id == "LEVEE240")), StringComparison.Ordinal);
    }
}
