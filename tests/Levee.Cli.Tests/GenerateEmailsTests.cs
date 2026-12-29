namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate emails</c> and <c>new --emails</c> write and refuse, without building; ScaffoldPipelineTests
/// and ScaffoldToolTests build what they write and hold it to its snapshots.
/// </summary>
public sealed class GenerateEmailsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-emails-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string App => Path.Combine(_dir, "Acme.Ledger");

    private string At(string path) => Path.Combine(App, path);

    private string Read(string path) => File.ReadAllText(At(path));

    private static async Task<(int Code, string Output, string Error)> Run(string directory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, directory, ct: Ct);
        return (code, output.ToString(), error.ToString());
    }

    private async Task New(params string[] flags) => Assert.Equal(0, (await Run(_dir, ["new", "Acme.Ledger", "--no-build", .. flags])).Code);

    private Dictionary<string, string> Everything() => Directory.EnumerateFiles(App, "*", SearchOption.AllDirectories)
        .Where(f => !f.Split(Path.DirectorySeparatorChar).Contains("obj")).ToDictionary(f => f, File.ReadAllText, StringComparer.Ordinal);

    private async Task RefusedAndNothingWritten(string because)
    {
        var before = Everything();
        var (code, _, error) = await Run(App, "generate", "emails");
        Assert.Equal(1, code);
        Assert.Contains(because, error, StringComparison.Ordinal);
        Assert.Contains("Fix:", error, StringComparison.Ordinal);
        Assert.Equal(before, Everything());
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public async Task Generated_the_emails_are_what_new_writes_but_for_its_agents_line()
    {
        await New("--emails");
        var scaffolded = Everything();
        Directory.Delete(App, recursive: true);
        await New();

        var (code, output, error) = await Run(App, "generate", "emails");

        Assert.Equal((0, ""), (code, error));
        var agents = At("AGENTS.md");
        Assert.Contains("- **Emails** are Mailboat's", scaffolded[agents], StringComparison.Ordinal);
        scaffolded[agents] = Read("AGENTS.md");
        Assert.Equal(scaffolded, Everything());
        Assert.Contains("  create  src/Acme.Ledger.Emails/Welcome.razor", output, StringComparison.Ordinal);
        Assert.Contains("dotnet mailboat dev --project src/Acme.Ledger.Emails", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Reference Acme.Ledger.Adapters.csproj", output, StringComparison.Ordinal);

        Assert.Contains("<LeveeRole>Infrastructure</LeveeRole>", Read("src/Acme.Ledger.Emails/Acme.Ledger.Emails.csproj"), StringComparison.Ordinal);
        Assert.DoesNotContain("TargetFramework", Read("src/Acme.Ledger.Emails/Acme.Ledger.Emails.csproj"), StringComparison.Ordinal);
        Assert.Equal(1, Count(Read("Acme.Ledger.slnx"), "src/Acme.Ledger.Emails/Acme.Ledger.Emails.csproj"));
        Assert.Contains("\"../Acme.Ledger.Emails/Acme.Ledger.Emails.csproj\"", Read("src/Acme.Ledger.Adapters/Acme.Ledger.Adapters.csproj"), StringComparison.Ordinal);
        foreach (var package in new[] { "Mailboat", "Mailboat.Testing" })
        {
            Assert.Equal(1, Count(Read("Directory.Packages.props"), $"<PackageVersion Include=\"{package}\" Version=\"{GenerateEmails.MailboatVersion}\" />"));
        }
        Assert.Contains("\"mailboat.cli\"", Read(".config/dotnet-tools.json"), StringComparison.Ordinal);
        Assert.Contains("\"levee.cli\"", Read(".config/dotnet-tools.json"), StringComparison.Ordinal);
        var snapshots = Path.Combine("tests", "Acme.Ledger.UnitTests", "Emails", "__emails__", "Acme.Ledger.Emails.Welcome");
        Assert.Equal(["Ada.html", "Ada.txt", "Long-name.html", "Long-name.txt"], Directory.GetFiles(At(snapshots)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.StartsWith("Subject: Welcome to Acme.Ledger, Ada\n", Read(Path.Combine(snapshots, "Ada.txt")), StringComparison.Ordinal);
        Assert.DoesNotContain(Everything().Values, text => text.Contains("Acme.Billing", StringComparison.Ordinal));

        await RefusedAndNothingWritten("Acme.Ledger.slnx already lists Acme.Ledger.Emails");
    }

    [Fact]
    public async Task Where_a_Host_serves_sign_in_the_first_email_is_its_code()
    {
        await New("--sign-in", "--emails");

        Assert.True(File.Exists(At("src/Acme.Ledger.Emails/SignInCode.razor")));
        Assert.False(File.Exists(At("src/Acme.Ledger.Emails/Welcome.razor")));
        Assert.Contains("typeof(SignInCodeModel).Assembly", Read("tests/Acme.Ledger.UnitTests/Emails/EmailTests.cs"), StringComparison.Ordinal);
        Assert.StartsWith("Subject: Your Acme.Ledger sign-in code\n", Read("tests/Acme.Ledger.UnitTests/Emails/__emails__/Acme.Ledger.Emails.SignInCode/Code.txt"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_already_where_one_goes_refuses_it_all_even_one_it_would_write_the_same()
    {
        await New("--emails");
        var setup = Read("src/Acme.Ledger.Adapters/EmailRendering.cs");
        Directory.Delete(App, recursive: true);
        await New();
        await File.WriteAllTextAsync(At("src/Acme.Ledger.Adapters/EmailRendering.cs"), setup, Ct);
        await RefusedAndNothingWritten("src/Acme.Ledger.Adapters/EmailRendering.cs is already there");

        File.Delete(At("src/Acme.Ledger.Adapters/EmailRendering.cs"));
        await File.WriteAllTextAsync(At("tests/Acme.Ledger.UnitTests/Emails"), "a file where its directory goes", Ct);
        await RefusedAndNothingWritten("nothing was written. Fix: move it aside.");
    }

    [Fact]
    public async Task Mailboat_pinned_at_another_version_is_refused_since_the_snapshots_are_this_ones()
    {
        await New();
        var central = Read("Directory.Packages.props");
        await File.WriteAllTextAsync(At("Directory.Packages.props"), central.Replace("  </ItemGroup>", "    <PackageVersion Include=\"Mailboat\" Version=\"0.0.9\" />\n  </ItemGroup>", StringComparison.Ordinal), Ct);
        await RefusedAndNothingWritten("Directory.Packages.props has Mailboat at 0.0.9");

        await File.WriteAllTextAsync(At("Directory.Packages.props"), central, Ct);
        await File.WriteAllTextAsync(At(".config/dotnet-tools.json"), """{ "version": 1, "tools": { "mailboat.cli": { "version": "0.0.9", "commands": ["dotnet-mailboat"] } } }""", Ct);
        await RefusedAndNothingWritten(".config/dotnet-tools.json has mailboat.cli at 0.0.9");
    }

    [Theory]
    [InlineData("<PackageVersion Version=\"0.0.9\" Include=\"Mailboat\" />")]
    [InlineData("<PackageVersion Include=\"Mailboat\"><Version>0.0.9</Version></PackageVersion>")]
    public async Task A_pin_is_read_however_its_written(string pin)
    {
        await New();
        await File.WriteAllTextAsync(At("Directory.Packages.props"), Read("Directory.Packages.props").Replace("  </ItemGroup>", $"    {pin}\n  </ItemGroup>", StringComparison.Ordinal), Ct);
        await RefusedAndNothingWritten("Directory.Packages.props has Mailboat at 0.0.9");
    }

    [Fact]
    public async Task A_version_the_test_project_overrides_is_refused()
    {
        await New();
        var tests = "tests/Acme.Ledger.UnitTests/Acme.Ledger.UnitTests.csproj";
        await File.WriteAllTextAsync(At(tests), Read(tests).Replace("    <ProjectReference", "    <PackageReference Include=\"Mailboat.Testing\" VersionOverride=\"0.0.9\" />\n    <ProjectReference", StringComparison.Ordinal), Ct);
        await RefusedAndNothingWritten("has Mailboat.Testing at 0.0.9");
    }

    [Fact]
    public async Task A_file_where_the_tool_manifests_directory_goes_refuses_it_all()
    {
        await New();
        Directory.Delete(At(".config"), recursive: true);
        await File.WriteAllTextAsync(At(".config"), "mine", Ct);
        await RefusedAndNothingWritten(".config/dotnet-tools.json is already there");
    }

    [Fact]
    public async Task New_refuses_a_repository_whose_manifest_pins_another_Mailboat()
    {
        Directory.CreateDirectory(App);
        await File.WriteAllTextAsync(At("dotnet-tools.json"), """{ "version": 1, "tools": { "mailboat.cli": { "version": "0.0.9", "commands": ["dotnet-mailboat"] } } }""", Ct);

        var (code, _, error) = await Run(_dir, "new", "Acme.Ledger", "--emails", "--no-build");

        Assert.Equal(1, code);
        Assert.Contains("it pins mailboat.cli at another version", error, StringComparison.Ordinal);
        Assert.Equal(["dotnet-tools.json"], Directory.EnumerateFileSystemEntries(App).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_app_whose_projects_say_it_all_themselves_gets_a_project_that_does()
    {
        await New();
        File.Delete(At("Directory.Packages.props"));
        File.Delete(At(".config/dotnet-tools.json"));
        await File.WriteAllTextAsync(At("Directory.Build.props"), "<Project />\n", Ct);
        foreach (var project in new[] { "src/Acme.Ledger.Adapters/Acme.Ledger.Adapters.csproj", "tests/Acme.Ledger.UnitTests/Acme.Ledger.UnitTests.csproj" })
        {
            await File.WriteAllTextAsync(At(project), Read(project)
                .Replace("  <ItemGroup>\n    <ProjectReference", "  <ItemGroup>\n    <PackageReference Include=\"Levee\" Version=\"0.30.0\" />\n    <ProjectReference", StringComparison.Ordinal)
                .Replace("    <LeveeRole>", "    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>disable</ImplicitUsings>\n    <LeveeRole>", StringComparison.Ordinal), Ct);
        }

        var (code, _, error) = await Run(App, "generate", "emails");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal($"""
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>disable</ImplicitUsings>
                <RootNamespace>Acme.Ledger.Emails</RootNamespace>
                <LeveeRole>Infrastructure</LeveeRole>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Levee" Version="0.30.0" />
                <PackageReference Include="Mailboat" Version="{GenerateEmails.MailboatVersion}" />
              </ItemGroup>
            </Project>

            """.ReplaceLineEndings("\n"), Read("src/Acme.Ledger.Emails/Acme.Ledger.Emails.csproj"));
        Assert.Contains($"<PackageReference Include=\"Mailboat.Testing\" Version=\"{GenerateEmails.MailboatVersion}\" />", Read("tests/Acme.Ledger.UnitTests/Acme.Ledger.UnitTests.csproj"), StringComparison.Ordinal);
        Assert.Contains("\"mailboat.cli\"", Read(".config/dotnet-tools.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tests_with_versions_of_their_own_are_pinned_where_theirs_are()
    {
        await New();
        File.Copy(At("Directory.Packages.props"), At("tests/Directory.Packages.props"));

        Assert.Equal(0, (await Run(App, "generate", "emails")).Code);

        Assert.Contains("\"Mailboat.Testing\"", Read("tests/Directory.Packages.props"), StringComparison.Ordinal);
        Assert.DoesNotContain("\"Mailboat.Testing\"", Read("Directory.Packages.props"), StringComparison.Ordinal);
        Assert.Contains("\"Mailboat\"", Read("Directory.Packages.props"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Of_several_unit_test_projects_the_apps_own_is_taken_and_without_it_which_is_asked()
    {
        await New();
        Directory.CreateDirectory(At("tests/Acme.Ledger.Rules"));
        File.Copy(At("tests/Acme.Ledger.UnitTests/Acme.Ledger.UnitTests.csproj"), At("tests/Acme.Ledger.Rules/Acme.Ledger.Rules.csproj"));
        Directory.CreateDirectory(At("tests/Acme.Ledger.Maths"));
        File.Copy(At("tests/Acme.Ledger.UnitTests/Acme.Ledger.UnitTests.csproj"), At("tests/Acme.Ledger.Maths/Acme.Ledger.Maths.csproj"));
        var solution = Read("Acme.Ledger.slnx");
        var own = "    <Project Path=\"tests/Acme.Ledger.UnitTests/Acme.Ledger.UnitTests.csproj\" />\n";
        var others = "    <Project Path=\"tests/Acme.Ledger.Rules/Acme.Ledger.Rules.csproj\" />\n    <Project Path=\"tests/Acme.Ledger.Maths/Acme.Ledger.Maths.csproj\" />\n";
        await File.WriteAllTextAsync(At("Acme.Ledger.slnx"), solution.Replace(own, others, StringComparison.Ordinal), Ct);
        await RefusedAndNothingWritten("The app has 2 UnitTest projects");

        await File.WriteAllTextAsync(At("Acme.Ledger.slnx"), solution.Replace(own, own + others, StringComparison.Ordinal), Ct);
        Assert.Equal(0, (await Run(App, "generate", "emails")).Code);
        Assert.True(File.Exists(At("tests/Acme.Ledger.UnitTests/Emails/EmailTests.cs")));
    }
}
