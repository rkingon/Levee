using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// Tests split by what they need (LEVEE193, LEVEE194): a unit test reaches no database, container, Host or browser, wherever
/// the reference comes from; a pipeline test drives no browser; the one Test role is gone.
/// </summary>
public sealed class TestRoleTests
{
    private static readonly MetadataReference[] Levee = [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration];

    /// <summary>An assembly named as a package's is, holding one type: what the rule reads is its name.</summary>
    private static async Task<MetadataReference> PackageAsync(string name) =>
        (await Probe.CompileAsync(new Probe.Settings(""), $"namespace {name} {{ public sealed class Handle {{ }} }}", name)).Reference();

    private static Task<Probe.Output> TestAsync(string role, string source, params MetadataReference[] more) =>
        Probe.CompileAsync(new Probe.Settings(role, Exe: true), "using Levee;\n" + source + "\npublic static class Entry { public static void Main() { } }", "Acme.Tests",
            [.. Levee, .. more]);

    private static string Message(Probe.Output output, string id) =>
        Assert.Single(output.Errors, e => e.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("Levee.Testing")]
    [InlineData("Testcontainers.PostgreSql")]
    [InlineData("Npgsql")]
    [InlineData("Microsoft.EntityFrameworkCore.InMemory")]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite")]
    [InlineData("Microsoft.Data.Sqlite")]
    [InlineData("Microsoft.Data.SqlClient")]
    [InlineData("Dapper")]
    [InlineData("Microsoft.AspNetCore.Mvc.Testing")]
    public async Task A_unit_test_referencing_a_database_a_container_or_a_Host_fails_the_build(string package)
    {
        var output = await TestAsync("UnitTest", "public static class Tests { }", await PackageAsync(package));

        var message = Message(output, "LEVEE193");
        Assert.StartsWith($"A UnitTest project references {package} (directly or through a project it references): a unit test runs before every commit", message,
            StringComparison.Ordinal);
        Assert.Contains("Fix: move the test to the PipelineTest project", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_unit_test_driving_a_browser_is_told_the_browser_project()
    {
        var output = await TestAsync("UnitTest", "public static class Tests { }", await PackageAsync("Microsoft.Playwright"));

        Assert.Contains("Fix: move the test to the BrowserTest project", Message(output, "LEVEE193"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_unit_test_of_pure_code_and_a_library_of_its_own_builds()
    {
        var output = await TestAsync("UnitTest", "public static class Tests { }", await PackageAsync("NodaTime"), await PackageAsync("Microsoft.Data.Analysis"),
            await PackageAsync("Microsoft.AspNetCore.TestHost"));

        Assert.DoesNotContain("LEVEE193", output.Ids);
        Assert.DoesNotContain("LEVEE002", output.Ids);
    }

    [Fact]
    public async Task A_unit_test_of_a_modules_contracts_builds_and_of_its_package_fails()
    {
        // A contracts package of Levee's own, named under its module's, judged by its role as the app's Contracts are.
        var contracts = await Probe.CompileAsync("Contracts", "namespace Levee.ApiAccess.Contracts;\npublic sealed record KeyView(string Id);", "Levee.ApiAccess.Contracts", Levee);
        Assert.Empty(contracts.Errors);

        var held = await TestAsync("UnitTest", "public static class Tests { }", contracts.Reference());
        var refused = await TestAsync("UnitTest", "public static class Tests { }", contracts.Reference(), await PackageAsync("Levee.ApiAccess"));

        Assert.DoesNotContain("LEVEE193", held.Ids);
        Assert.StartsWith("A UnitTest project references Levee.ApiAccess (directly", Message(refused, "LEVEE193"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_TestSupport_whose_surface_carries_the_database_is_named_as_what_a_unit_test_reaches_it_through()
    {
        var npgsql = await PackageAsync("Npgsql");
        var support = await Probe.CompileAsync("TestSupport", "using Levee;\npublic static class Database { public static Npgsql.Handle Open() => new(); }",
            "Acme.Fixtures", [.. Levee, npgsql]);
        Assert.Empty(support.Errors);

        // As the SDK builds it: against the support's reference assembly, its package flowing on with it.
        var output = await TestAsync("UnitTest", "public static class Tests { public static object Use() => Database.Open(); }",
            GuestRecordTests.ReferenceAssembly(support), npgsql);

        Assert.StartsWith("A UnitTest project references Npgsql, through Acme.Fixtures (TestSupport):", Message(output, "LEVEE193"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_TestSupport_using_the_database_inside_is_still_refused_by_the_package_it_brings()
    {
        var npgsql = await PackageAsync("Npgsql");
        var support = await Probe.CompileAsync("TestSupport", "using Levee;\npublic static class Database { public static object Open() => new Npgsql.Handle(); }",
            "Acme.Fixtures", [.. Levee, npgsql]);

        // Its reference assembly names nothing of Npgsql; the package the project reference brings does.
        var output = await TestAsync("UnitTest", "public static class Tests { public static object Use() => Database.Open(); }",
            GuestRecordTests.ReferenceAssembly(support), npgsql);

        Assert.StartsWith("A UnitTest project references Npgsql (directly or through a project it references):", Message(output, "LEVEE193"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_package_kept_out_of_the_compile_is_refused_by_what_the_run_loads()
    {
        // A TestSupport using Npgsql inside alone, its package kept from the compile (PrivateAssets="compile"): only the
        // build's copy-local list says the run loads it.
        var support = await Probe.CompileAsync("TestSupport", "using Levee;\npublic static class Database { public static System.Threading.Tasks.Task SeedAsync() => System.Threading.Tasks.Task.CompletedTask; }",
            "Acme.Fixtures", [.. Levee]);
        var output = await Probe.CompileAsync(new Probe.Settings("UnitTest", new Dictionary<string, string> { ["LeveeRuntimeReferences"] = "Acme.Fixtures,Npgsql" }, Exe: true),
            "public static class Tests { }\npublic static class Entry { public static void Main() { } }", "Acme.Tests", [.. Levee, GuestRecordTests.ReferenceAssembly(support)]);

        Assert.StartsWith("A UnitTest project references Npgsql (directly or through a project it references):", Message(output, "LEVEE193"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_TestSupport_of_pure_fakes_is_a_unit_tests_to_reference()
    {
        var support = await Probe.CompileAsync("TestSupport", "using Levee;\npublic static class Clocks { public static System.DateTimeOffset Noon => new(2026, 1, 1, 12, 0, 0, System.TimeSpan.Zero); }",
            "Acme.Fakes", [.. Levee]);
        Assert.Empty(support.Errors);

        var output = await TestAsync("UnitTest", "public static class Tests { public static System.DateTimeOffset At() => Clocks.Noon; }", GuestRecordTests.ReferenceAssembly(support));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_pipeline_test_reaches_the_database_and_a_browser_test_drives_a_browser()
    {
        var pipeline = await TestAsync("PipelineTest", "public static class Tests { }", await PackageAsync("Npgsql"), await PackageAsync("Levee.Testing"),
            await PackageAsync("Microsoft.AspNetCore.Mvc.Testing"));
        var browser = await TestAsync("BrowserTest", "public static class Tests { }", await PackageAsync("Npgsql"), await PackageAsync("Microsoft.Playwright"));

        Assert.DoesNotContain("LEVEE193", pipeline.Ids.Concat(browser.Ids));
        Assert.DoesNotContain("LEVEE194", pipeline.Ids.Concat(browser.Ids));
    }

    [Fact]
    public async Task A_pipeline_test_driving_a_browser_fails_the_build()
    {
        var output = await TestAsync("PipelineTest", "public static class Tests { }", await PackageAsync("Microsoft.Playwright"));

        var message = Message(output, "LEVEE194");
        Assert.StartsWith("A PipelineTest project references Microsoft.Playwright (directly or through a project it references):", message, StringComparison.Ordinal);
        Assert.Contains("Fix: move the test to the BrowserTest project", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_one_Test_role_is_refused_with_the_three_it_was_split_into()
    {
        var output = await TestAsync("Test", "public static class Tests { }");

        var message = Message(output, "LEVEE001");
        Assert.Contains("UnitTest", message, StringComparison.Ordinal);
        Assert.Contains("PipelineTest", message, StringComparison.Ordinal);
        Assert.Contains("BrowserTest", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UnitTest", "Host", true)]
    [InlineData("UnitTest", "Composition", true)]
    [InlineData("UnitTest", "Tool", true)]
    [InlineData("UnitTest", "Domain", false)]
    [InlineData("UnitTest", "Application", false)]
    [InlineData("UnitTest", "TestSupport", false)]
    [InlineData("PipelineTest", "Host", false)]
    [InlineData("BrowserTest", "Web", false)]
    [InlineData("PipelineTest", "UnitTest", true)]
    [InlineData("TestSupport", "PipelineTest", true)]
    [InlineData("Host", "BrowserTest", true)]
    public async Task A_test_role_references_only_what_it_may(string role, string referenced, bool refused)
    {
        var other = await Probe.CompileAsync(new Probe.Settings(referenced, Exe: referenced is "Host" or "Tool" or "UnitTest" or "PipelineTest" or "BrowserTest"),
            "public static class Other { }" + (referenced is "Host" or "Tool" or "UnitTest" or "PipelineTest" or "BrowserTest" ? "\npublic static class Entry { public static void Main() { } }" : ""),
            "Other", [.. Levee]);
        var output = role is "UnitTest" or "PipelineTest" or "BrowserTest"
            ? await TestAsync(role, "public static class Mine { }", other.Reference())
            : await Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Host"), "public static class Mine { }" + (role == "Host" ? "\npublic static class Entry { public static void Main() { } }" : ""),
                "App", [.. Levee, other.Reference()]);

        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
    }
}
