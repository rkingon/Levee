using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE145: a meter is declared, well formed and once, on an adapter-side class, and the class reporting it declares it where
/// the build can see its name; nothing reports usage where no class can declare a meter. Its generated registration declares
/// each to the composition, which a hand can't.
/// </summary>
public sealed class MeterTests
{
    private const string Usings = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;

        """;

    private static Task<Probe.Output> CompileAsync(string role, string source) =>
        Probe.CompileAsync(role, Usings + "namespace App.Adapters;\n" + source, "App.Adapters", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

    private static void Holds(Probe.Output output, string? saying)
    {
        if (saying is null)
        {
            Assert.Empty(output.Errors);
            return;
        }
        Assert.All(output.Errors, e => Assert.Equal("LEVEE145", e.Id));
        Assert.Contains(output.Errors, e => e.GetMessage(CultureInfo.InvariantCulture).Contains(saying, StringComparison.Ordinal));
    }

    private static string Reporting(string meters, string name) => $$"""
        {{meters}}
        internal sealed class CliAssistant(IUsage usage)
        {
            public async Task<Result<Unit>> RunAsync(bool big, string computed, CancellationToken ct) =>
                await usage.RecordAsync({{name}}, 12_400m, ct);
        }
        """;

    [Theory]
    // Its own meter, by name, and either side of a choice it declares both of.
    [InlineData("""[Meter("assistant.tokens.input", "{token}")]""", "\"assistant.tokens.input\"", null)]
    [InlineData("""[Meter("assistant.tokens.input", "{token}")][Meter("assistant.tokens.output", "{token}")]""",
        "big ? \"assistant.tokens.input\" : \"assistant.tokens.output\"", null)]
    // A name computed at run time is held there, to every meter the composition declares.
    [InlineData("""[Meter("assistant.tokens.input", "{token}")]""", "computed", null)]
    [InlineData("""[Meter("assistant.cost", "USD", Recorded = true)]""", "\"assistant.cost\"", null)]
    // A meter it doesn't declare, by name or in a choice, or no meter at all.
    [InlineData("""[Meter("assistant.tokens.input", "{token}")]""", "\"assistant.tokens.output\"", "CliAssistant reports the meter 'assistant.tokens.output', which CliAssistant doesn't declare")]
    [InlineData("""[Meter("assistant.tokens.input", "{token}")]""", "big ? \"assistant.tokens.input\" : \"assistant.cost\"", "reports the meter 'assistant.cost'")]
    [InlineData("", "computed ?? \"assistant.tokens.input\"", "reports the meter 'assistant.tokens.input'")]
    public async Task A_meter_reported_by_name_is_one_its_class_declares(string meters, string name, string? saying) =>
        Holds(await CompileAsync("Adapter", Reporting(meters, name)), saying);

    [Fact]
    public async Task A_helper_nested_in_the_adapter_reports_the_adapters_meters() =>
        Holds(await CompileAsync("Adapter", """
            [Meter("assistant.tokens.input", "{token}")]
            internal sealed class CliAssistant
            {
                internal sealed class Tally(IUsage usage)
                {
                    public Task<Result<Unit>> CountAsync(long tokens, CancellationToken ct) => usage.RecordAsync("assistant.tokens.input", tokens, ct);
                }
            }
            """), null);

    [Theory]
    [InlineData("""[Meter("Assistant.Tokens", "{token}")]""", "with a name that isn't lowercase words")]
    [InlineData("""[Meter("assistant..tokens", "{token}")]""", "with a name that isn't lowercase words")]
    [InlineData("""[Meter("assistant.tokens", "per token")]""", "in the unit 'per token'")]
    [InlineData("""[Meter("assistant.tokens", "")]""", "in the unit ''")]
    [InlineData("""[Meter("assistant.tokens", "{token}")][Meter("assistant.tokens", "{token}", Recorded = true)]""", "declares the meter 'assistant.tokens' twice")]
    public async Task A_meter_is_declared_well_formed_and_once(string meters, string saying) =>
        Holds(await CompileAsync("Adapter", $$"""
            {{meters}}
            internal sealed class CliAssistant;
            """), saying);

    [Theory]
    [InlineData("Infrastructure")]
    [InlineData("PipelineTest")]
    public async Task An_infrastructures_transport_and_a_tests_fake_declare_and_report_meters(string role) =>
        Holds(await CompileAsync(role, Reporting("""[Meter("assistant.tokens.input", "{token}")]""", "\"assistant.tokens.input\"")), null);

    [Fact]
    public async Task Application_neither_declares_a_meter_nor_reports_usage()
    {
        var output = await Probe.CompileAsync("Application", Usings + """
            namespace App;

            [Meter("assistant.tokens.input", "{token}")]
            internal sealed class Drafts(IUsage usage)
            {
                public Task<Result<Unit>> CountAsync(string computed, CancellationToken ct) => usage.RecordAsync(computed, 1, ct);
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.All(output.Errors, e => Assert.Equal("LEVEE145", e.Id));
        Assert.Contains(output.Errors, e => e.GetMessage(CultureInfo.InvariantCulture).Contains("Drafts declares the meter 'assistant.tokens.input' in a Application project", StringComparison.Ordinal));
        Assert.Contains(output.Errors, e => e.GetMessage(CultureInfo.InvariantCulture).Contains("Drafts reports usage in a Application project", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Application", "Drafts reports usage in a Application project")]
    [InlineData("Adapter", null)]
    public async Task A_delegate_made_of_RecordAsync_reports_usage_as_a_call_does(string role, string? saying)
    {
        var output = await Probe.CompileAsync(role, Usings + """
            namespace App;

            internal sealed class Drafts(IUsage usage)
            {
                public Func<string, decimal, CancellationToken, Task<Result<Unit>>> Report => usage.RecordAsync;
            }
            """, "App." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Holds(output, saying);
    }

    [Fact]
    public async Task Each_declared_meter_is_registered_by_its_projects_generated_registration_whatever_its_class_is()
    {
        var output = await CompileAsync("Adapter", """
            internal static class Outer
            {
                [Meter("assistant.cost", "USD", Recorded = true)]
                private sealed class Priced;
            }

            [Meter("assistant.tokens.input", "{token}")]
            file sealed class Local;
            """);

        Assert.Empty(output.Errors);
        var registration = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("global::Levee.LeveeMeters.Declare(services, \"assistant.cost\", \"USD\", true, \"App.Adapters.Outer.Priced\");", registration, StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeMeters.Declare(services, \"assistant.tokens.input\", \"{token}\", false, ", registration, StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeRegistration(", registration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_meter_declared_by_hand_is_the_catalog_by_hand()
    {
        var output = await Probe.CompileAsync("Composition", Usings + """
            using Microsoft.Extensions.DependencyInjection;
            namespace App;

            public static class Composed
            {
                public static void Add(IServiceCollection services) => LeveeMeters.Declare(services, "assistant.tokens.input", "{token}", false, "Mine");
            }
            """, "App.Composition", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE020" && e.GetMessage(CultureInfo.InvariantCulture).Contains("LeveeMeters.Declare", StringComparison.Ordinal));
    }
}
