using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE215: an input naming its holder is the platform's own operation's; and Holders = Any reaches the descriptor.</summary>
public sealed class HolderRuleTests
{
    [Theory]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)] public sealed record Op(string Tenant, string? Agent) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }""",
        false)]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Tenant, string? Agent) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }""",
        true)]
    [InlineData("""[Operation("connections.list", "member")] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }""",
        false)]
    public async Task An_input_names_its_holder_only_on_the_platforms_own_operation(string operation, bool refused)
    {
        var name = $"Held{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (!refused)
        {
            Assert.Empty(output.Errors);
            return;
        }
        var error = Assert.Single(output.Errors);
        Assert.Equal("LEVEE215", error.Id);
        Assert.StartsWith("connections.rotate takes its holder from its input (Op is an IHeldOperation) and a client can call it", error.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Holders = Holders.Any", true)]
    [InlineData("Holders = Holders.Own", false)]
    [InlineData("Platform = false", false)]
    public async Task Reaching_every_holder_is_the_descriptors_as_the_contract_declares(string declared, bool every)
    {
        var output = await Probe.CompileAsync("Composition", $$"""
            using Levee;
            [Operation("connections.list", "admin", {{declared}})] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
            internal sealed class OpHandler : IOperationHandler<Op, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(Op operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Equal(every, output.Generated("Levee.Composition.g.cs").Contains(".ReachingEveryHolder()", StringComparison.Ordinal));
    }
}
