namespace Levee.Cli.Tests;

/// <summary>
/// The scaffold built through a symlinked path (macOS's <c>/tmp</c>, a checkout under a linked directory) as through its real
/// one: its <c>.editorconfig</c> applies either way, so a migration as <c>dotnet ef</c> writes it (a block namespace, an array
/// argument) is still generated code to the build. On Levee's packages packed from this build.
/// </summary>
public sealed class ScaffoldSymlinkTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-symlink-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal const int Timeout = 30 * 60_000;

    internal static Steps Plan() => new(Timeout, ("pack", TimeSpan.FromMinutes(4)), ("build at its path", TimeSpan.FromMinutes(10)),
        ("build through the link", TimeSpan.FromMinutes(4)), ("build outside migrations", TimeSpan.FromMinutes(4)));

    private readonly Steps _steps = Plan();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task Edit(string path, string from, string to)
    {
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains(from, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), Ct);
    }

    [Fact(Timeout = Timeout)]
    public async Task A_migration_builds_as_generated_code_through_a_symlinked_path_and_its_real_one()
    {
        var link = Path.Combine(_dir, "linked");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_dir, "probe"), _dir);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip($"This machine makes no symbolic link here: {e.Message}");
        }
        var (packages, version) = await LeveePackages.PackedAsync(_steps.Next("pack"), Ct);
        using (var said = new StringWriter())
        {
            Assert.True(await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--package-source", packages, "--no-build"], said, said, _dir, ct: Ct) == 0,
                said.ToString());
        }
        var app = Path.Combine(_dir, "Acme.Billing");
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var restored = new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") };
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);
        // dotnet ef's own style, which the scaffold's warnings as errors refuse anywhere but a migration.
        static string Written(string where) => $$"""
            #nullable disable

            namespace Acme.Billing.Adapters.{{where}}
            {
                public static class Notes
                {
                    public static int Columns(string[] columns) => columns.Length;

                    public static int Index() => Columns(new[] { "tenant", "number" });
                }
            }

            """;
        var adapters = Path.Combine(app, "src", "Acme.Billing.Adapters");
        await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(adapters, "Migrations")).FullName, "20261219000000_Notes.cs"), Written("Migrations"), Ct);

        var real = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", .. Child.NoBuildServers],
            _steps.Next("build at its path"), Ct, restored);
        Assert.True(real.Code == 0, real.Output);

        // The project given by a path through a link and compiled again, alone: MSBuild names the .editorconfig by that path,
        // and the compiler's own directory is the real one. (A whole solution through a link is the SDK's to refuse: it builds
        // a project referenced under both spellings twice.)
        Directory.CreateSymbolicLink(link, app);
        Task<(int Code, string Output)> Linked(string step) => Processes.DotnetAsync(_dir, ["build", Path.Combine(link, "src", "Acme.Billing.Adapters", "Acme.Billing.Adapters.csproj"),
            "-c", Configuration, "-nologo", "-v:q", "--no-incremental", "-p:BuildProjectReferences=false", .. Child.NoBuildServers], _steps.Next(step), Ct, restored);
        var linked = await Linked("build through the link");
        Assert.True(linked.Code == 0, linked.Output);

        // The same code anywhere else is the app's, and refused there: the build ran the rules the migration was spared.
        await File.WriteAllTextAsync(Path.Combine(adapters, "Notes.cs"), Written("Notes"), Ct);
        var outside = await Linked("build outside migrations");
        Assert.NotEqual(0, outside.Code);
        Assert.Contains("Notes.cs(", outside.Output, StringComparison.Ordinal);
        Assert.Contains("CA1861", outside.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("20261219000000_Notes.cs(", outside.Output, StringComparison.Ordinal);
    }
}
