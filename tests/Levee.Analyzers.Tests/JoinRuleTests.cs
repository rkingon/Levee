using System.Globalization;
using System.Reflection;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE129: a person joins the partition of a write, held by the build and again where the catalog is made.</summary>
public sealed class JoinRuleTests
{
    [Theory]
    [InlineData("""[Operation("workspaces.create", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)] public sealed record Op(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }""", null)]
    [InlineData("""[Operation("invitations.accept", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)] public sealed record Op(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }""", null)]
    [InlineData("""[Operation("organizations.accept", "person", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)] public sealed record Op(string Org) : IOperation<Unit>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""", null)]
    [InlineData("""[Operation("organizations.create", "person", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)] public sealed record Op(string Org) : IOperation<Unit>, IParentScopedOperation { string IParentScopedOperation.ParentKey => Org; }""",
        "founds a parent")]
    [InlineData("""[Operation("workspaces.create", "person", Joins = Join.Found)] public sealed record Op(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }""",
        "only reads")]
    [InlineData("""[Operation("workspaces.create", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found, Unscoped = true)] public sealed record Op(string Workspace) : IOperation<Unit>;""",
        "runs in no partition its input names")]
    [InlineData("""[Operation("workspaces.create", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited, CallerScoped = true)] public sealed record Op : IOperation<Unit>;""",
        "runs in no partition its input names")]
    [InlineData("""[Operation("workspaces.watch", "person", Joins = Join.Found)] public sealed record Op(string Workspace) : ISubscription<int>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }""",
        "streams")]
    public async Task A_partition_is_joined_in_its_own_write(string operation, string? why)
    {
        var name = $"Join{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        var joins = operation.Contains("Join.Found", StringComparison.Ordinal) ? "Found" : "Invited";
        if (why is null)
        {
            Assert.Empty(output.Errors);
        }
        else
        {
            var error = Assert.Single(output.Errors, e => e.Id == "LEVEE129");
            Assert.StartsWith($"{operation.Split("[Operation(\"")[1].Split('"')[0]} joins its caller to a partition (Joins = Join.{joins}) and {why}",
                error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // A subscription's descriptor carries no join, and a scope declared twice is LEVEE106's: the catalog's refusal is the build's alone there.
        if (operation.Contains("ISubscription", StringComparison.Ordinal) || output.Errors.Any(e => e.Id != "LEVEE129"))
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
            Assert.Equal(joins == "Found" ? Join.Found : Join.Invited, descriptor.Joins);
        }
        else if (operation.Contains("Unscoped", StringComparison.Ordinal) || operation.Contains("CallerScoped", StringComparison.Ordinal))
        {
            // Its generated descriptor joins nothing, since nothing it declares could: the build's refusal stands alone.
            Assert.Null(made);
        }
        else
        {
            var refused = Assert.IsType<InvalidOperationException>(Assert.IsType<TypeInitializationException>(Assert.IsType<TargetInvocationException>(made).InnerException).InnerException);
            Assert.Contains($"(Joins = Join.{joins}) and {why}", refused.Message, StringComparison.Ordinal);
        }
    }
}
