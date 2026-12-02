using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>What the first consumer trial found, held to.</summary>
public sealed class ConsumerTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Di = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);
    private static readonly MetadataReference Configuration = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Configuration.IConfiguration).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Levee;\n" + source,
            assembly, [Levee, Di, Configuration, .. more]);

    [Fact]
    public async Task A_result_may_be_nullable()
    {
        var output = await Compile("Test", """
            namespace App;
            public sealed record View(string Text);
            [Operation("views.find", "member", Platform = true)] public sealed record Find : IOperation<View?>;
            [Operation("views.all", "member", Platform = true)] public sealed record All : IOperation<IReadOnlyList<View>?>;
            internal sealed class FindHandler : IOperationHandler<Find, View?>
            {
                public Task<Result<View?>> HandleAsync(Find operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<View?>.Success(null));
            }
            internal sealed class AllHandler : IOperationHandler<All, IReadOnlyList<View>?>
            {
                public Task<Result<IReadOnlyList<View>?>> HandleAsync(All operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<IReadOnlyList<View>?>.Success(null));
            }
            """, "App.Tests");

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_host_that_only_calls_the_api_composes_nothing()
    {
        var contracts = await Compile("Contracts", """
            namespace App;
            [Operation("notes.list", "member", Platform = true)] public sealed record ListNotes : IOperation<int>;
            """, "App.Contracts");
        var host = await Compile("Host", "public static class Program;", "App.Web", contracts.Reference());

        Assert.Empty(host.Errors);
        Assert.DoesNotContain(host.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.Composition.g.cs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""[Operation("activity.watch", "member", Platform = true)]""", false)]
    [InlineData("""[Operation("activity.watch", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]""", true)]
    public async Task A_subscription_only_reads(string attribute, bool refused)
    {
        var output = await Compile("Test", $$"""
            namespace App;
            public sealed record Signal(string Kind);
            {{attribute}} public sealed record Watch : ISubscription<Signal>;
            internal sealed class WatchHandler : ISubscriptionHandler<Watch, Signal>
            {
                public async IAsyncEnumerable<Signal> SubscribeAsync(Watch subscription, SubscriptionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
                {
                    await Task.Yield();
                    yield return new Signal("turn");
                }
            }
            """, "App.Tests");

        Assert.Equal(refused, output.Ids.Contains("LEVEE104"));
        if (!refused)
        {
            Assert.Empty(output.Errors);
            Assert.Contains("CreateSubscription<global::App.Watch, global::App.Signal>", output.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("public sealed class Live { }", true)]
    [InlineData("public static class Wiring { public static int Count => 1; }", true)]
    [InlineData("public static class Wiring { public static void Run() { } }", true)]
    [InlineData("public static class Wiring { public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddApp(this Microsoft.Extensions.DependencyInjection.IServiceCollection s) => s; }", false)]
    [InlineData("internal sealed class Live { }", false)]
    public async Task Composition_exposes_only_registration(string declaration, bool refused)
    {
        var output = await Compile("Composition", declaration, "App.Composition");

        Assert.Equal(refused, output.Ids.Contains("LEVEE014"));
    }

    [Theory]
    [InlineData("Adapter", "public sealed class Own : IUnitOfWorkFactory;")]
    [InlineData("Host", "public static class Bridge { public static Task Commit(IUnitOfWork unit) => unit.CommitAsync(CancellationToken.None); }")]
    [InlineData("Test", "public static class Bridge { public static Task<IUnitOfWork> Open(IUnitOfWorkFactory factory) => factory.BeginAsync(new WorkScope(null, false), CancellationToken.None); }")]
    public async Task The_unit_of_work_is_Levees_alone(string role, string declaration)
    {
        var output = await Compile(role, declaration, "App");

        Assert.Contains("CS0122", output.Ids);
    }

    [Fact]
    public async Task Hosting_is_compositions()
    {
        var hosting = await Probe.CompileAsync(new Probe.Settings(""), "namespace Microsoft.Extensions.Hosting { public interface IHostApplicationLifetime; }",
            "Microsoft.Extensions.Hosting.Abstractions");
        var output = await Compile("Application", "public static class Loop;", "App", hosting.Reference());

        var hit = Assert.Single(output.Errors, e => e.Id == "LEVEE008");
        Assert.Contains("hosting is composition's", hit.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
