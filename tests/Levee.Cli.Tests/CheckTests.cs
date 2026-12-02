namespace Levee.Cli.Tests;

public sealed class CheckTests
{
    [Fact]
    public void Findings_are_read_from_build_output_once_each()
    {
        const string Output = """
            /app/src/App.Domain/Note.cs(12,19): error LEVEE007: Text can be changed from outside aggregate root Note [/app/src/App.Domain/App.Domain.csproj]
            /app/src/App.Domain/Note.cs(12,19): error LEVEE007: Text can be changed from outside aggregate root Note (https://rkingon.github.io/Levee/rules/levee007/) [/app/src/App.Domain/App.Domain.csproj]
            CSC : error LEVEE002: A Domain project may not reference App.Adapters (Adapter) [/app/src/App.Domain/App.Domain.csproj]
            /app/src/App.Domain/Note.cs(3,1): error CS0246: The type or namespace name 'X' could not be found [/app/src/App.Domain/App.Domain.csproj]
            """;

        var findings = Levee.Cli.Check.Parse(Output).ToList();

        Assert.Equal(2, findings.Count);
        Assert.Equal(new Levee.Cli.Check.Finding("LEVEE007", "App.Domain", "/app/src/App.Domain/Note.cs", 12, "Text can be changed from outside aggregate root Note"), findings[0]);
        Assert.Equal(new Levee.Cli.Check.Finding("LEVEE002", "App.Domain", null, null, "A Domain project may not reference App.Adapters (Adapter)"), findings[1]);
    }

    [Fact]
    public void A_multi_target_projects_findings_are_read_once_each_whichever_target_reported_them()
    {
        const string Output = """
            /app/src/App.Adapters/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock (https://rkingon.github.io/Levee/rules/levee003/) [/app/src/App.Adapters/App.Adapters.csproj::TargetFramework=net10.0]
            /app/src/App.Adapters/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock (https://rkingon.github.io/Levee/rules/levee003/) [/app/src/App.Adapters/App.Adapters.csproj::TargetFramework=net10.0-windows]
            /app/src/App.Adapters/Only.cs(2,1): error LEVEE003: DateTime.Now reads the wall clock [/app/src/App.Adapters/App.Adapters.csproj::TargetFramework=net10.0-windows;Configuration=Release]
            """;

        Assert.Equal([
            new Levee.Cli.Check.Finding("LEVEE003", "App.Adapters", "/app/src/App.Adapters/Clock.cs", 1, "DateTimeOffset.UtcNow reads the wall clock"),
            new Levee.Cli.Check.Finding("LEVEE003", "App.Adapters", "/app/src/App.Adapters/Only.cs", 2, "DateTime.Now reads the wall clock"),
        ], Levee.Cli.Check.Parse(Output));
        Assert.Equal(["App.Host"], Levee.Cli.Check.Broken(
            "/app/src/App.Host/Program.cs(3,1): error CS0246: The type or namespace name 'X' could not be found [/app/src/App.Host/App.Host.csproj::TargetFramework=net10.0]"));
    }

    [Fact]
    public void An_analyzed_build_is_complete_when_it_succeeds_or_fails_on_Levees_rules_alone()
    {
        const string Finding = "/app/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock [/app/App.csproj::TargetFramework=net10.0]";

        Assert.Null(Levee.Cli.Check.Unfinished(succeeded: true, ""));
        Assert.Null(Levee.Cli.Check.Unfinished(succeeded: false, $"{Finding}\n\nBuild FAILED.\n\n{Finding}\n    0 Warning(s)\n    1 Error(s)"));
    }

