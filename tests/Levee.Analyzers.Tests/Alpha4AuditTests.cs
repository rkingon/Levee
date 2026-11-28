using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>What the alpha.4 release audit found in the generator, held to.</summary>
public sealed class Alpha4AuditTests
{
    private const string Size = "public enum Size { Small, Large }";

    [Theory]
    [InlineData("public enum Size { Small = 1, Large = 1 }", "Size A", "names Small and Large the one value")]
    [InlineData("public enum Size { Small, Large, Big = Large }", "Size A", "names Large and Big the one value")]
    [InlineData("", "int B, System.Guid A = default", "defaults to System.Guid's zero (= default)")]
    [InlineData(Size, "Size A = (Size)5", "defaults to 5, which names no member of Size")]
    [InlineData("", "double A = double.NaN", "defaults to NaN, which the wire can't write")]
    [InlineData("", "float A = float.PositiveInfinity", "defaults to Infinity, which the wire can't write")]
    // Round two: what the wire writes as one name, and a default it can't write back.
    [InlineData("public enum Plan { Pro, PRO }", "Plan A", "writes Pro and PRO by one name, pro")]
    [InlineData("public enum Plan { [System.Text.Json.Serialization.JsonStringEnumMemberName(\"basic\")] Free, Basic }", "Plan A", "writes Free and Basic by one name, basic")]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"sku\")] int Code, int Sku);", "Line A", "writes Code and Sku under one name, sku")]
    [InlineData("", "int Ab, int AB", "writes Ab and AB under one name, ab")]
    [InlineData("", "string A = null!", "defaults to null, which the member doesn't take")]
    [InlineData("public sealed record Box<T>(T Item = default!) where T : class;", "Box<string> A", "defaults to null, which the member doesn't take")]
    [InlineData("", "string A = \"\\ud800\"", "defaults to text with half a surrogate pair")]
    [InlineData("", "char A = '\\udc00'", "defaults to half a surrogate pair")]
    public async Task What_the_catalog_cant_show_as_the_wire_writes_it_is_outside_the_language(string types, string members, string problem)
    {
        var output = await Compile(types, members);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE104").GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(problem, refused, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Size, "Size A = Size.Large, Size? B = null, Size? C = Size.Small")]
    [InlineData("", "int A = 0, int B = default, int? C = default, string? D = null, System.Guid? E = null, double F = 0.5")]
    [InlineData("[System.Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }", "Tags A = Tags.Red")]
    [InlineData("public enum Plan { [System.Text.Json.Serialization.JsonStringEnumMemberName(\"free-plan\")] Free, Basic }", "Plan A")]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"code\")] int Sku, int Size);", "Line A")]
    [InlineData("public sealed record Box<T>(T Item = default!);", "Box<string> A, string B = \"\\ud83d\\ude00\"")]
    public async Task A_default_the_wire_writes_and_an_enum_whose_values_are_its_own_are_in_it(string types, string members) =>
        Assert.DoesNotContain("LEVEE104", (await Compile(types, members)).Ids);

    [Fact]
    public async Task What_a_job_keeps_is_held_to_the_same()
    {
        var output = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public enum Plan { Free = 0, Basic = 0 }
            public sealed record Input(string Tenant, Plan Plan);
            public sealed class Run : IProcess<Input>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE115" && e.GetMessage(CultureInfo.InvariantCulture).Contains("names Free and Basic the one value", StringComparison.Ordinal));
    }

    private static Task<Probe.Output> Compile(string types, string members) =>
        Probe.CompileAsync("Contracts", $$"""
            using Levee;
            {{types}}
            [Operation("audit.check", "member", Platform = true)] public sealed record Check({{members}}) : IOperation<int>;
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
}
