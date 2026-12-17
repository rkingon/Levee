using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A module of Levee's own contributing operations: its contracts in a contracts package of Levee's own (the mark that makes
/// each the module's internal to Levee), its handlers in its package as it declares them. A root composing the module catalogs
/// them as the module's; one referencing the contracts alone catalogs none; a name an app takes from Levee's, or two
/// declarations sharing a name or an MCP tool's, fail the build naming each.
/// </summary>
public sealed class ModuleOperationTests
{
    private const string Ops = """
        [LeveeModuleOperation("tally")]
        [Operation("levee.tally.count_in", "levee.tally.read")]
        public sealed record CountTallyIn(string Tenant) : IOperation<long>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }

        [LeveeModuleOperation("tally")]
        [Operation("levee.tally.forget", "levee.tally.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
        public sealed record ForgetTally(System.Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
        """;

    private static async Task<Probe.Output> Compile(string role, string assembly, string code, params MetadataReference[] more) =>
        await Probe.CompileAsync(role, "using Levee;\n" + code, assembly, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static async Task<MetadataReference> ContractsAsync(string ops = Ops, string assembly = "Levee.Fixtures.Tally.Contracts")
    {
        var contracts = await Compile("Contracts", assembly, "namespace Levee.Fixtures.Tally;\n" + ops);
        Assert.Empty(contracts.Errors);
        return contracts.Reference();
    }

    /// <summary>The module's package, built as Levee's are (no analyzer), handling what <paramref name="handles"/> names.</summary>
    private static async Task<MetadataReference> PackageAsync(MetadataReference contracts, string handles = "CountTallyIn, ForgetTally")
    {
        var named = handles.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        var package = await Compile("", "Levee.Fixtures.Tally", $$"""
            [assembly: LeveeModule(typeof(Levee.Fixtures.Tally.TallyModule), "tally", 0)]
            {{string.Concat(named.Select(h => $"[assembly: LeveeHandles(typeof(Levee.Fixtures.Tally.{h}))]\n"))}}
            namespace Levee.Fixtures.Tally;
            public sealed class TallyModule : LeveeModule { }
            """, contracts);
        Assert.All(package.Errors, e => Assert.Equal("LEVEE001", e.Id));
        return package.Reference();
    }

    private const string Root = "namespace Acme.Composition;\ninternal static class Nothing { }";

    [Fact]
    public async Task A_root_composing_the_module_catalogs_its_operations_as_the_modules()
    {
        var contracts = await ContractsAsync();
        var composition = await Compile("Composition", "Acme.Composition", Root, contracts, await PackageAsync(contracts));

        Assert.Empty(composition.Errors);
        var generated = composition.Generated("Levee.Composition.g.cs");
        Assert.Contains("(\"levee.tally.count_in\", \"\", \"levee.tally.read\", (global::Levee.Effects)1, (global::Levee.Idempotency)0, false, false).OfModule(\"tally\")",
            generated, StringComparison.Ordinal);
        Assert.Contains(".OfModule(\"tally\").DestructiveCall()", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_with_nothing_of_the_apps_but_the_module_is_a_root_serving_its_operations()
    {
        var contracts = await ContractsAsync();
        var host = await Compile("Host", "Acme.Host", "namespace Acme.Host;\ninternal static class Program { }", contracts, await PackageAsync(contracts));

        Assert.Empty(host.Errors);
        Assert.Contains("OfModule(\"tally\")", host.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_root_referencing_the_contracts_alone_serves_none_of_them()
    {
        var host = await Compile("Host", "Acme.Host", "namespace Acme.Host;\ninternal static class Program { }", await ContractsAsync());

        Assert.Empty(host.Errors);
        Assert.DoesNotContain("levee.tally", host.Generated("Levee.Serves.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_composed_module_that_doesnt_handle_an_operation_of_its_own_fails_the_build()
    {
        var contracts = await ContractsAsync();
        var composition = await Compile("Composition", "Acme.Composition", Root, contracts, await PackageAsync(contracts, handles: "CountTallyIn"));

        Assert.Contains("LEVEE101", composition.Ids);
    }

    [Fact]
    public async Task The_apps_handler_for_a_modules_operation_fails_the_build()
    {
        var contracts = await ContractsAsync();
        var composition = await Compile("Composition", "Acme.Composition", """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee.Fixtures.Tally;
            namespace Acme.Composition;
            internal sealed class Mine : IOperationHandler<CountTallyIn, long>
            {
                public Task<Result<long>> HandleAsync(CountTallyIn operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<long>>(0L);
            }
            """, contracts, await PackageAsync(contracts));

        Assert.Contains("LEVEE102", composition.Ids);
    }

    [Fact]
    public async Task An_app_cant_mark_its_own_operation_a_modules()
    {
        var contracts = await Compile("Contracts", "Acme.Contracts", "namespace Acme.Contracts;\n" + Ops);

        Assert.Contains("CS0122", contracts.Ids);
    }

    [Theory]
    [InlineData("levee.notes.create", "member")]
    [InlineData("levee_notes.create", "member")]
    [InlineData("notes.create", "levee.notes.write")]
    public async Task An_apps_operation_named_or_granted_as_Levees_own_fails_the_build(string name, string access)
    {
        var contracts = await Compile("Contracts", "Acme.Contracts", $$"""
            namespace Acme.Contracts;
            [Operation("{{name}}", "{{access}}", Platform = true)]
            public sealed record CreateNote(string Text) : IOperation<Unit>;
            """);

        Assert.Contains("LEVEE261", contracts.Ids);
    }

    [Theory]
    [InlineData("tally.count_in", "levee.tally.read")]
    [InlineData("levee.tally.count_in", "tally.read")]
    [InlineData("levee.tally.a_name_so_long_that_its_mcp_tool_would_run_past_sixty_four_characters", "levee.tally.read")]
    public async Task A_modules_operation_is_named_and_granted_as_Levees_own(string name, string access)
    {
        var contracts = await Compile("Contracts", "Levee.Fixtures.Tally.Contracts", $$"""
            namespace Levee.Fixtures.Tally;
            [LeveeModuleOperation("tally")]
            [Operation("{{name}}", "{{access}}", Platform = true)]
            public sealed record CountAll : IOperation<long>;
            """);

        Assert.Contains("LEVEE261", contracts.Ids);
    }

    [Theory]
    [InlineData("Effects = Effects.Read")]
    [InlineData("Effects = Effects.Write, Idempotency = Idempotency.None")]
    public async Task A_destructive_operation_is_a_write_run_again_harmlessly(string declared)
    {
        var contracts = await Compile("Contracts", "Acme.Contracts", $$"""
            namespace Acme.Contracts;
            [Operation("notes.purge", "admin", Platform = true, {{declared}}, Destructive = true)]
            public sealed record PurgeNotes : IOperation<Unit>;
            """);

        Assert.Contains("LEVEE260", contracts.Ids);
    }

    [Fact]
    public async Task Two_declarations_sharing_an_MCP_tool_name_fail_the_build_naming_each()
    {
        var first = await ContractsAsync();
        var second = await Compile("Contracts", "Acme.Contracts", """
            namespace Acme.Contracts;
            [Operation("tally_audit.count", "member", Platform = true)]
            public sealed record CountAudit : IOperation<long>;
            [Operation("tally.audit_count", "member", Platform = true)]
            public sealed record AuditCount : IOperation<long>;
            """);
        var composition = await Compile("Composition", "Acme.Composition", Root, first, second.Reference());

        var clash = Assert.Single(composition.Errors, e => e.Id == "LEVEE103").GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("MCP tool tally_audit_count", clash, StringComparison.Ordinal);
        Assert.Contains("Acme.Contracts.CountAudit in Acme.Contracts", clash, StringComparison.Ordinal);
        Assert.Contains("Acme.Contracts.AuditCount in Acme.Contracts", clash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_modules_declaring_one_name_fail_the_build_naming_each_and_its_module()
    {
        var tally = await ContractsAsync();
        var other = await ContractsAsync("""
            [LeveeModuleOperation("tally")]
            [Operation("levee.tally.count_in", "levee.tally.read", Platform = true)]
            public sealed record CountEverywhere : IOperation<long>;
            """, "Levee.Tests");
        var composition = await Compile("Composition", "Acme.Composition", Root, tally, other, await PackageAsync(tally));

        var clash = composition.Errors.First(e => e.Id == "LEVEE103").GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("Levee.Fixtures.Tally.CountTallyIn in Levee.Fixtures.Tally.Contracts (Levee's module tally)", clash, StringComparison.Ordinal);
        Assert.Contains("Levee.Fixtures.Tally.CountEverywhere in Levee.Tests (Levee's module tally)", clash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pipeline_test_composing_the_module_owes_no_test_of_its_operations()
    {
        var contracts = await ContractsAsync();
        var test = await Compile("PipelineTest", "Acme.PipelineTests", "namespace Acme.PipelineTests;\ninternal static class Nothing { }", contracts,
            await PackageAsync(contracts));

        Assert.DoesNotContain("LEVEE127", test.Ids);
        Assert.Contains("OfModule(\"tally\")", test.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }
}
