using System.Globalization;
using System.Reflection;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE124: an operation at a parent's level reads, and writes only where its input names the parent (a member's write of its
/// own rows and memberships), never a vendor's, held by the build and again where the catalog is made.
/// </summary>
public sealed class ParentLevelRuleTests
{
    [Theory]
    [InlineData("""[Operation("routes.find", "webhook", Level = ScopeLevel.Parent)] public sealed record Op(string Key) : IOperation<string?>;""", null)]
    [InlineData("""[Operation("routes.claim", "webhook", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op : IOperation<int>;""",
        "writes")]
    [InlineData("""[Operation("routes.watch", "webhook", Level = ScopeLevel.Parent)] public sealed record Op : ISubscription<int>;""", "streams")]
    [InlineData("""[Operation("routes.find", "webhook", Level = ScopeLevel.Parent)] [Cached(Seconds = 60)] public sealed record Op : IOperation<int>;""", "is [Cached]")]
    [InlineData("""[Operation("routes.grant", "admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Org) : IOperation<Unit>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        null)]
    [InlineData("""[Operation("routes.mail", "admin", Level = ScopeLevel.Parent, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Org) : IOperation<Unit>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        "acts on a vendor")]
    public async Task A_parents_level_reads_or_writes_the_parent_its_input_names(string operation, string? why)
    {
        var name = $"Parent{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (why is null)
        {
            Assert.Empty(output.Errors);
        }
        else
        {
            var error = Assert.Single(output.Errors);
            Assert.Equal("LEVEE124", error.Id);
            Assert.StartsWith($"routes.{operation.Split("\"routes.")[1].Split('"')[0]} runs at a parent's level (Level = ScopeLevel.Parent) and {why}",
                error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // A subscription's descriptor carries no level, so its refusal is the build's alone.
        if (operation.Contains("ISubscription", StringComparison.Ordinal))
        {
            return;
        }
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var catalog = Assembly.Load(image.ToArray()).GetType($"{name}.LeveeCatalog", throwOnError: true)!;
        var made = Record.Exception(() => catalog.GetProperty("Catalog")!.GetValue(null));
        if (why is null)
        {
            Assert.Null(made);
            var descriptor = Assert.Single(((OperationCatalog)catalog.GetProperty("Catalog")!.GetValue(null)!).All);
            Assert.Equal(ScopeLevel.Parent, descriptor.Level);
        }
        else
        {
            var refused = Assert.IsType<InvalidOperationException>(Assert.IsType<TypeInitializationException>(Assert.IsType<TargetInvocationException>(made).InnerException).InnerException);
            Assert.Contains($"(Level = ScopeLevel.Parent) and {why}", refused.Message, StringComparison.Ordinal);
            Assert.Contains(output.Errors[0].GetMessage(CultureInfo.InvariantCulture).Split("Fix: ")[1].Split(" (dotnet levee explain")[0], refused.Message, StringComparison.Ordinal);
        }
    }
}
