using System.Globalization;
using System.Reflection;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE293: a partition is ended by its own write, held by the build and again where the catalog is made.</summary>
public sealed class EndRuleTests
{
    [Theory]
    [InlineData("""[Operation("accounts.close", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)] public sealed record Op(string Account) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Account; }""", null)]
    [InlineData("""[Operation("accounts.close", "person", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, EndsPartition = true)] public sealed record Op(string Account) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Account; }""", null)]
    [InlineData("""[Operation("accounts.close", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, CallerScoped = true, EndsPartition = true)] public sealed record Op : IOperation<Unit>;""", null)]
    [InlineData("""[Operation("accounts.close", "person", EndsPartition = true)] public sealed record Op(string Account) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Account; }""",
        "doesn't declare a write")]
    [InlineData("""[Operation("accounts.close", "person", Effects = Effects.External, Idempotency = Idempotency.Idempotent, EndsPartition = true)] public sealed record Op(string Account) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Account; }""",
        "doesn't declare a write")]
    [InlineData("""[Operation("accounts.close", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true, EndsPartition = true)] public sealed record Op : IOperation<Unit>;""",
        "runs in no partition its input or its caller names")]
    [InlineData("""[Operation("accounts.close", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Unscoped = true, EndsPartition = true)] public sealed record Op : IOperation<Unit>;""",
        "runs in no partition its input or its caller names")]
    [InlineData("""[Operation("organizations.close", "person", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)] public sealed record Op(string Org) : IOperation<Unit>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        "runs in no partition its input or its caller names")]
    [InlineData("""[Operation("accounts.open", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found, EndsPartition = true)] public sealed record Op(string Account) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Account; }""",
        "joins its caller too")]
    [InlineData("""[Operation("accounts.watch", "person", EndsPartition = true)] public sealed record Op(string Account) : ISubscription<int>, IScopedOperation { string IScopedOperation.ScopeKey => Account; }""",
        "streams")]
    public async Task A_partition_is_ended_by_its_own_write(string operation, string? why)
    {
        var name = $"End{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (why is null)
        {
            Assert.Empty(output.Errors);
        }
        else
        {
            var error = Assert.Single(output.Errors, e => e.Id == "LEVEE293");
            Assert.StartsWith($"{operation.Split("[Operation(\"")[1].Split('"')[0]} ends its partition (EndsPartition = true) and {why}",
                error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // A rule of another's refusing the same shape (a read declaring a vendor's effect, a scope twice) is that rule's alone here.
        if (output.Errors.Any(e => e.Id != "LEVEE293"))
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
            Assert.True(Assert.Single(((OperationCatalog)catalog.GetProperty("Catalog")!.GetValue(null)!).All).EndsPartition);
        }
        else
        {
            var refused = Assert.IsType<InvalidOperationException>(Assert.IsType<TypeInitializationException>(Assert.IsType<TargetInvocationException>(made).InnerException).InnerException);
            Assert.Contains($"(EndsPartition = true) and {why}", refused.Message, StringComparison.Ordinal);
            Assert.EndsWith("(LEVEE293).", refused.Message, StringComparison.Ordinal);
        }
    }
}
