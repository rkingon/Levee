using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A test over an app with a Composition project adds its own operations to the app's catalog: a handler of its own for the
/// app's operation is refused (LEVEE102), and an operation of its own that LEVEE104 refuses is refused for that alone.
/// </summary>
public sealed class TestPartTests
{
    private static readonly MetadataReference Levee = GeneratorTests.Levee;

    private const string Contracts = """
        using Levee;
        namespace App.Notes;
        [Operation("notes.list", "member", Summary = "Lists.", Platform = true)]
        public sealed record ListNotes : IOperation<int>;
        """;

    private const string Handler = """
        internal sealed class ListNotesHandler : global::Levee.IOperationHandler<global::App.Notes.ListNotes, int>
        {
            public global::System.Threading.Tasks.Task<global::Levee.Result<int>> HandleAsync(global::App.Notes.ListNotes operation,
                global::Levee.OperationContext context, global::System.Threading.CancellationToken ct) =>
                global::System.Threading.Tasks.Task.FromResult(global::Levee.Result<int>.Success(1));
        }
        """;

    private static async Task<MetadataReference[]> ComposedAsync()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Notes.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler, "App.Application", Levee, GeneratorTests.Di, contracts.Reference());
        var composition = await Probe.CompileAsync("Composition", "public static class Wiring;", "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration,
            contracts.Reference(), application.Reference());
        return [Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference(), application.Reference(), composition.Reference()];
    }

    // Held to no declared outcome (LEVEE127): what this proves is the test's part of the catalog.
    private static readonly Probe.Settings Secondary = new("PipelineTest", new Dictionary<string, string> { ["LeveeSecondaryTests"] = "true" });

    [Fact]
    public async Task A_tests_operation_answering_one_of_Levees_records_is_refused_by_LEVEE104_alone()
    {
        var output = await Probe.CompileAsync(Secondary, """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            namespace App.Tests;
            [Operation("probes.usage", "member", Summary = "Reads.", Platform = true)]
            public sealed record ReadUsage : IOperation<IReadOnlyList<UsageRecord>>;
            internal sealed class ReadUsageHandler(IUsageRecords usage) : IOperationHandler<ReadUsage, IReadOnlyList<UsageRecord>>
            {
                public async Task<Result<IReadOnlyList<UsageRecord>>> HandleAsync(ReadUsage operation, OperationContext context, CancellationToken ct) =>
                    Result<IReadOnlyList<UsageRecord>>.Success(await usage.ListAsync(default, default, ct));
            }
            """, "App.Tests", await ComposedAsync());

        Assert.Equal(["LEVEE104"], output.Errors.Select(e => e.Id).Distinct());
    }

    [Fact]
    public async Task A_tests_own_operation_with_its_handler_builds()
    {
        var output = await Probe.CompileAsync(Secondary, """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            namespace App.Tests;
            [Operation("probes.count", "member", Summary = "Counts.", Platform = true)]
            public sealed record CountProbes : IOperation<int>;
            internal sealed class CountProbesHandler : IOperationHandler<CountProbes, int>
            {
                public Task<Result<int>> HandleAsync(CountProbes operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<int>.Success(1));
            }
            """, "App.Tests", await ComposedAsync());

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_tests_handler_for_the_apps_own_operation_is_refused()
    {
        var output = await Probe.CompileAsync(Secondary, Handler.Replace("ListNotesHandler", "AlsoListNotes", StringComparison.Ordinal), "App.Tests", await ComposedAsync());

        Assert.Contains("LEVEE102", output.Ids);
    }
}
