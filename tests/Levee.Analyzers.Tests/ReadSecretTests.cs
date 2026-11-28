using System.Globalization;
using System.Reflection;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE116: a [Secret] is shown once, so no read answers one; held by the build and again where the catalog is made.</summary>
public sealed class ReadSecretTests
{
    private const string Types = """
        public sealed record Key(string Name, [property: Secret] string Value);
        public sealed record Holder(string Name, Key Key);
        public sealed record Customer(string Name, [property: Personal] string Phone);
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Issued), "issued")] public abstract record Outcome;
        public sealed record Issued([property: Secret] string Token) : Outcome;
        """;

    [Theory]
    [InlineData("""[Operation("keys.get", "member", Platform = true)] public sealed record Op : IOperation<Key>;""", "Value")]
    [InlineData("""[Operation("keys.get", "member", Platform = true)] public sealed record Op : IOperation<Holder>;""", "Key.Value")]
    [InlineData("""[Operation("keys.list", "member", Platform = true)] public sealed record Op : IOperation<System.Collections.Generic.IReadOnlyList<Key>>;""", "Value")]
    [InlineData("""[Operation("keys.outcome", "member", Platform = true)] public sealed record Op : IOperation<Outcome>;""", "Token")]
    [InlineData("""[Operation("keys.watch", "member", Platform = true)] public sealed record Op : ISubscription<Key>;""", "Value")]
    [InlineData("""[Operation("keys.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)] public sealed record Op : IOperation<Key>;""", null)]
    [InlineData("""[Operation("customers.get", "member", Platform = true)] public sealed record Op : IOperation<Customer>;""", null)]
    public async Task A_read_answers_no_secret(string operation, string? secret)
    {
        var name = $"Reads{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{Types}\n{operation}", name, GeneratorTests.Levee);

        if (secret is null)
        {
            Assert.Empty(output.Errors);
        }
        else
        {
            var error = Assert.Single(output.Errors);
            Assert.Equal("LEVEE116", error.Id);
            Assert.Contains($"'s {secret} is a [Secret]", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // The catalog made from an assembly the build didn't judge refuses it too.
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var catalog = Assembly.Load(image.ToArray()).GetType($"{name}.LeveeCatalog", throwOnError: true)!;
        var made = Record.Exception(() => catalog.GetProperty("Catalog")!.GetValue(null));
        if (secret is null)
        {
            Assert.Null(made);
        }
        else
        {
            var refused = Assert.IsType<InvalidOperationException>(Assert.IsType<TypeInitializationException>(Assert.IsType<TargetInvocationException>(made).InnerException).InnerException);
            Assert.Contains($"'s {secret} is a [Secret]", refused.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
