using System.Text.RegularExpressions;

namespace Levee.Docs.Tests;

/// <summary>
/// Each reference page is what the code says, so it can't drift: rendered here and held to the committed page, which
/// <c>LEVEE_DOCS_WRITE=1</c> rewrites.
/// </summary>
public sealed partial class ReferencePagesTests
{
    [Fact]
    public void What_the_build_says_is_the_descriptors() => Repo.Holds("docs/reference/rule-messages.md", ReferencePages.RuleMessages());

    [Fact]
    public void The_Vite_plugins_rules_are_the_descriptors() => Repo.Holds("src/Levee.Web/ui/rules.json", ReferencePages.ViteRules());

    [Fact]
    public void The_needs_are_the_briefs() => Repo.Holds("docs/reference/needs.md", ReferencePages.Needs());

    [Fact]
    public void The_cli_is_the_command_table() => Repo.Holds("docs/reference/cli.md", ReferencePages.CliPage());

    [Fact]
    public void The_roles_are_the_analyzers_role_graph() => Repo.Holds("docs/reference/roles.md", ReferencePages.Roles());

    [Fact]
    public void The_error_codes_are_LeveeErrors() => Repo.Holds("docs/reference/errors.md", ReferencePages.Errors());

    [Fact]
    public void The_startup_checks_are_the_registry() => Repo.Holds("docs/reference/startup-checks.md", ReferencePages.StartupChecks());

    [Fact]
    public void The_run_time_checks_are_the_registry() => Repo.Holds("docs/reference/run-time-checks.md", ReferencePages.RunTimeChecks());

    [Fact]
    public void The_options_are_the_options_types() => Repo.Holds("docs/reference/options.md", ReferencePages.Options());

    [Fact]
    public void The_api_is_what_each_package_declares() => Repo.Holds("docs/reference/api.md", ReferencePages.Api());

    [Fact]
    public void The_api_tells_a_generic_type_from_its_namesake()
    {
        var api = ReferencePages.Api();

        Assert.Contains("\n**`Levee.IOperation`**", api, StringComparison.Ordinal);
        Assert.Contains("\n**`Levee.IOperation<TResult>`**", api, StringComparison.Ordinal);
        Assert.Contains("\n**`Levee.Result<T>`**", api, StringComparison.Ordinal);
        Assert.Matches(@"- `Bind<TOut>\(System\.Func<T, Levee\.Result<TOut>>! next\) -> Levee\.Result<TOut>`", api);
    }

    [Fact]
    public void The_product_event_is_its_record() => Repo.Holds("docs/reference/product-events.md", ReferencePages.ProductEvents());

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/quickstart.md")]
    public void The_package_table_is_each_packages_description(string page) => Repo.HoldsBlock(page, "packages", ReferencePages.PackageTable());

