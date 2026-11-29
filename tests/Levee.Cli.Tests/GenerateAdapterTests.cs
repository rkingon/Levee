using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee generate adapter</c> over an app whose Application is compiled here with Levee's generator, where its
/// build would put it, and read as the command reads it (<c>--no-build</c>): what it writes, and what it refuses before
/// writing anything. ScaffoldAdapterTests builds and runs what it writes.
/// </summary>
public sealed class GenerateAdapterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-adapter-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Prices = """
        using Levee;

        namespace App.Application;

        public sealed record Zip3(string Value);

        public sealed record HomePrice(decimal Median);

        [Port(SelectedBy = "Providers:HomePrices")]
        public interface IHomePrices
        {
            Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct);
        }
        """;

    private static readonly string[] Generate = ["generate", "adapter", "AcmePrices", "--port", "IHomePrices", "--transport", "http", "--acts", "reads", "--no-build"];

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(args, output, error, _dir);
        return (code, output.ToString(), error.ToString());
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_dir, path));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, path))!);
        File.WriteAllText(Path.Combine(_dir, path), text);
    }

    private static string Project(string role, params string[] references) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <LeveeRole>{role}</LeveeRole>
          </PropertyGroup>
          <ItemGroup>
        {string.Concat(references.Select(r => $"    <ProjectReference Include=\"{r}\" />\n"))}    <PackageReference Include="Levee.EntityFrameworkCore" />
          </ItemGroup>
        </Project>

        """;

    /// <summary>The scaffold's shape: an Application declaring <paramref name="port"/>, built; an Adapter project; a Host; a Test project.</summary>
    private void App(string port = Prices, params string[] adapters)
    {
        Write("App.slnx", "<Solution />\n");
        Write("Directory.Packages.props", """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Levee" Version="9.9.9" />
                <PackageVersion Include="Levee.EntityFrameworkCore" Version="9.9.9" />
              </ItemGroup>
            </Project>

            """);
        Write("src/App.Application/App.Application.csproj", Project("Application"));
        using (var build = new Generated())
        {
            build.Compile("Application", "App.Application", [.. Generated.Framework(Generated.Runtime), .. build.Levee()], Generated.Usings, port);
            var bin = Path.Combine(_dir, "src", "App.Application", "bin", "Debug", "net10.0");
            Directory.CreateDirectory(bin);
            foreach (var dll in Directory.GetFiles(build.Directory, "*.dll"))
            {
                File.Copy(dll, Path.Combine(bin, Path.GetFileName(dll)), overwrite: true);
            }
        }
        foreach (var adapter in adapters.DefaultIfEmpty("App.Adapters"))
        {
            Write($"src/{adapter}/{adapter}.csproj", Project("Adapter", "../App.Application/App.Application.csproj"));
        }
        Write("src/App.Host/App.Host.csproj", Project("Host", "../App.Adapters/App.Adapters.csproj"));
        Write("src/App.Host/Program.cs", """
            using Levee.Generated;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Build().Run();

            """);
        Write("src/App.Host/appsettings.json", "{\n  \"Logging\": {}\n}\n");
        Write("tests/App.Tests/App.Tests.csproj", Project("Test", "../../src/App.Application/App.Application.csproj"));
    }

    private string[] Files() => [.. Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        .Select(f => $"{f}:{File.ReadAllText(f)}")
        .Order(StringComparer.Ordinal)];

    [Fact]
    public async Task The_preview_shows_the_diff_of_every_file_and_writes_nothing()
    {
        App();
        var before = Files();

        var (code, output, error) = await Run(Generate);

        Assert.Equal((0, ""), (code, error));
        Assert.Equal(before, Files());
        foreach (var shown in new[]
        {
            "--- /dev/null\n+++ b/src/App.Adapters/AcmePrices.cs\n@@ -0,0 +1,",
            "+[Provider(\"acme_prices\")]\n+internal sealed class AcmePricesApi(ProviderClient<AcmePricesApi> acmePrices)",
            "+    [ProviderAction(\"find\", Acts.Reads)]\n+    public Task<Result<AcmePricesFindResponse>> FindAsync(CancellationToken ct) =>",
            "+[Adapter(\"acme_prices\")]\n+internal sealed class AcmePricesHomePrices(AcmePricesApi acmePrices) : IHomePrices",
            "+    public async Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct) =>",
            "+            Error.Unavailable(LeveeErrors.NotImplemented, \"AcmePrices's answer isn't mapped into HomePrice yet.\"));",
            "+++ b/tests/App.Tests/AcmePricesTests.cs",
            "+            [\"Providers:HomePrices\"] = \"acme_prices\",",
            // An edit is shown in context, as a unified diff.
            "--- a/src/App.Adapters/App.Adapters.csproj\n+++ b/src/App.Adapters/App.Adapters.csproj\n@@ -6,5 +6,6 @@\n   <ItemGroup>\n     <ProjectReference Include=\"../App.Application/App.Application.csproj\" />\n     <PackageReference Include=\"Levee.EntityFrameworkCore\" />\n+    <PackageReference Include=\"Levee.Http\" />\n   </ItemGroup>\n </Project>",
            "     <PackageVersion Include=\"Levee\" Version=\"9.9.9\" />\n+    <PackageVersion Include=\"Levee.Http\" Version=\"9.9.9\" />",
            "+    <ProjectReference Include=\"../../src/App.Adapters/App.Adapters.csproj\" />",
            " builder.Services.AddLeveeOperations(builder.Configuration);\n+builder.Services.AddAcmePrices(builder.Configuration);",
            "+using App.Adapters;\n using Levee.Generated;",
            "+  \"Providers\": {\n+    \"HomePrices\": \"acme_prices\"\n+  }",
            "Nothing was written: run it again with --write to write it.",
        })
        {
            Assert.Contains(shown, output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Written_it_wires_the_adapter_once_and_a_rerun_keeps_every_edit()
    {
        App();

        var (code, output, _) = await Run([.. Generate, "--write"]);

        Assert.Equal(0, code);
        Assert.Contains("  create  src/App.Adapters/AcmePrices.cs", output, StringComparison.Ordinal);
        Assert.Contains("  update  src/App.Host/Program.cs", output, StringComparison.Ordinal);
        Assert.DoesNotContain("+++", output, StringComparison.Ordinal);
        Assert.Contains("\"HomePrices\": \"acme_prices\"", Read("src/App.Host/appsettings.json"), StringComparison.Ordinal);

        Write("src/App.Adapters/AcmePrices.cs", "// mapped");
        var wired = Files();
        var (again, rerun, _) = await Run([.. Generate, "--write"]);

        Assert.Equal(0, again);
        Assert.Equal(wired, Files());
        Assert.Contains("  keep    src/App.Adapters/AcmePrices.cs (it isn't what this writes: an edit is never overwritten)", rerun, StringComparison.Ordinal);
        Assert.DoesNotContain("  create  ", rerun, StringComparison.Ordinal);
        Assert.DoesNotContain("  update  ", rerun, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Read("src/App.Host/Program.cs"), "AddAcmePrices"));

        // What was deleted is written again; what's there is still kept.
        File.Delete(Path.Combine(_dir, "tests", "App.Tests", "AcmePricesTests.cs"));
        var (_, restored, _) = await Run([.. Generate, "--write"]);
        Assert.Contains("  create  tests/App.Tests/AcmePricesTests.cs", restored, StringComparison.Ordinal);
        Assert.Equal("// mapped", Read("src/App.Adapters/AcmePrices.cs"));
    }

    [Fact]
    public async Task An_ambiguous_destination_is_named_before_anything_is_written()
    {
        App(Prices, "App.Adapters", "App.Vendors");
        var before = Files();

        var (code, _, error) = await Run([.. Generate, "--write"]);

        Assert.Equal(1, code);
        Assert.Contains("Which is the Adapter project it's written in? The app has 2 Adapter projects: src/App.Adapters/App.Adapters.csproj, src/App.Vendors/App.Vendors.csproj. "
            + "Fix: name it (--project App.Adapters); nothing was written.", error, StringComparison.Ordinal);
        Assert.Equal(before, Files());

        var (named, output, _) = await Run([.. Generate, "--project", "App.Vendors"]);
        Assert.Equal(0, named);
        Assert.Contains("+++ b/src/App.Vendors/AcmePrices.cs", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_named_in_two_namespaces_is_named_in_full()
    {
        App("""
            using Levee;

            namespace App.Application
            {
                [Port(SelectedBy = "Providers:HomePrices")]
                public interface IHomePrices { Task<Result<decimal>> FindAsync(CancellationToken ct); }
            }

            namespace App.Application.Rentals
            {
                [Port(SelectedBy = "Providers:Rents")]
                public interface IHomePrices { Task<Result<int>> RentAsync(CancellationToken ct); }
            }
            """);

        var (code, _, error) = await Run(Generate);

        Assert.Equal(1, code);
        Assert.Contains("2 ports are named IHomePrices: App.Application.IHomePrices, App.Application.Rentals.IHomePrices. Fix: name one by its full name", error, StringComparison.Ordinal);
        var (full, output, _) = await Run([.. Generate.Select(a => a == "IHomePrices" ? "App.Application.Rentals.IHomePrices" : a)]);
        Assert.Equal(0, full);
        Assert.Contains("+    public async Task<Result<int>> RentAsync(CancellationToken ct) =>", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--acts", "by-key", "--acts is reads")]
    [InlineData("--transport", "grpc", "--transport is http")]
    [InlineData("--port", "IMissing", "No Application project declares a port named IMissing")]
    [InlineData("--port", "IPlain", "App.Application.IPlain isn't a port")]
    [InlineData("--port", "ICounts", "ICounts.CountAsync answers Task<Int32>, and a vendor can fail")]
    [InlineData("--port", "IClock", "IClock.Now isn't a method an adapter answers from a vendor")]
    [InlineData("--port", "ISingle", "ISingle has exactly one adapter, Embedded")]
    public async Task What_it_cant_scaffold_is_refused_with_its_fix_and_nothing_written(string option, string value, string refusal)
    {
        App(Prices + """

            public interface IPlain { Task<Result<int>> CountAsync(CancellationToken ct); }

            [Port(SelectedBy = "Providers:Counts")]
            public interface ICounts { Task<int> CountAsync(CancellationToken ct); }

            [Port(SelectedBy = "Providers:Clock")]
            public interface IClock { DateTimeOffset Now { get; } }

            [Port]
            public interface ISingle { Task<Result<int>> CountAsync(CancellationToken ct); }
            """);
        Write("src/App.Adapters/Embedded.cs", "internal sealed class Embedded : App.Application.ISingle { }");
        var before = Files();
        var args = Generate.ToList();
        args[args.IndexOf(option) + 1] = value;

        var (code, _, error) = await Run([.. args, "--write"]);

        Assert.Equal(1, code);
        Assert.Contains(refusal, error, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task A_port_with_one_adapter_and_none_yet_gets_an_unnamed_one_and_a_set_a_named_one()
    {
        App(Prices + """

            [Port]
            public interface ISingle { Task<Result<int>> CountAsync(CancellationToken ct); }

            [Port(Many = true)]
            public interface IFeeds { ValueTask<Result<int>> CountAsync(CancellationToken ct); }
            """);

        var (_, single, _) = await Run([.. Generate.Select(a => a == "IHomePrices" ? "ISingle" : a)]);
        var (_, set, _) = await Run([.. Generate.Select(a => a == "IHomePrices" ? "IFeeds" : a)]);

        Assert.Contains("+internal sealed class AcmePricesSingle(AcmePricesApi acmePrices) : ISingle", single, StringComparison.Ordinal);
        Assert.DoesNotContain("[Adapter(", single, StringComparison.Ordinal);
        Assert.DoesNotContain("appsettings.json", single, StringComparison.Ordinal);
        Assert.Contains("+[Adapter(\"acme_prices\")]\n+internal sealed class AcmePricesFeeds", set, StringComparison.Ordinal);
        Assert.Contains("+    public async ValueTask<Result<int>> CountAsync(CancellationToken ct) =>", set, StringComparison.Ordinal);
        Assert.Contains("+        return await ask(scope.ServiceProvider.GetRequiredService<IAdapters<IFeeds>>().Get(\"acme_prices\"));", set, StringComparison.Ordinal);
        Assert.Contains("+        var answered = await AskAsync(port => port.CountAsync(Ct).AsTask());", set, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_setting_that_names_another_adapter_or_a_port_with_a_default_is_left_as_it_is()
    {
        App(Prices.Replace("SelectedBy = \"Providers:HomePrices\"", "SelectedBy = \"Providers:HomePrices\", Default = \"none\"", StringComparison.Ordinal));
        var (_, defaulted, _) = await Run(Generate);
        App();
        Write("src/App.Host/appsettings.json", "{ \"Providers\": { \"HomePrices\": \"s3\" } }\n");
        var (_, chosen, _) = await Run(Generate);

        Assert.Contains("  - Providers:HomePrices is unset, so none serves: set it to acme_prices where acme_prices is to.", defaulted, StringComparison.Ordinal);
        Assert.DoesNotContain("appsettings.json", defaulted.Split("Left for you")[0], StringComparison.Ordinal);
        Assert.Contains("  - Providers:HomePrices chooses 's3' in appsettings.json: set it to acme_prices where acme_prices is to serve.", chosen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_ports_signatures_are_written_as_declared()
    {
        App("""
            using Levee;

            namespace App.Application
            {
                public sealed record Error(string Why);

                [Port(SelectedBy = "Providers:Quotes")]
                public interface IQuotes
                {
                    Task<Result<IReadOnlyList<(string Part, decimal? Price)>>> QuoteAsync(string[] parts, string? note, int? limit, Error @event, CancellationToken ct);

                    ValueTask<Result<Dictionary<string, Error?>?>> CheckAsync(Uri at);
                }
            }
            """);

        var (code, output, error) = await Run(Generate.Select(a => a == "IHomePrices" ? "IQuotes" : a).ToArray());

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("+    public async Task<Result<IReadOnlyList<(string Part, decimal? Price)>>> QuoteAsync(string[] parts, string? note, int? limit, global::App.Application.Error @event, CancellationToken ct) =>",
            output, StringComparison.Ordinal);
        Assert.Contains("+        (await acmePrices.QuoteAsync(ct)).Bind<IReadOnlyList<(string Part, decimal? Price)>>(answer =>", output, StringComparison.Ordinal);
        // No token to hand on: the call can't be cancelled from here.
        Assert.Contains("+    public async ValueTask<Result<Dictionary<string, global::App.Application.Error?>?>> CheckAsync(Uri at) =>\n+        (await acmePrices.CheckAsync(CancellationToken.None))",
            output, StringComparison.Ordinal);
        Assert.Contains("+        var answered = await AskAsync(port => port.QuoteAsync(default!, default!, default!, default!, Ct));", output, StringComparison.Ordinal);
        // The port's namespace has an Error of its own, so Levee's is written in full.
        Assert.Contains("+            global::Levee.Error.Unavailable(LeveeErrors.NotImplemented,", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a\nb\nc\n", "a\nB\nc\n", "@@ -1,3 +1,3 @@\n a\n-b\n+B\n c")]
    [InlineData("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12\n", "1\n2\nX\n3\n4\n5\n6\n7\n8\n9\n10\n11\nY\n12\n", "@@ -1,5 +1,6 @@\n 1\n 2\n+X\n 3\n 4\n 5\n@@ -9,4 +10,5 @@\n 9\n 10\n 11\n+Y\n 12")]
    public void A_change_is_shown_in_hunks_with_their_context(string before, string after, string hunks)
    {
        Assert.Equal($"--- a/f\n+++ b/f\n{hunks}", string.Join("\n", GenerateAdapter.UnifiedDiff("f", before, after)));
    }
}
