using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A name a record retired stays retired: a member under it again, whatever its case or however it's named on the wire,
/// would read what was written with the old one (a job queued, an answer kept) as itself.
/// </summary>
public sealed class RetiredTests
{
    private const string Line = "public sealed record Line(int Sku);";

    [Theory]
    [InlineData("[Retired(\"score\")] public sealed record Player(string Score);", "Player A", "writes Score under score, a name it retired")]
    [InlineData("[Retired(\"Score\")] public sealed record Player(string Score);", "Player A", "writes Score under score, a name it retired")]
    [InlineData("[Retired(\"rank\")][Retired(\"score\")] public sealed record Player([property: System.Text.Json.Serialization.JsonPropertyName(\"score\")] string Points);",
        "Player A", "writes Points under score, a name it retired")]
    [InlineData("[Retired(\"score\")] public sealed record Player(string Score);", "System.Collections.Generic.List<Player> A", "writes Score under score")]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay; [Retired(\"last4\")] public sealed record Card(string Last4) : Pay;",
        "Pay A", "writes Last4 under last4, a name it retired")]
    [InlineData("[Retired(\"cash\")][System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay; public sealed record Card(string Last4) : Pay;",
        "Pay A", "retires a name, but a choice has no members to retire")]
    public async Task A_member_under_a_name_its_record_retired_is_refused(string types, string members, string problem)
    {
        var refused = Assert.Single((await Compile(types, members)).Errors, e => e.Id == "LEVEE104").GetMessage(CultureInfo.InvariantCulture);

        Assert.Contains(problem, refused, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[Retired("score")][Operation("audit.check", "member", Platform = true)] public sealed record Check(int Score) : IOperation<int>;""")]
    [InlineData("""
        [Retired("score")] public sealed record Player(string Score = "");
        [Operation("audit.check", "member", Platform = true)] public sealed record Check(int Id) : IOperation<Player>;
        """)]
    public async Task An_input_and_a_result_are_each_held_to_the_names_they_retired(string contracts)
    {
        var output = await Probe.CompileAsync("Contracts", "using Levee;\n" + contracts, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE104").GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("writes Score under score, a name it retired ([Retired(\"score\")])", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: give Score a name of its own; a retired name stays retired", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Retired(\"score\")] public sealed record Player(string Name, string Grade = \"\");", "Player A")]
    [InlineData("[Retired(\"score\")][Retired(\"rank\")] public sealed record Player(string Name);", "System.Collections.Generic.List<Player> A, " + "Line B")]
    public async Task A_record_that_retired_a_name_and_takes_fresh_ones_is_in_the_language(string types, string members) =>
        Assert.DoesNotContain("LEVEE104", (await Compile(types + Line, members)).Ids);

    [Fact]
    public async Task What_a_job_keeps_is_held_to_its_retired_names()
    {
        var output = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            [Retired("step")] public sealed record Input(string Tenant, int Step);
            public sealed class Run : IProcess<Input>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE115" && e.GetMessage(CultureInfo.InvariantCulture).Contains("writes Step under step, a name it retired", StringComparison.Ordinal));
    }

    private static Task<Probe.Output> Compile(string types, string members) =>
        Probe.CompileAsync("Contracts", $$"""
            using Levee;
            {{types}}
            [Operation("audit.check", "member", Platform = true)] public sealed record Check({{members}}) : IOperation<int>;
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
}
