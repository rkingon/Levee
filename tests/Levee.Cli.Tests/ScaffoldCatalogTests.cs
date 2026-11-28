using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee new</c> publishes its app's catalog before the app is built, so it's proved here to be exactly what the
/// app's build serves: its own sources compiled with Levee's generator, then read as <c>dotnet levee catalog</c> reads a build.
/// </summary>
public sealed class ScaffoldCatalogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-scaffold-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly string Runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private static readonly IIncrementalGenerator Generator = (IIncrementalGenerator)Activator.CreateInstance(
        Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generator", "Levee.Analyzers.dll")).GetType("Levee.Analyzers.OperationGenerator", throwOnError: true)!)!;

    // What Levee brings with it, as NuGet would.
    private static readonly string[] Brought =
    [
        "Levee.dll", "Microsoft.Extensions.DependencyInjection.Abstractions.dll", "Microsoft.Extensions.Configuration.Abstractions.dll",
        "Microsoft.Extensions.Primitives.dll", "Microsoft.Extensions.Logging.Abstractions.dll",
    ];

    private static IEnumerable<MetadataReference> Framework(string directory) =>
        Directory.GetFiles(directory, "*.dll").Where(p => !Path.GetFileName(p).StartsWith("Microsoft.DiaSymReader", StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p));

    // The SDK's implicit usings, which the scaffold's sources lean on.
    private const string Usings = "global using System; global using System.Threading; global using System.Threading.Tasks;";

    private string Build(string role, string assembly, IEnumerable<MetadataReference> references, params string[] sources)
    {
        var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(assembly, sources.Select(s => CSharpSyntaxTree.ParseText(s, parse)), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([Generator.AsSourceGenerator()], optionsProvider: new RoleOptions(role), parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var failures);
        var path = Path.Combine(_dir, assembly + ".dll");
        var emitted = generated.Emit(path);
        Assert.True(emitted.Success && failures.IsEmpty, string.Join(Environment.NewLine, failures.Concat(emitted.Diagnostics).Where(d => d.Severity == DiagnosticSeverity.Error)));
        return path;
    }

    [Fact]
    public void The_catalog_new_publishes_is_the_one_its_build_serves()
    {
        var files = NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null);
        foreach (var dll in Brought)
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, dll), Path.Combine(_dir, dll));
        }
        var levee = Brought.Select(dll => MetadataReference.CreateFromFile(Path.Combine(_dir, dll))).ToList();
        var contracts = Build("Contracts", "Acme.Billing.Contracts", [.. Framework(Runtime), .. levee], Usings, files["src/Acme.Billing.Contracts/Health/Ping.cs"]);
        var application = Build("Application", "Acme.Billing.Application", [.. Framework(Runtime), .. levee, MetadataReference.CreateFromFile(contracts)],
            Usings, files["src/Acme.Billing.Application/Health/PingHandler.cs"]);
        // A web host: ASP.NET's shared framework carries what Levee brings, so only Levee itself is added to it.
        var web = Path.Combine(Runtime, "..", "..", "Microsoft.AspNetCore.App", Path.GetFileName(Runtime));
        Build("Host", "Acme.Billing.Host", [.. Framework(Runtime), .. Framework(web), levee[0], MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application)],
            Usings + " global using Microsoft.AspNetCore.Http;", files["src/Acme.Billing.Host/AccessPolicy.cs"]);

        Assert.Equal(files["src/Acme.Billing.Host/catalog.json"], CatalogFile.Serialize(CatalogCommand.Read(_dir)));
    }

    private sealed class RoleOptions(string role) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Role(role);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class Role(string role) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = key == "build_property.LeveeRole" ? role : "";
            return key == "build_property.LeveeRole";
        }
    }
}
