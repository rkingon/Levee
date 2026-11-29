namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee new</c>'s choices: asked on a terminal, each naming its flag, and never anywhere else; the shapes they
/// write; and a build that fails leaving the app in place. ScaffoldOneLineTests builds what they write.
/// </summary>
public sealed class NewAppTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-new-app-").FullName;

    private static string Version => global::Levee.Cli.Cli.Version;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<(int Code, string Output, string Error)> Run(TextReader? terminal, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, _dir, terminal);
        return (code, output.ToString(), error.ToString());
    }

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([_dir, .. path]));

    /// <summary>A terminal no one types at: reading it fails the test.</summary>
    private sealed class Untouched : TextReader
    {
        public override string? ReadLine() => throw new InvalidOperationException("It asked.");
    }

    [Fact]
    public async Task On_a_terminal_a_missing_name_asks_each_choice_with_its_flag_then_prints_the_command_that_says_it_all()
    {
        // A name refused, then taken; Enter for the defaults it keeps.
        var answers = string.Join('\n', "acme", "Acme.Billing", "both", "n", "y", "", "", "", "n") + "\n";

        var (code, output, error) = await Run(new StringReader(answers), "new");

        Assert.Equal((0, ""), (code, error));
        foreach (var asked in new[] { "(<Name>)", "(--surface) [http]", "(--jobs | --no-jobs) [Y/n]", "(--composition) [y/N]", "(--tool) [y/N]",
            $"(--output) [.{Path.DirectorySeparatorChar}Acme.Billing]", "(--package-source) [none]", "(--no-build skips) [Y/n]", "Expected PascalCase segments" })
        {
            Assert.Contains(asked, output, StringComparison.Ordinal);
        }
        Assert.Contains($"The same, without the questions:\n  dotnet tool exec Levee.Cli@{Version} new Acme.Billing --surface both --no-jobs --composition --no-build\n",
            output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("builder.Services.AddAcmeBilling(builder.Configuration);", Read("Acme.Billing", "src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("app.MapMcp(\"/mcp\");", Read("Acme.Billing", "src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("Oxbow", Read("Acme.Billing", "src", "Acme.Billing.Composition", "AcmeBillingComposition.cs"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme.Billing", "src", "Acme.Billing.Tool")));
    }

    [Fact]
    public async Task A_flag_given_is_never_asked_and_ask_asks_the_rest_though_the_name_was_given()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Ledger"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "Ledger", "keep.txt"), "mine", TestContext.Current.CancellationToken);

        // The default directory is in use, so it's asked again.
        var (code, output, _) = await Run(new StringReader(string.Join('\n', "", "", "", "Elsewhere", "", "n") + "\n"),
            "new", "Ledger", "--ask", "--surface", "mcp", "--tool");

        Assert.Equal(0, code);
        Assert.DoesNotContain("<Name>", output, StringComparison.Ordinal);
        Assert.DoesNotContain("(--surface)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("(--tool)", output, StringComparison.Ordinal);
        Assert.Contains("Expected a new or empty directory.", output, StringComparison.Ordinal);
        Assert.Contains($"dotnet tool exec Levee.Cli@{Version} new Ledger --surface mcp --tool --output Elsewhere --no-build", output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "Elsewhere", "Ledger.slnx")));
    }

    [Fact]
    public async Task Without_a_terminal_or_with_yes_nothing_is_asked()
    {
        var noTerminal = await Run(null, "new");
        var yes = await Run(new Untouched(), "new", "--yes");
        var named = await Run(new Untouched(), "new", "Ledger", "--no-build");
        var askWithoutTerminal = await Run(null, "new", "Ledger", "--ask");

        Assert.Equal((1, 1, 0, 1), (noTerminal.Code, yes.Code, named.Code, askWithoutTerminal.Code));
        Assert.Contains("Missing the app's name. Fix: dotnet levee new <Name>", noTerminal.Error, StringComparison.Ordinal);
        Assert.Contains("Missing the app's name.", yes.Error, StringComparison.Ordinal);
        Assert.Contains("--ask asks on a terminal, and this isn't one. Fix:", askWithoutTerminal.Error, StringComparison.Ordinal);
        Assert.Equal("", noTerminal.Output + yes.Output + askWithoutTerminal.Output);
        Assert.Equal([Path.Combine(_dir, "Ledger")], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Input_that_ends_before_every_answer_writes_nothing()
    {
        var (code, _, error) = await Run(new StringReader("Acme.Billing\nboth\n"), "new");

        Assert.Equal(1, code);
        Assert.Contains("The input ended before --jobs | --no-jobs was answered; nothing was written.", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("--jobs", "--no-jobs")]
    [InlineData("--ask", "--yes")]
    [InlineData("--surface", "grpc")]
    public async Task Choices_that_contradict_or_arent_known_are_refused_before_anything_is_written(params string[] flags)
    {
        var (code, _, error) = await Run(null, ["new", "Ledger", "--no-build", .. flags]);

        Assert.Equal(1, code);
        Assert.Contains("Fix:", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task The_shapes_write_what_they_name()
    {
        Assert.Equal(0, (await Run(null, "new", "Plain", "--no-build")).Code);
        Assert.Equal(0, (await Run(null, "new", "Full", "--surface", "both", "--no-jobs", "--composition", "--tool", "--no-build")).Code);

        // The default: HTTP, jobs, the Host its own composition root.
        var plain = Read("Plain", "src", "Plain.Host", "Program.cs");
        Assert.Contains("builder.Services.AddLeveeOperations(builder.Configuration);", plain, StringComparison.Ordinal);
        Assert.Contains("AddLeveeJobs();", plain, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeOperations(Authentication.Principal);", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Mcp", plain, StringComparison.Ordinal);
        Assert.Contains("Jobs = true,", Read("Plain", "tests", "Plain.Tests", "PipelineFixture.cs"), StringComparison.Ordinal);

        var full = Read("Full", "src", "Full.Host", "Program.cs");
        Assert.Contains("builder.Services.AddFull(builder.Configuration);", full, StringComparison.Ordinal);
        Assert.Contains("WithLeveeOperations(Authentication.Agent);", full, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeOperations(Authentication.Principal);", full, StringComparison.Ordinal);
        Assert.DoesNotContain("Oxbow", full, StringComparison.Ordinal);
        Assert.Contains("<LeveeRole>Composition</LeveeRole>", Read("Full", "src", "Full.Composition", "Full.Composition.csproj"), StringComparison.Ordinal);
        Assert.Contains("../Full.Composition/Full.Composition.csproj", Read("Full", "src", "Full.Host", "Full.Host.csproj"), StringComparison.Ordinal);
        Assert.Contains("internal sealed class AccessPolicy", Read("Full", "src", "Full.Composition", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.Contains("`src/Full.Composition/AccessPolicy.cs`", Read("Full", "AGENTS.md"), StringComparison.Ordinal);
        Assert.Contains("<LeveeRole>Tool</LeveeRole>", Read("Full", "src", "Full.Tool", "Full.Tool.csproj"), StringComparison.Ordinal);
        Assert.Contains("db.Database.MigrateAsync()", Read("Full", "src", "Full.Tool", "Program.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("Jobs = true", Read("Full", "tests", "Full.Tests", "PipelineFixture.cs"), StringComparison.Ordinal);
        var solution = Read("Full", "Full.slnx");
        Assert.Contains("src/Full.Composition/Full.Composition.csproj", solution, StringComparison.Ordinal);
        Assert.Contains("src/Full.Tool/Full.Tool.csproj", solution, StringComparison.Ordinal);
    }

    [Fact(Timeout = 5 * 60_000)]
    public async Task A_restore_that_fails_leaves_the_app_and_says_what_to_rerun()
    {
        // A feed that isn't there: the pinned tool's restore fails at once, offline or not.
        var (code, output, error) = await Run(null, "new", "Ledger", "--package-source", Path.Combine(_dir, "no-feed"));

        Assert.NotEqual(0, code);
        Assert.Contains("dotnet tool restore", output, StringComparison.Ordinal);
        Assert.Contains("dotnet tool restore failed", error, StringComparison.Ordinal);
        Assert.Contains("The app is written and left in place.", error, StringComparison.Ordinal);
        Assert.Contains("rerun: cd Ledger && dotnet tool restore && dotnet build", error, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "Ledger", "Ledger.slnx")));
    }
}