    [Fact]
    public void A_webs_script_rules_found_are_findings_and_rules_that_didnt_run_say_why()
    {
        const string Output = """
            /app/src/App.Site/ui/src/elements/x-load.ts(6,10): error LEVEE032: ui/src/elements/x-load.ts calls fetch: an element that fetches decides what the page shows from data the server didn't render. Fix: let htmx fetch (dotnet levee explain LEVEE032) [/app/src/App.Site/App.Site.csproj]
            /levee/build/Levee.Web.targets(70,5): warning LeveeWebScripts: This web's script rules (LEVEE026, LEVEE028 to LEVEE033) didn't run: they run on Node.js, which isn't on the PATH the build runs with. Fix: install Node.js [/app/src/App.Admin/App.Admin.csproj]
            """;

        Assert.Equal(new Levee.Cli.Check.Finding("LEVEE032", "App.Site", "/app/src/App.Site/ui/src/elements/x-load.ts", 6,
            "ui/src/elements/x-load.ts calls fetch: an element that fetches decides what the page shows from data the server didn't render. Fix: let htmx fetch (dotnet levee explain LEVEE032)"),
            Assert.Single(Levee.Cli.Check.Parse(Output)));
        Assert.StartsWith("This web's script rules (LEVEE026, LEVEE028 to LEVEE033) didn't run: they run on Node.js", Levee.Cli.Check.ScriptsUnchecked(Output), StringComparison.Ordinal);
        Assert.Null(Levee.Cli.Check.ScriptsUnchecked(Output.Split('\n')[0]));
    }

    [Fact]
    public void A_webs_TypeScript_errors_are_findings_of_a_complete_analysis_not_a_broken_build()
    {
        const string Output = """
            /app/src/App.Site/ui/src/elements/x-saved.ts(6,39): error TS2551: Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'? [/app/src/App.Site/App.Site.csproj]
            /app/src/App.Site/ui/tsconfig.json: error TS18003: No inputs were found in config file. [/app/src/App.Site/App.Site.csproj]
            """;

        Assert.Equal([
            new Levee.Cli.Check.Finding("TS2551", "App.Site", "/app/src/App.Site/ui/src/elements/x-saved.ts", 6,
                "Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'?"),
            new Levee.Cli.Check.Finding("TS18003", "App.Site", "/app/src/App.Site/ui/tsconfig.json", null, "No inputs were found in config file."),
        ], Levee.Cli.Check.Parse(Output));
        Assert.Null(Levee.Cli.Check.Unfinished(succeeded: false, Output));
        Assert.Empty(Levee.Cli.Check.Broken(Output));
    }

    [Fact]
    public void An_analyzed_build_that_fails_beyond_Levees_rules_is_incomplete_with_its_errors_once_each()
    {
        const string Output = """
            /app/Counter.cs(1,33): error CA1822: Member 'Read' can be marked as static [/app/App.csproj::TargetFramework=net10.0]
            /app/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock [/app/App.csproj::TargetFramework=net10.0]
            /app/Counter.cs(1,33): error CA1822: Member 'Read' can be marked as static [/app/App.csproj::TargetFramework=net10.0-windows]
            /app/Counter.cs(2,1): warning CA1050: Declare types in namespaces; an error: in prose isn't one [/app/App.csproj]
            CSC : error CS0006: Metadata file '/app/Domain/obj/Domain.dll' could not be found [/app/App.csproj]

            Build FAILED.
            """;

        Assert.Equal([
            "/app/Counter.cs(1,33): error CA1822: Member 'Read' can be marked as static",
            "CSC : error CS0006: Metadata file '/app/Domain/obj/Domain.dll' could not be found",
        ], Levee.Cli.Check.Unfinished(succeeded: false, Output)!);
        // A build that fails with no error to show for it is no analysis either.
        Assert.Empty(Levee.Cli.Check.Unfinished(succeeded: false, "Build FAILED.")!);
    }