    [Fact]
    public void Every_rule_explained_is_one_the_build_raises_under_the_same_title()
    {
        var explained = RuleHeading().Matches(Repo.Read("docs/rules.md")).ToDictionary(m => m.Groups["id"].Value, m => m.Groups["title"].Value, StringComparer.Ordinal);
        var raised = ReferencePages.Descriptors.GroupBy(d => d.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(d => d.Title.ToString(System.Globalization.CultureInfo.InvariantCulture)).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        Assert.Equal(raised.Keys.Order(StringComparer.Ordinal), explained.Keys.Order(StringComparer.Ordinal));
        Assert.All(raised, r => Assert.Equal([explained[r.Key]], r.Value));
    }

    [Fact]
    public void Every_code_of_Levees_own_declares_its_kind_and_what_it_means()
    {
        var codes = ReferencePages.Codes();

        Assert.All(codes, c => Assert.True(c.Kind is not null && !string.IsNullOrWhiteSpace(c.Means), $"{c.Name} needs [LeveeCode(kind)] and a <summary>."));
        Assert.Equal(LeveeErrors.All.Order(StringComparer.Ordinal), codes.Where(c => !c.Web && !c.Client).Select(c => c.Value).Order(StringComparer.Ordinal));
    }

    // A page saying what a refusal answers ("(`scope.parent` otherwise)") names a code an app can branch on.
    [Fact]
    public void Every_code_a_page_says_is_answered_otherwise_is_one_of_Levees()
    {
        var codes = ReferencePages.Codes().Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        var changelog = Repo.Path("docs", "changelog");
        var named = Directory.EnumerateFiles(Repo.Path("docs"), "*.md", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(changelog, StringComparison.Ordinal))
            .SelectMany(f => AnsweredOtherwise().Matches(File.ReadAllText(f)).Select(m => (Page: Path.GetRelativePath(Repo.Root, f), Code: m.Groups["code"].Value)))
            .ToList();

        Assert.NotEmpty(named);
        Assert.All(named, n => Assert.True(codes.Contains(n.Code), $"{n.Page} names `{n.Code}`, which isn't one of LeveeErrors' codes."));
    }

    [Fact]
    public void Every_startup_check_says_its_fix_and_is_raised_somewhere()
    {
        Assert.NotEmpty(ReferencePages.Checks());
        SaysItsFixAndIsRaised(ReferencePages.Checks());
    }

    [Fact]
    public void Every_run_time_check_says_its_fix_and_is_raised_somewhere() => SaysItsFixAndIsRaised(ReferencePages.RunTimeCheckList());

    /// <summary>
    /// What a Fix or a Shape tells a Host to write is what builds: a Host side of Levee's own is composed by the generated
    /// <c>AddLeveeHost</c> and <c>MapLeveeHost</c>, and its own <c>Add…</c> or <c>Map…</c> beside them fails the build (LEVEE196).
    /// </summary>
    [Fact]
    public void Every_fix_and_shape_composes_a_Host_side_as_the_build_lets_it()
    {
        string[] refused = ["AddLeveeIdentity", "MapLeveeIdentity", "AddLeveeApiKeys", "MapLeveeWebhook"];
        var fixes = ReferencePages.Checks().Concat(ReferencePages.RunTimeCheckList()).Select(c => (Where: c.Name, c.Message))
            .Concat(ReferencePages.Descriptors.Select(d => (Where: d.Id, Message: d.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            .Select(f => (f.Where, Text: f.Message.Contains("Fix:", StringComparison.Ordinal) ? f.Message[f.Message.IndexOf("Fix:", StringComparison.Ordinal)..] : ""));
        var shapes = ReferencePages.Needs().Split('\n').Select(l => (Where: "needs.md", Text: l));

        Assert.Empty(fixes.Concat(shapes).Where(f => refused.Any(r => f.Text.Contains(r, StringComparison.Ordinal))).Select(f => $"{f.Where}: {f.Text}"));
    }

    private static void SaysItsFixAndIsRaised(IReadOnlyList<ReferencePages.Check> checks)
    {
        var source = string.Concat(Directory.GetFiles(Repo.Path("src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText));

        Assert.All(checks, c => Assert.Contains(" Fix: ", c.Message, StringComparison.Ordinal));
        Assert.All(checks, c => Assert.True(source.Contains($"{c.Declared}.{c.Name}.Format(", StringComparison.Ordinal), $"{c.Declared}.{c.Name} is declared but never refuses."));
    }

    [Fact]
    public async Task Every_command_the_reference_lists_is_one_the_tool_runs_and_nothing_else_runs()
    {
        var dir = Directory.CreateTempSubdirectory("levee-docs-").FullName;
        try
        {
            foreach (var command in Levee.Cli.Cli.Commands)
            {
                using var error = new StringWriter();
                await Levee.Cli.Cli.RunAsync([.. command.Name], TextWriter.Null, error, dir, ct: TestContext.Current.CancellationToken);

                Assert.DoesNotContain("There's no command", error.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain(" is one of: ", error.ToString(), StringComparison.Ordinal);
            }
            using var unknown = new StringWriter();
            Assert.Equal(1, await Levee.Cli.Cli.RunAsync(["publish"], TextWriter.Null, unknown, dir, ct: TestContext.Current.CancellationToken));
            Assert.Contains("There's no command publish.", unknown.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task The_packed_README_names_the_release_it_is_and_the_tool_at_it()
    {
        // As Pack writes it into each package (nuget.org's page), for a release the build is given.
        var dir = Directory.CreateTempSubdirectory("levee-readme-").FullName + Path.DirectorySeparatorChar;
        try
        {
            using var build = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet",
                ["msbuild", Repo.Path("src", "Levee", "Levee.csproj"), "-nologo", "-t:_LeveePackedReadme", "-p:Version=0.0.1-alpha.5", $"-p:IntermediateOutputPath={dir}"])
            { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var log = await build.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await build.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(build.ExitCode == 0, log);
            var readme = await File.ReadAllTextAsync(Path.Combine(dir, "README.md"), TestContext.Current.CancellationToken);

            Assert.Contains("> **0.0.1-alpha.5.**", readme, StringComparison.Ordinal);
            Assert.Contains("dotnet tool exec levee.cli@0.0.1-alpha.5 new Acme.Billing", readme, StringComparison.Ordinal);
            Assert.DoesNotContain("<version>", readme.Replace("Levee/v/<version>/", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("](https://rkingon.github.io/Levee/v/0.0.1-alpha.5/quickstart/)", readme, StringComparison.Ordinal);
            Assert.Contains("](https://rkingon.github.io/Levee/v/0.0.1-alpha.5/rules/levee004/)", readme, StringComparison.Ordinal);
            Assert.Contains("](https://rkingon.github.io/Levee/v/0.0.1-alpha.5/llms.txt)", readme, StringComparison.Ordinal);
            Assert.Contains("](https://github.com/rkingon/Levee/blob/v0.0.1-alpha.5/tests/", readme, StringComparison.Ordinal);
            Assert.DoesNotContain("/blob/main/", readme, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [GeneratedRegex(@"^## (?<id>LEVEE\d{3}): (?<title>.+)$", RegexOptions.Multiline)]
    private static partial Regex RuleHeading();

    [GeneratedRegex(@"`(?<code>[a-z_]+\.[a-z_.]+)` otherwise")]
    private static partial Regex AnsweredOtherwise();
}
