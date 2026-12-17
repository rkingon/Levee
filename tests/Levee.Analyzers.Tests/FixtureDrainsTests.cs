using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE211: a test's database that installs the app's modules, where a drain's module is referenced, says which drains it grants.</summary>
public sealed class FixtureDrainsTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);

    /// <summary>Levee.Testing's options and Levee.Events, by the names Levee's ship.</summary>
    private static readonly Lazy<Task<(MetadataReference Testing, MetadataReference Events)>> Packages = new(async () =>
    {
        var testing = (await Probe.CompileAsync("", """
            namespace Levee.Testing
            {
                public sealed record LeveePostgresOptions
                {
                    public System.Collections.Generic.IReadOnlyList<Levee.LeveeModule> Modules { get; init; } = [];
                    public Levee.LeveeOwnerPlan? Plan { get; init; }
                    public string? DrainRole { get; init; }
                    public bool Jobs { get; init; }
                }
            }
            """, "Levee.Testing", Levee)).Reference();
        var events = (await Probe.CompileAsync("", "namespace Levee.Events { public sealed class EventsOptions { } }", "Levee.Events", Levee)).Reference();
        return (testing, events);
    });

    private static async Task<IReadOnlyList<string>> FixtureAsync(string options, bool events = true)
    {
        var (testing, drains) = await Packages.Value;
        var output = await Probe.CompileAsync("Test", $$"""
            using System.Collections.Generic;
            using Levee;
            using Levee.Testing;

            public static class Fixture
            {
                public static IReadOnlyList<LeveeModule> Modules { get; } = [];

                public static LeveePostgresOptions Options() => {{options}};
            }
            """, "App.Tests", events ? [Levee, testing, drains] : [Levee, testing]);
        return [.. output.Errors.Where(d => d.Id == "LEVEE211").Select(d => d.GetMessage(CultureInfo.InvariantCulture))];
    }

    [Theory]
    [InlineData("new LeveePostgresOptions { Modules = Modules }")]
    [InlineData("new LeveePostgresOptions { Modules = Modules, Jobs = true }")]
    [InlineData("new() { Jobs = true, Modules = Modules }")]
    public async Task A_database_installing_the_modules_that_says_no_drains_is_told_the_settings_that_do(string options)
    {
        var message = Assert.Single(await FixtureAsync(options));

        Assert.Contains("Before 0.18 it made a drain role from the modules alone", message, StringComparison.Ordinal);
        Assert.Contains("Fix: Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("new LeveePostgresOptions { Modules = Modules, Plan = null }", true)]
    [InlineData("new LeveePostgresOptions { Modules = Modules, DrainRole = \"drain\" }", true)]
    [InlineData("new LeveePostgresOptions { Modules = Modules, DrainRole = null }", true)]
    [InlineData("new LeveePostgresOptions { Jobs = true }", true)]
    [InlineData("new LeveePostgresOptions { Modules = Modules }", false)]
    public async Task A_database_that_says_its_drains_or_installs_no_modules_or_reaches_no_drains_module_builds(string options, bool events) =>
        Assert.Empty(await FixtureAsync(options, events));
}
