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

        public sealed record ShippingRate(decimal Cost);

        [Port(SelectedBy = "Providers:ShippingRates")]
        public interface IShippingRates
        {
            Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct);
        }
        """;

    private static readonly string[] Generate = ["generate", "adapter", "AcmeRates", "--port", "IShippingRates", "--transport", "http", "--acts", "reads", "--no-build"];

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(args, output, error, _dir);
        return (code, output.ToString(), error.ToString());
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_dir, path));

    /// <summary>A file of the app's; a project, listed in its solution too, as the app's projects are.</summary>
    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, path))!);
        File.WriteAllText(Path.Combine(_dir, path), text);
        var solution = Path.Combine(_dir, "App.slnx");
        if (path.EndsWith(".csproj", StringComparison.Ordinal) && File.Exists(solution))
        {
            var listed = File.ReadAllText(solution).Replace("<Solution />", "<Solution></Solution>", StringComparison.Ordinal);
            File.WriteAllText(solution, listed.Replace("</Solution>", $"<Project Path=\"{path}\" /></Solution>", StringComparison.Ordinal));
        }
    }

    private static string Project(string role, params string[] references) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <LeveeRole>{role}</LeveeRole>
          </PropertyGroup>
          <ItemGroup>
        {string.Concat(references.Select(r => $"    <ProjectReference Include=\"{r}\" />\n"))}    <PackageReference Include="{(role == "PipelineTest" ? "xunit.v3" : "Levee.EntityFrameworkCore")}" />
          </ItemGroup>
        </Project>

        """;

    private string _port = Prices;

    /// <summary>
    /// The Application and every Adapter project compiled with Levee's generator where their builds would put them, as the
    /// command reads them (--no-build): an Adapter project from its sources as they stand, a scaffolded adapter's included.
    /// </summary>
    private void Build()
    {
        string Bin(string project) => Path.Combine(Path.GetDirectoryName(project)!, "bin", "Debug", "net10.0");
        void Emit(Generated build, string bin)
        {
            Directory.CreateDirectory(bin);
            foreach (var dll in Directory.GetFiles(build.Directory, "*.dll"))
            {
                File.Copy(dll, Path.Combine(bin, Path.GetFileName(dll)), overwrite: true);
            }
        }
        string application;
        using (var build = new Generated())
        {
            build.Compile("Application", "App.Application", [.. Generated.Framework(Generated.Runtime), .. build.Levee()], Generated.Usings, _port);
            var bin = Bin(Path.Combine(_dir, "src", "App.Application", "App.Application.csproj"));
            Emit(build, bin);
            application = Path.Combine(bin, "App.Application.dll");
        }
        // What Levee.Http brings, as NuGet would, from beside the tests.
        var http = Directory.GetFiles(AppContext.BaseDirectory, "*.dll")
            .Where(f => Path.GetFileName(f) is var n && (n == "Levee.Http.dll" || n.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) || n.StartsWith("Polly", StringComparison.Ordinal)))
            .ToList();
        // The tool references ASP.NET Core's shared framework, which then serves Microsoft.Extensions.* instead of the output.
        var shared = Path.GetDirectoryName(typeof(Microsoft.Extensions.DependencyInjection.IHttpClientBuilder).Assembly.Location)!;
        http.AddRange(Directory.GetFiles(shared, "Microsoft.Extensions.*.dll").Where(f => !http.Any(h => Path.GetFileName(h) == Path.GetFileName(f))));
        foreach (var project in Directory.GetFiles(_dir, "*.csproj", SearchOption.AllDirectories).Where(p => File.ReadAllText(p).Contains("<LeveeRole>Adapter</LeveeRole>", StringComparison.Ordinal)))
        {
            using var build = new Generated();
            var sources = Directory.GetFiles(Path.GetDirectoryName(project)!, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(File.ReadAllText);
            build.Compile("Adapter", Path.GetFileNameWithoutExtension(project),
                [.. Generated.Framework(Generated.Runtime), .. build.Levee(), MetadataReference.CreateFromFile(application), .. http.Select(f => MetadataReference.CreateFromFile(f))],
                [Generated.Usings + " global using System.Net.Http; global using System.Linq; global using System.IO;", .. sources]);
            foreach (var dll in http)
            {
                File.Copy(dll, Path.Combine(build.Directory, Path.GetFileName(dll)), overwrite: true);
            }
            File.Copy(application, Path.Combine(build.Directory, "App.Application.dll"), overwrite: true);
            Emit(build, Bin(project));
        }
    }

    /// <summary>The scaffold's shape: an Application declaring <paramref name="port"/>; an Adapter project; a Host; a Test project; all built.</summary>
    private void App(string port = Prices, params string[] adapters)
    {
        _port = port;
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
        Write("tests/App.Tests/App.Tests.csproj", Project("PipelineTest", "../../src/App.Application/App.Application.csproj"));
        Build();
    }

    private string[] Files() => [.. Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        .Select(f => $"{f}:{File.ReadAllText(f)}")
        .Order(StringComparer.Ordinal)];

    private static string[] For(string port, string vendor = "AcmeRates") =>
        [.. Generate.Select(a => a == "IShippingRates" ? port : a == "AcmeRates" ? vendor : a)];

    [Fact]
    public async Task The_adapter_comes_with_its_providers_stand_in_answering_what_was_recorded()
    {
        App();

        var (code, _, error) = await Run([.. Generate, "--write"]);

        Assert.True(code == 0, error);
        var adapter = Read("src/App.Adapters/AcmeRates.cs");
        Assert.Contains("""
            [StandIn(typeof(AcmeRatesApi))]
            internal sealed class AcmeRatesStandIn : IAcmeRatesApiStandIn
            {
                public StandInAnswer<AcmeRatesFindResponse> Find(StandInRequest request) => Vendor.Recorded();
            }
            """, adapter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_once_actions_stand_in_answers_whether_it_landed_as_absent()
    {
        App(Prices + """

            [Port(SelectedBy = "Providers:Charges")]
            public interface ICharges { Task<Result<ShippingRate>> ChargeAsync(decimal amount, [SendId] string sendId, CancellationToken ct); }
            """);

        var (code, output, error) = await Run([.. For("ICharges", "AcmePay").Select(a => a == "reads" ? "once" : a), "--write"]);

        Assert.True(code == 0, output + error);
        Assert.Contains("""
            internal sealed class AcmePayStandIn : IAcmePayApiStandIn
            {
                public StandInAnswer<AcmePayChargeResponse> Charge(StandInRequest request) => Vendor.Recorded();

                public StandInAnswer ChargeLanded(StandInRequest request) => Vendor.NotFound();
            }
            """, Read("src/App.Adapters/AcmePay.cs"), StringComparison.Ordinal);
    }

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
            "--- /dev/null\n+++ b/src/App.Adapters/AcmeRates.cs\n@@ -0,0 +1,",
            "+[Provider(\"acme_rates\")]\n+internal sealed class AcmeRatesApi(ProviderClient<AcmeRatesApi> acmeRates)",
            "+    [ProviderAction(\"find\", Acts.Reads)]\n+    public Task<Result<AcmeRatesFindResponse>> FindAsync(CancellationToken ct) =>",
            "+[Adapter(\"acme_rates\")]\n+internal sealed class AcmeRatesShippingRates(AcmeRatesApi acmeRates) : IShippingRates",
            "+    public async Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>",
            "+            Error.Unavailable(LeveeErrors.NotImplemented, \"AcmeRates's answer isn't mapped into ShippingRate yet.\"));",
            // Its address is a settings record, checked as the Host starts, and asked for only where the port chose it.
            "+[Settings(\"AcmeRates\", Adapter = typeof(AcmeRatesShippingRates))]\n+internal sealed record AcmeRatesSettings(Uri Url);",
            // Its key a record of its own, the provider's alone, under the same section: none asked for where Development stands it in.
            "+[Settings(\"AcmeRates\", KeyOf = typeof(AcmeRatesApi), Adapter = typeof(AcmeRatesShippingRates))]\n+internal sealed partial record AcmeRatesKey([property: Secret] string Key);",
            // Registered by the project's own generated registration, wherever the app composes: nothing calls it by hand.
            "+internal static class AcmeRatesSetup\n",
            "+    [AdapterSetup]\n+    internal static void AddAcmeRates(IServiceCollection services, IConfiguration? configuration)",
            "+        services.AddLeveeProvider<AcmeRatesApi, AcmeRatesSettings>(settings => settings.Url, options => configuration?.GetSection(\"AcmeRates:Calls\").Bind(options))\n"
                + "+            .AddLeveeKey(ProviderKey.Bearer<AcmeRatesKey>(key => key.Key));",
            // The Test project imports nothing for every file, so the test imports xUnit itself.
            "+using Xunit;\n",
            "+++ b/tests/App.Tests/AcmeRatesTests.cs",
            "+            [\"Providers:ShippingRates\"] = \"acme_rates\",",
            // Composed on a line of its own, so the build reads the wire as made from a ServiceCollection (LEVEE127).
            "+        var services = new ServiceCollection().AddLogging();\n",
            "+        services.AddLeveeOperations(configuration);\n",
            // The vendor's wire is faked for its provider alone, by Levee.Testing, which the Test project is given.
            "+        _wire = services.AddLeveeVendorWire(\"acme_rates\");\n",
            "+        var sent = Assert.Single(_wire.Sent);\n+        Assert.Equal((HttpMethod.Get, \"find\"), (sent.Method, sent.Path));\n+        Assert.True(sent.Carries(\"Authorization\", \"Bearer key-1\"));",
            "+    <PackageReference Include=\"Levee.Testing\" />",
            // The value the vendor's answer means is the test's to hold, and it's red until it's written.
            "+        ShippingRate expected = Unwritten<ShippingRate>(\"the ShippingRate AcmeRates's answer above means\");",
            "+        Assert.Equal(expected, answered.Value);",
            // An edit is shown in context, as a unified diff.
            "--- a/src/App.Adapters/App.Adapters.csproj\n+++ b/src/App.Adapters/App.Adapters.csproj\n@@ -6,5 +6,6 @@\n   <ItemGroup>\n     <ProjectReference Include=\"../App.Application/App.Application.csproj\" />\n     <PackageReference Include=\"Levee.EntityFrameworkCore\" />\n+    <PackageReference Include=\"Levee.Http\" />\n   </ItemGroup>\n </Project>",
            // In order among Levee's packages, each a run adds.
            "     <PackageVersion Include=\"Levee.EntityFrameworkCore\" Version=\"9.9.9\" />\n+    <PackageVersion Include=\"Levee.Http\" Version=\"9.9.9\" />\n+    <PackageVersion Include=\"Levee.Testing\" Version=\"9.9.9\" />",
            "+    <ProjectReference Include=\"../../src/App.Adapters/App.Adapters.csproj\" />",
            "+  \"Providers\": {\n+    \"ShippingRates\": \"acme_rates\"\n+  }",
            "Nothing was written: run it again with --write to write it.",
        })
        {
            Assert.Contains(shown, output, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Program.cs", output, StringComparison.Ordinal);
        Assert.DoesNotContain(".AddAcmeRates(", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Written_it_selects_the_adapter_once_and_a_rerun_keeps_every_edit()
    {
        App();

        var (code, output, _) = await Run([.. Generate, "--write"]);

        Assert.Equal(0, code);
        Assert.Contains("  create  src/App.Adapters/AcmeRates.cs", output, StringComparison.Ordinal);
        Assert.Contains("  update  src/App.Host/appsettings.json", output, StringComparison.Ordinal);
        Assert.DoesNotContain("+++", output, StringComparison.Ordinal);
        Assert.Contains("\"ShippingRates\": \"acme_rates\"", Read("src/App.Host/appsettings.json"), StringComparison.Ordinal);

        Write("src/App.Adapters/AcmeRates.cs", Read("src/App.Adapters/AcmeRates.cs") + "// mapped\n");
        Build();
        var wired = Files();
        var (again, rerun, _) = await Run([.. Generate, "--write"]);

        Assert.Equal(0, again);
        Assert.Equal(wired, Files());
        Assert.Contains("  keep    src/App.Adapters/AcmeRates.cs (it isn't what this writes: an edit is never overwritten)", rerun, StringComparison.Ordinal);
        Assert.DoesNotContain("  create  ", rerun, StringComparison.Ordinal);
        Assert.DoesNotContain("  update  ", rerun, StringComparison.Ordinal);

        // What was deleted is written again; what's there is still kept.
        File.Delete(Path.Combine(_dir, "tests", "App.Tests", "AcmeRatesTests.cs"));
        var (_, restored, _) = await Run([.. Generate, "--write"]);
        Assert.Contains("  create  tests/App.Tests/AcmeRatesTests.cs", restored, StringComparison.Ordinal);
        Assert.EndsWith("// mapped\n", Read("src/App.Adapters/AcmeRates.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_billed_vendors_test_asserts_what_Levee_recorded_of_its_send()
    {
        App();

        var (code, output, _) = await Run([.. Generate, "--billed", "--write"]);

        Assert.Equal(0, code);
        Assert.Contains("Acts.Reads, Billed = true)]", Read("src/App.Adapters/AcmeRates.cs"), StringComparison.Ordinal);
        var test = Read("tests/App.Tests/AcmeRatesTests.cs");
        Assert.Contains("using Levee.Testing;", test, StringComparison.Ordinal);
        Assert.Contains("_billed = services.AddLeveeBilledSendRecorder();", test, StringComparison.Ordinal);
        Assert.Contains("Assert.Equal(BilledOutcome.Answered, Assert.Single(_billed.Sends).Outcome);", test, StringComparison.Ordinal);
        Assert.Contains("\"Levee.Testing\"", Read("tests/App.Tests/App.Tests.csproj"), StringComparison.Ordinal);
        Assert.Contains("  update  tests/App.Tests/App.Tests.csproj", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_billed_keyed_action_is_keyed_on_the_ports_send_id_and_its_test_asserts_the_key_and_the_record()
    {
        App(Prices + """

            [Port(SelectedBy = "Providers:Charges")]
            public interface ICharges { Task<Result<ShippingRate>> ChargeAsync(decimal amount, [SendId] string sendId, CancellationToken ct); }
            """);

        var (code, output, _) = await Run([.. For("ICharges", "AcmePay").Select(a => a == "reads" ? "bykey" : a), "--billed", "--write"]);

        Assert.Equal(0, code);
        var adapter = Read("src/App.Adapters/AcmePay.cs");
        Assert.Contains("""
                [ProviderAction("charge", Acts.ByKey, Billed = true)]
                public Task<Result<AcmePayChargeResponse>> ChargeAsync([SendId] string sendId, CancellationToken ct) =>
                    acmePay.SendAsync<AcmePayChargeResponse>(ProviderRequest.Post("charge").WithIdempotencyKey(sendId), ct);
            """, adapter, StringComparison.Ordinal);
        Assert.Contains("(await acmePay.ChargeAsync(sendId, ct))", adapter, StringComparison.Ordinal);
        // Marked where it's passed on too, as every method that carries the send id is.
        Assert.Contains("public async Task<Result<ShippingRate>> ChargeAsync(decimal amount, [SendId] string sendId, CancellationToken ct) =>", adapter, StringComparison.Ordinal);
        var test = Read("tests/App.Tests/AcmePayTests.cs");
        Assert.Contains("_billed = services.AddLeveeBilledSendRecorder();", test, StringComparison.Ordinal);
        Assert.Contains("using var handler = AdapterOperation.Enter();", test, StringComparison.Ordinal);
        Assert.Contains("port.ChargeAsync(default!, sendId, Ct)", test, StringComparison.Ordinal);
        Assert.Contains("Assert.Equal(sendId, sent.SendId);", test, StringComparison.Ordinal);
        Assert.Contains("Assert.Equal(BilledOutcome.Answered, Assert.Single(_billed.Sends).Outcome);", test, StringComparison.Ordinal);
        Assert.Contains("Where AcmePay reads each action's key", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IUnkeyed", "IUnkeyed.SendAsync marks no parameter [SendId], and an Acts.Once action's key is the send id its port's method is handed, "
        + "made by the operation that decides to send (LEVEE130). Fix: mark it on the port, Task<Result<ShippingRate>> SendAsync(Zip3 area, [SendId] string sendId, CancellationToken ct), ")]
    [InlineData("ICounted", "ICounted.SendAsync carries its send id as int, and a key is text: a string or a Guid. Fix: carry it as one ([SendId] string sendId)")]
    public async Task A_once_action_without_a_send_id_its_port_marks_as_text_is_refused_and_nothing_written(string port, string refusal)
    {
        App(Prices + """

            [Port(SelectedBy = "Providers:Unkeyed")]
            public interface IUnkeyed { Task<Result<ShippingRate>> SendAsync(Zip3 area, CancellationToken ct); }

            [Port(SelectedBy = "Providers:Counted")]
            public interface ICounted { Task<Result<ShippingRate>> SendAsync([SendId] int sendId, CancellationToken ct); }
            """);
        var before = Files();

        var (code, _, error) = await Run([.. For(port).Select(a => a == "reads" ? "once" : a), "--write"]);

        Assert.Equal(1, code);
        Assert.Contains(refusal, error, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task A_vendor_named_as_a_field_of_the_test_is_its_vendor_and_no_second_field()
    {
        App();

        var (code, output, _) = await Run([.. For("IShippingRates", "Services"), "--write"]);

        Assert.True(code == 0, output);
        var test = Read("tests/App.Tests/ServicesTests.cs");
        Assert.Single(test.Split('\n'), l => l.TrimStart().StartsWith("private readonly ServiceProvider _services;", StringComparison.Ordinal));
        Assert.Contains("    private readonly VendorWire _wire;\n", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Levee_Testing_referenced_with_its_attributes_in_any_order_isnt_added_again()
    {
        App();
        Write("tests/App.Tests/App.Tests.csproj", Read("tests/App.Tests/App.Tests.csproj")
            .Replace("""<PackageReference Include="xunit.v3" />""", """<PackageReference Include="xunit.v3" /><PackageReference Version="9.9.9" Include="Levee.Testing" />""", StringComparison.Ordinal));

        var (code, output, _) = await Run([.. Generate, "--write"]);

        Assert.True(code == 0, output);
        Assert.Single(Read("tests/App.Tests/App.Tests.csproj").Split('\n'), l => l.Contains("Levee.Testing", StringComparison.Ordinal));
        Assert.DoesNotContain("Levee.Testing", Read("Directory.Packages.props"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rerun_for_a_port_with_one_adapter_takes_its_own_adapter_for_its_own()
    {
        App(Prices + "\n[Port]\npublic interface ISingle { Task<Result<int>> CountAsync(CancellationToken ct); }\n");
        Assert.Equal(0, (await Run([.. For("ISingle"), "--write"])).Code);
        Build();

        var (code, output, error) = await Run([.. For("ISingle"), "--write"]);

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("Nothing", (await Run(For("ISingle"))).Output, StringComparison.Ordinal);
        Assert.DoesNotContain("  keep    ", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_vendor_for_another_port_is_refused_not_taken_for_the_first()
    {
        App(Prices + "\n[Port(SelectedBy = \"Providers:Rates\")]\npublic interface IRates { Task<Result<decimal>> RateAsync(CancellationToken ct); }\n");
        Assert.Equal(0, (await Run([.. Generate, "--write"])).Code);
        Build();
        var before = Files();

        var (code, _, error) = await Run([.. For("IRates"), "--write"]);

        Assert.Equal(1, code);
        Assert.Contains("src/App.Adapters/AcmeRates.cs is there, and its project's build has no AcmeRatesRates serving App.Application.IRates", error, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task A_port_of_the_same_name_in_another_namespace_is_another_port()
    {
        App("""
            using Levee;

            namespace App.Application
            {
                public sealed record Zip3(string Value);

                public sealed record ShippingRate(decimal Cost);

                [Port(SelectedBy = "Providers:ShippingRates")]
                public interface IShippingRates { Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct); }
            }

            namespace Other
            {
                [Port(SelectedBy = "Providers:Others")]
                public interface IShippingRates { Task<Result<int>> FindAsync(CancellationToken ct); }
            }
            """);
        Assert.Equal(0, (await Run([.. For("App.Application.IShippingRates"), "--write"])).Code);
        Build();
        var before = Files();

        var (code, _, error) = await Run([.. For("Other.IShippingRates"), "--write"]);

        Assert.Equal(1, code);
        Assert.Contains("its project's build has no AcmeRatesShippingRates serving Other.IShippingRates", error, StringComparison.Ordinal);
        Assert.Equal(before, Files());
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
        Assert.Contains("+++ b/src/App.Vendors/AcmeRates.cs", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_destination_named_by_its_path_is_that_one_and_by_a_name_two_share_is_asked_about()
    {
        App(Prices, "App.Adapters");
        Write("Vendors/Vendors.csproj", Project("Adapter", "../src/App.Application/App.Application.csproj"));
        Write("Duplicate/Vendors/Vendors.csproj", Project("Adapter", "../../src/App.Application/App.Application.csproj"));
        Build();

        var (exact, output, _) = await Run([.. Generate, "--project", "Vendors"]);
        var (shared, _, error) = await Run([.. Generate, "--project", "Vendors.csproj"]);

        Assert.Equal(0, exact);
        Assert.Contains("+++ b/Vendors/AcmeRates.cs", output, StringComparison.Ordinal);
        Assert.Equal(1, shared);
        Assert.Contains("2 Adapter projects are named Vendors.csproj: Duplicate/Vendors/Vendors.csproj, Vendors/Vendors.csproj. Fix: name one by its path", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_named_in_two_namespaces_is_named_in_full()
    {
        App("""
            using Levee;

            namespace App.Application
            {
                [Port(SelectedBy = "Providers:ShippingRates")]
                public interface IShippingRates { Task<Result<decimal>> FindAsync(CancellationToken ct); }
            }

            namespace App.Application.Rentals
            {
                [Port(SelectedBy = "Providers:Rents")]
                public interface IShippingRates { Task<Result<int>> RentAsync(CancellationToken ct); }
            }
            """);

        var (code, _, error) = await Run(Generate);

        Assert.Equal(1, code);
        Assert.Contains("2 ports are named IShippingRates: App.Application.IShippingRates, App.Application.Rentals.IShippingRates. Fix: name one by its full name", error, StringComparison.Ordinal);
        var (full, output, _) = await Run(For("App.Application.Rentals.IShippingRates"));
        Assert.Equal(0, full);
        Assert.Contains("+    public async Task<Result<int>> RentAsync(CancellationToken ct) =>", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--acts", "by-key", "--acts is reads, idempotently, bykey or once, not by-key")]
    [InlineData("--transport", "grpc", "--transport is http")]
    [InlineData("--port", "IMissing", "No Application project declares a port named IMissing")]
    [InlineData("--port", "IPlain", "App.Application.IPlain isn't a port")]
    [InlineData("--port", "ICounts", "ICounts.CountAsync answers Task<int>, and a vendor can fail")]
    [InlineData("--port", "IClock", "IClock.Now isn't a method an adapter answers from a vendor")]
    [InlineData("--port", "ISingle", "ISingle has exactly one adapter, Embedded")]
    [InlineData("--port", "IFeed", "IFeed<T> is generic, and an adapter serves a port whose signatures are its own. Fix: ")]
    [InlineData("--port", "IReplies", "IReplies.ReplyAsync answers a stream, Task<Result<IAsyncEnumerable<string>>>, and this writes only actions answered whole. Fix: ")]
    [InlineData("--port", "IByRef", "IByRef.TryAsync takes found by reference, and a vendor's answer comes back in the Result. Fix: ")]
    [InlineData("--port", "ILookups", "ILookups declares Lookup and LookupAsync, which name one action of the vendor's (lookup). Fix: ")]
    [InlineData("--port", "IFeeds", "IFeeds's set has an unnamed adapter, Bulk, and a set names every adapter or none (LEVEE108). Fix: ")]
    [InlineData("--tests", "App.Asserts", "App.Asserts.csproj isn't on xUnit v3 (it references no xunit.v3)")]
    [InlineData("--tests", "App.Specs", "App.Specs.csproj isn't on xUnit v3 (it references no xunit.v3), which the adapter's test is written for. Fix: ")]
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

            [Port(SelectedBy = "Providers:Feed")]
            public interface IFeed<T> { Task<Result<T>> NextAsync(CancellationToken ct); }

            [Port(SelectedBy = "Providers:Replies")]
            public interface IReplies { Task<Result<IAsyncEnumerable<string>>> ReplyAsync(string prompt, CancellationToken ct); }

            [Port(SelectedBy = "Providers:ByRef")]
            public interface IByRef { Task<Result<int>> TryAsync(ref int found); }

            [Port(SelectedBy = "Providers:Lookups")]
            public interface ILookups { Task<Result<int>> Lookup(CancellationToken ct); Task<Result<int>> LookupAsync(string key, CancellationToken ct); }

            [Port(Many = true)]
            public interface IFeeds { Task<Result<int>> CountAsync(CancellationToken ct); }
            """);
        Write("src/App.Adapters/Embedded.cs", "internal sealed class Embedded : App.Application.ISingle { public Task<Levee.Result<int>> CountAsync(CancellationToken ct) => throw new NotImplementedException(); }");
        // A record, and through an alias: what the build says it implements is what counts.
        Write("src/App.Adapters/Bulk.cs", "using Feeds = App.Application.IFeeds;\n[Levee.Adapter(Lifetime = Levee.AdapterLifetime.Singleton)]\n"
            + "internal sealed record Bulk : Feeds { public Task<Levee.Result<int>> CountAsync(CancellationToken ct) => throw new NotImplementedException(); }");
        Build();
        if (option == "--tests")
        {
            Write($"tests/{value}/{value}.csproj", Project("PipelineTest").Replace("xunit.v3", value == "App.Specs" ? "NUnit" : "xunit.v3.assert", StringComparison.Ordinal));
        }
        var before = Files();
        List<string> args = option == "--tests" ? [.. Generate, option, value] : [.. Generate];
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
        Write("src/App.Adapters/Daily.cs", "[Levee.Adapter(\"daily\")]\ninternal sealed class Daily : App.Application.IFeeds { public ValueTask<Levee.Result<int>> CountAsync(CancellationToken ct) => throw new NotImplementedException(); }");
        Build();

        var (_, single, _) = await Run(For("ISingle"));
        var (_, set, _) = await Run(For("IFeeds"));

        Assert.Contains("+internal sealed class AcmeRatesSingle(AcmeRatesApi acmeRates) : ISingle", single, StringComparison.Ordinal);
        Assert.DoesNotContain("[Adapter(", single, StringComparison.Ordinal);
        // No setting selects it, so it serves wherever it's composed: the Host is given its address, a placeholder, to start.
        Assert.Contains("+  \"AcmeRates\": {\n+    \"Url\": \"https://acme-rates.example/\"\n+  }", single, StringComparison.Ordinal);
        Assert.Contains("the placeholder --write writes in the Host's appsettings.json (https://acme-rates.example/, which resolves nowhere)", single, StringComparison.Ordinal);
        Assert.Contains("+[Adapter(\"acme_rates\")]\n+internal sealed class AcmeRatesFeeds", set, StringComparison.Ordinal);
        Assert.Contains("+    public async ValueTask<Result<int>> CountAsync(CancellationToken ct) =>", set, StringComparison.Ordinal);
        Assert.Contains("+        return await ask(scope.ServiceProvider.GetRequiredService<IAdapters<IFeeds>>().Get(\"acme_rates\"));", set, StringComparison.Ordinal);
        Assert.Contains("+        var answered = await AskAsync(port => port.CountAsync(Ct).AsTask());", set, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_address_placeholder_is_said_to_be_written_only_where_it_is_and_a_preview_says_it_would_be()
    {
        App(Prices + """

            [Port]
            public interface ISingle { Task<Result<int>> CountAsync(CancellationToken ct); }
            """);
        var generate = For("ISingle");
        // Two Hosts: neither is the one to write it in, so nothing is written and nothing is said to be.
        Write("src/App.Admin/App.Admin.csproj", Project("Host", "../App.Adapters/App.Adapters.csproj"));
        Write("src/App.Admin/appsettings.json", "{\n  \"Logging\": {}\n}\n");
        var (twoCode, two, _) = await Run(generate);
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), File.ReadAllText(Path.Combine(_dir, "App.slnx")).Replace("<Project Path=\"src/App.Admin/App.Admin.csproj\" />", "", StringComparison.Ordinal));
        var (previewCode, preview, _) = await Run(generate);
        var (writtenCode, written, _) = await Run([.. generate, "--write"]);
        Build();
        // Written by the run before, it's there still.
        var (rerunCode, rerun, _) = await Run(generate);

        Assert.Equal((0, 0, 0, 0), (twoCode, previewCode, writtenCode, rerunCode));
        Assert.Contains("Nothing was written", preview, StringComparison.Ordinal);
        Assert.Contains("the placeholder --write writes in the Host's appsettings.json (https://acme-rates.example/, which resolves nowhere)", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder written", preview, StringComparison.Ordinal);
        Assert.Contains("the placeholder written in the Host's appsettings.json (https://acme-rates.example/, which resolves nowhere)", written, StringComparison.Ordinal);
        Assert.DoesNotContain("appsettings.json", two, StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", two, StringComparison.Ordinal);
        Assert.Contains("AcmeRates:Url and AcmeRates:Key, in each deployment: the address AcmeRates's documentation gives; the key", two, StringComparison.Ordinal);
        Assert.Contains("\"Url\": \"https://acme-rates.example/\"", Read("src/App.Host/appsettings.json"), StringComparison.Ordinal);
        Assert.Contains("the placeholder the Host's appsettings.json holds (https://acme-rates.example/, which resolves nowhere)", rerun, StringComparison.Ordinal);
    }

    [Theory]
    // Nothing of the setting there: it's added, under the section as the file names it.
    [InlineData("{\n  \"providers\": {\n    \"Rates\": \"fixed\"\n  }\n}\n", "{\n  \"providers\": {\n    \"Rates\": \"fixed\",\n    \"ShippingRates\": \"acme_rates\"\n  }\n}\n", null)]
    // Anything of it there is the deployment's, left as it is.
    [InlineData("{\n  \"Providers\": {\n    \"ShippingRates\": {\n      \"Endpoint\": \"https://s3\"\n    }\n  }\n}\n", null, "Providers:ShippingRates, Providers:ShippingRates:Endpoint is there already, so it's left as it is.")]
    [InlineData("{\n  \"Providers\": \"s3\"\n}\n", null, "Providers is there already, so it's left as it is.")]
    // A key written flat is the same key: nesting another beside it is a duplicate configuration refuses to load.
    [InlineData("{\n  \"Providers:ShippingRates\": \"existing\"\n}\n", null, "Providers:ShippingRates chooses 'existing' in src/App.Host/appsettings.json")]
    [InlineData("{\n  \"Providers\": {\n    \"ShippingRates:Endpoint\": \"https://s3\"\n  }\n}\n", null, "Providers:ShippingRates:Endpoint is there already")]
    [InlineData("{\n  \"Providers:Rates\": \"fixed\"\n}\n", "{\n  \"Providers:Rates\": \"fixed\",\n  \"Providers\": {\n    \"ShippingRates\": \"acme_rates\"\n  }\n}\n", null)]
    [InlineData("{\n  \"providers\": {\n    \"shippingrates\": \"s3\"\n  }\n}\n", null, "Providers:ShippingRates chooses 's3' in src/App.Host/appsettings.json: set it to acme_rates where acme_rates is to serve.")]
    [InlineData("{\n  \"Providers\": {},\n  \"providers\": {}\n}\n", null, "it names Providers more than one way, so it's left as it is.")]
    [InlineData("{\n    \"Logging\": {}\n}\n", null, "(src/App.Host/appsettings.json is written in a way this doesn't rewrite).")]
    [InlineData("{\n  // the deployment's\n  \"Logging\": {}\n}\n", null, "(src/App.Host/appsettings.json is written in a way this doesn't rewrite).")]
    public async Task The_setting_is_added_only_where_nothing_of_it_is_there(string settings, string? written, string? note)
    {
        App();
        Write("src/App.Host/appsettings.json", settings);

        var (code, output, _) = await Run([.. Generate, "--write"]);

        Assert.Equal(0, code);
        Assert.Equal(written ?? settings, Read("src/App.Host/appsettings.json"));
        if (note is not null)
        {
            Assert.Contains(note, output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Beside_a_hand_written_adapter_the_fix_that_keeps_it_serving_scaffolds_the_vendor_and_leaves_the_choice_as_it_was()
    {
        const string Single = """

            [Port]
            public interface IMailer { Task<Result<int>> SendAsync(string to, CancellationToken ct); }
            """;
        App(Prices + Single);
        const string Smtp = "public Task<Levee.Result<int>> SendAsync(string to, CancellationToken ct) => throw new NotImplementedException(); }";
        Write("src/App.Adapters/SmtpMailer.cs", "internal sealed class SmtpMailer : App.Application.IMailer { " + Smtp);
        Build();
        var before = Files();

        var (refused, _, error) = await Run([.. For("IMailer", "AcmeMail"), "--write"]);

        Assert.Equal(1, refused);
        Assert.Contains("IMailer has exactly one adapter, SmtpMailer, since it names no setting to choose among them; nothing was written. "
            + "Fix: to replace SmtpMailer, remove it, then run this again. To keep it serving beside AcmeMailMailer, choose between them by a setting that "
            + "defaults to it: declare [Port(SelectedBy = \"Providers:Mailer\", Default = \"smtp\")] and name it [Adapter(\"smtp\")], then run this again; "
            + "AcmeMailMailer serves wherever Providers:Mailer is acme_mail.", error, StringComparison.Ordinal);
        Assert.Equal(before, Files());
        // An adapter named for the vendor being scaffolded is suggested a name the scaffold's won't take.
        var (_, _, named) = await Run([.. For("IMailer", "Smtp"), "--write"]);
        Assert.Contains("[Port(SelectedBy = \"Providers:Mailer\", Default = \"smtp_mailer\")] and name it [Adapter(\"smtp_mailer\")]", named, StringComparison.Ordinal);

        App(Prices + Single.Replace("[Port]", "[Port(SelectedBy = \"Providers:Mailer\", Default = \"smtp\")]", StringComparison.Ordinal));
        Write("src/App.Adapters/SmtpMailer.cs", "[Levee.Adapter(\"smtp\")]\ninternal sealed class SmtpMailer : App.Application.IMailer { " + Smtp);
        Build();
        var settings = Read("src/App.Host/appsettings.json");

        var (code, output, _) = await Run([.. For("IMailer", "AcmeMail"), "--write"]);

        Assert.Equal(0, code);
        Assert.Contains("[Adapter(\"acme_mail\")]", Read("src/App.Adapters/AcmeMail.cs"), StringComparison.Ordinal);
        Assert.Equal(settings, Read("src/App.Host/appsettings.json"));
        Assert.Contains("  - Providers:Mailer is unset, so smtp serves: set it to acme_mail where acme_mail is to.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_with_a_default_is_left_to_it()
    {
        App(Prices.Replace("SelectedBy = \"Providers:ShippingRates\"", "SelectedBy = \"Providers:ShippingRates\", Default = \"none\"", StringComparison.Ordinal));

        var (_, output, _) = await Run(Generate);

        Assert.Contains("  - Providers:ShippingRates is unset, so none serves: set it to acme_rates where acme_rates is to.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("appsettings.json", output.Split("Left for you")[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_edited_file_keeps_its_line_breaks_and_byte_order_mark_and_the_preview_shows_only_the_insertion()
    {
        App();
        var props = Path.Combine(_dir, "Directory.Packages.props");
        File.WriteAllText(props, Read("Directory.Packages.props").Replace("\n", "\r\n", StringComparison.Ordinal), new System.Text.UTF8Encoding(true));

        var (_, preview, _) = await Run(Generate);
        await Run([.. Generate, "--write"]);

        Assert.Contains("--- a/Directory.Packages.props\n+++ b/Directory.Packages.props\n@@ -2,5 +2,7 @@\n   <ItemGroup>\n     <PackageVersion Include=\"Levee\" Version=\"9.9.9\" />\n     <PackageVersion Include=\"Levee.EntityFrameworkCore\" Version=\"9.9.9\" />\n+    <PackageVersion Include=\"Levee.Http\" Version=\"9.9.9\" />\n+    <PackageVersion Include=\"Levee.Testing\" Version=\"9.9.9\" />\n   </ItemGroup>\n </Project>\n", preview, StringComparison.Ordinal);
        var bytes = File.ReadAllBytes(props);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var text = System.Text.Encoding.UTF8.GetString(bytes[3..]);
        Assert.Contains("<PackageVersion Include=\"Levee.Http\" Version=\"9.9.9\" />\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_changed_after_it_was_read_is_written_over_by_nothing()
    {
        App();
        var settings = Path.Combine(_dir, "src", "App.Host", "appsettings.json");
        var created = Path.Combine(_dir, "src", "App.Adapters", "New.cs");
        var plan = new GenerateAdapter.Plan(_dir);
        plan.Create(created, "// new\n");
        plan.Edit(settings, text => text + "\n");
        File.WriteAllText(settings, "{ \"theirs\": true }\n");

        var refused = Assert.Throws<CliException>(plan.Write);

        Assert.Contains("src/App.Host/appsettings.json changed since this read it; nothing was written.", refused.Message, StringComparison.Ordinal);
        Assert.Equal("{ \"theirs\": true }\n", File.ReadAllText(settings));
        Assert.False(File.Exists(created));
    }

    [Fact]
    public async Task A_file_that_isnt_UTF_8_is_left_as_it_is_or_refused_and_nothing_written()
    {
        App();
        var settings = Path.Combine(_dir, "src", "App.Host", "appsettings.json");
        File.WriteAllText(settings, "{\n  \"Logging\": {}\n}\n", System.Text.Encoding.Unicode);
        var utf16 = File.ReadAllBytes(settings);

        var (code, output, _) = await Run([.. Generate, "--write"]);

        Assert.Equal(0, code);
        Assert.Contains("(src/App.Host/appsettings.json is written in a way this doesn't rewrite)", output, StringComparison.Ordinal);
        Assert.Equal(utf16, File.ReadAllBytes(settings));

        App();
        File.WriteAllText(Path.Combine(_dir, "src", "App.Adapters", "App.Adapters.csproj"), Project("Adapter", "../App.Application/App.Application.csproj"), System.Text.Encoding.Unicode);
        var before = Files();
        var (refused, _, error) = await Run([.. Generate, "--write"]);
        Assert.Equal(1, refused);
        Assert.Contains("src/App.Adapters/App.Adapters.csproj isn't UTF-8, which this edits alone; nothing was written.", error, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }

    [Fact]
    public void A_file_changed_between_the_check_and_its_write_is_written_over_by_nothing()
    {
        App();
        var settings = Path.Combine(_dir, "src", "App.Host", "appsettings.json");
        var csproj = Path.Combine(_dir, "src", "App.Adapters", "App.Adapters.csproj");
        var plan = new GenerateAdapter.Plan(_dir) { Writing = path => { if (path == settings) { File.WriteAllText(settings, "{ \"theirs\": true }\n"); } } };
        plan.Edit(csproj, text => text + "<!-- planned -->\n");
        plan.Edit(settings, text => text + "\n");

        var refused = Assert.Throws<CliException>(plan.Write);

        Assert.Contains("src/App.Host/appsettings.json changed as this wrote it, so it wasn't written; src/App.Adapters/App.Adapters.csproj was.", refused.Message, StringComparison.Ordinal);
        Assert.Equal("{ \"theirs\": true }\n", File.ReadAllText(settings));
    }

    [Fact]
    public async Task A_port_is_named_by_its_arity_so_a_generic_one_of_its_name_is_another()
    {
        App(Prices + "\n[Port(SelectedBy = \"Providers:Feed\")]\npublic interface IShippingRates<T> { Task<Result<T>> NextAsync(CancellationToken ct); }\n");

        var (code, output, error) = await Run(For("App.Application.IShippingRates"));

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("+    public async Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>", output, StringComparison.Ordinal);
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

                    Task<Result<Dictionary<string, int>.KeyCollection>> KeysAsync(CancellationToken ct);
                }
            }
            """);

        var (code, output, error) = await Run(For("IQuotes"));

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("+    public async Task<Result<IReadOnlyList<(string Part, decimal? Price)>>> QuoteAsync(string[] parts, string? note, int? limit, global::App.Application.Error @event, CancellationToken ct) =>",
            output, StringComparison.Ordinal);
        Assert.Contains("+        (await acmeRates.QuoteAsync(ct)).Bind<IReadOnlyList<(string Part, decimal? Price)>>(answer =>", output, StringComparison.Ordinal);
        // No token to hand on: the call can't be cancelled from here.
        Assert.Contains("+    public async ValueTask<Result<Dictionary<string, global::App.Application.Error?>?>> CheckAsync(Uri at) =>\n+        (await acmeRates.CheckAsync(CancellationToken.None))",
            output, StringComparison.Ordinal);
        Assert.Contains("+    public async Task<Result<Dictionary<string, int>.KeyCollection>> KeysAsync(CancellationToken ct) =>", output, StringComparison.Ordinal);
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