    [Fact]
    public void The_app_is_checked_at_its_real_path_so_its_editorconfig_applies()
    {
        var dir = Directory.CreateTempSubdirectory("levee-real-").FullName;
        try
        {
            var app = Directory.CreateDirectory(Path.Combine(dir, "app", "src")).FullName;
            var link = Path.Combine(dir, "link");
            Directory.CreateSymbolicLink(link, Path.Combine(dir, "app"));

            Assert.Equal(Levee.Cli.Check.RealPath(app), Levee.Cli.Check.RealPath(Path.Combine(link, "src")));
            Assert.DoesNotContain("link", Levee.Cli.Check.RealPath(Path.Combine(link, "src")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task A_project_is_analyzed_only_once_the_projects_it_references_are()
    {
        var dir = Directory.CreateTempSubdirectory("levee-order-").FullName;
        try
        {
            string Project(string name, params string[] references)
            {
                var path = Path.Combine(dir, name, $"{name}.csproj");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"""<Project><ItemGroup>{string.Concat(references.Select(r => $"""<ProjectReference Include="..\{r}\{r}.csproj" />"""))}</ItemGroup></Project>""");
                return path;
            }
            // The Host and the tests that reference it are the race seen: the tests copying the apphost the Host's build remade.
            List<string> projects = [Project("Tests", "Host", "Outside"), Project("Host", "Composition"), Project("Composition"), Project("Alone")];
            var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var alone = new TaskCompletionSource();

            await Levee.Cli.Check.InOrderAsync(projects, parallel: 4, async project =>
            {
                var name = Path.GetFileNameWithoutExtension(project);
                log.Enqueue($"start {name}");
                if (name == "Alone")
                {
                    alone.SetResult();
                }
                // A project nothing orders runs beside the rest: Composition finishes only once it has started.
                if (name == "Composition")
                {
                    await alone.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                }
                await Task.Delay(50, TestContext.Current.CancellationToken);
                log.Enqueue($"end {name}");
            });

            var order = log.ToList();
            Assert.Equal(8, order.Count);
            Assert.True(order.IndexOf("end Composition") < order.IndexOf("start Host"));
            Assert.True(order.IndexOf("end Host") < order.IndexOf("start Tests"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Projects_that_dont_compile_are_named_once_each_beside_Levees_findings()
    {
        const string Output = """
            /app/src/App.Host/Program.cs(3,1): error CS0246: The type or namespace name 'X' could not be found [/app/src/App.Host/App.Host.csproj]
            /app/src/App.Host/Program.cs(4,1): error CS0103: The name 'y' does not exist in the current context [/app/src/App.Host/App.Host.csproj]
            /app/src/App.Domain/Note.cs(12,19): error LEVEE007: Text can be changed from outside aggregate root Note [/app/src/App.Domain/App.Domain.csproj]
            """;

        Assert.Equal(["App.Host"], Levee.Cli.Check.Broken(Output));
    }

    [Fact]
    public void What_the_code_suppressed_is_read_from_the_error_log_with_its_reason()
    {
        var dir = Directory.CreateTempSubdirectory("levee-sarif-").FullName;
        try
        {
            var source = Path.Combine(dir, "Clock.cs");
            File.WriteAllLines(source, [
                "internal static class Clock",
                "{",
                "#pragma warning disable LEVEE003 // the vendor's SDK reads the wall clock",
                "    public static System.DateTimeOffset A() => System.DateTimeOffset.UtcNow;",
                "}",
            ]);
            var uri = new Uri(source).AbsoluteUri;
            var log = Path.Combine(dir, "App.Application~net10.0.sarif");
            File.WriteAllText(log, """
                {"version":"2.1.0","runs":[{"results":[
                  {"ruleId":"LEVEE003","message":{"text":"DateTimeOffset.UtcNow reads the wall clock"},"suppressions":[{"kind":"inSource"}],
                   "locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI"},"region":{"startLine":4}}}]},
                  {"ruleId":"LEVEE018","message":{"text":"Opens its own connection"},"suppressions":[{"kind":"inSource","justification":"LISTEN outlives a transaction"}],
                   "locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI"},"region":{"startLine":2}}}]},
                  {"ruleId":"LEVEE005","message":{"text":"Locates services"},
                   "locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI"},"region":{"startLine":2}}}]},
                  {"ruleId":"CA1822","message":{"text":"Mark as static"},"suppressions":[{"kind":"inSource"}]}
                ]}]}
                """.Replace("URI", uri, StringComparison.Ordinal));

            var suppressed = Levee.Cli.Check.Suppressed(log, "App.Application").ToList();

            Assert.Equal([
                new Levee.Cli.Check.Finding("LEVEE003", "App.Application", source, 4, "DateTimeOffset.UtcNow reads the wall clock", "the vendor's SDK reads the wall clock"),
                new Levee.Cli.Check.Finding("LEVEE018", "App.Application", source, 2, "Opens its own connection", "LISTEN outlives a transaction"),
            ], suppressed);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
