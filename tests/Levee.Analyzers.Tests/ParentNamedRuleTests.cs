using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE131: an input that names its parent runs at the parent's level, or the parent it names is never what holds it.</summary>
public sealed class ParentNamedRuleTests
{
    [Theory]
    [InlineData("""[Operation("orgs.members", "member", Level = ScopeLevel.Parent)] public sealed record Op(string Org) : IOperation<int>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        null)]
    [InlineData("""[Operation("orgs.members", "member", Unscoped = true)] public sealed record Op(string Org) : IOperation<int>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        "in no one's scope")]
    [InlineData("""[Operation("orgs.members", "member")] public sealed record Op(string Org, string Project) : IOperation<int>, IScopedOperation, IParentScopedOperation { string IScopedOperation.ScopeKey => Project; string IParentScopedOperation.ParentKey => Org; }""",
        "in the partition its input names")]
    [InlineData("""[Operation("orgs.members", "member", Platform = true)] public sealed record Op(string Org) : IOperation<int>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        "across every scope")]
    public async Task An_input_that_names_its_parent_runs_at_its_level(string operation, string? where)
    {
        var name = $"Named{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (where is null)
        {
            Assert.Empty(output.Errors);
        }
        else
        {
            var error = Assert.Single(output.Errors);
            Assert.Equal("LEVEE131", error.Id);
            Assert.StartsWith($"Op names a parent (IParentScopedOperation) but runs {where}", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }
}
