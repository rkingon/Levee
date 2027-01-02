using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// An app's projects compiled with Levee's own generator into a directory, as a build writes them, for
/// <c>dotnet levee catalog</c> to read: what the catalog says is proved against what the generator emits, not a model of it.
/// </summary>
internal sealed class Generated : IDisposable
{
    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("levee-generated-").FullName;

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    public static readonly string Runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private static readonly IIncrementalGenerator Generator = (IIncrementalGenerator)Activator.CreateInstance(
        Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generator", "Levee.Analyzers.dll")).GetType("Levee.Analyzers.OperationGenerator", throwOnError: true)!)!;

    // What Levee brings with it, as NuGet would.
    private static readonly string[] Brought =
    [
        "Levee.dll", "Microsoft.Extensions.DependencyInjection.Abstractions.dll", "Microsoft.Extensions.Configuration.Abstractions.dll",
        "Microsoft.Extensions.Primitives.dll", "Microsoft.Extensions.Logging.Abstractions.dll",
    ];

    // The SDK's implicit usings, which an app's sources lean on.
    public const string Usings = "global using System; global using System.Collections.Generic; global using System.Threading; global using System.Threading.Tasks;";

    public static IEnumerable<MetadataReference> Framework(string directory) =>
        System.IO.Directory.GetFiles(directory, "*.dll").Where(p => !Path.GetFileName(p).StartsWith("Microsoft.DiaSymReader", StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p));

    /// <summary>Levee as NuGet brings it, beside the build, Levee itself first.</summary>
    public List<MetadataReference> Levee()
    {
        foreach (var dll in Brought.Where(dll => !File.Exists(Path.Combine(Directory, dll))))
        {
            // The tool references ASP.NET Core's shared framework, which then serves Microsoft.Extensions.* instead of the output.
            var from = Path.Combine(AppContext.BaseDirectory, dll);
            File.Copy(File.Exists(from) ? from : System.Reflection.Assembly.Load(Path.GetFileNameWithoutExtension(dll)).Location, Path.Combine(Directory, dll));
        }
        return [.. Brought.Select(dll => MetadataReference.CreateFromFile(Path.Combine(Directory, dll)))];
    }

    /// <summary>A project of <paramref name="role"/>, compiled with the generator and emitted beside the others; its path.</summary>
    public string Compile(string role, string assembly, IEnumerable<MetadataReference> references, params string[] sources) =>
        Built(role, assembly, references, sources).Path;

    /// <summary>As <see cref="Compile"/>, with the compilation as the generator left it, for Levee's rules to run over what its build sees.</summary>
    public (string Path, Compilation Compilation) Built(string role, string assembly, IEnumerable<MetadataReference> references, params string[] sources)
    {
        var (generated, failures) = Drive(role, assembly, references, sources);
        var path = Path.Combine(Directory, assembly + ".dll");
        var emitted = generated.Emit(path);
        Assert.True(emitted.Success && failures.IsEmpty, string.Join(Environment.NewLine, failures.Concat(emitted.Diagnostics).Where(d => d.Severity == DiagnosticSeverity.Error)));
        return (path, generated);
    }

    /// <summary>A project the generator refuses, emitted anyway: an assembly an earlier Levee, or none, built.</summary>
    public string CompileRefused(string role, string assembly, IEnumerable<MetadataReference> references, params string[] sources)
    {
        var (generated, failures) = Drive(role, assembly, references, sources);
        var path = Path.Combine(Directory, assembly + ".dll");
        Assert.NotEmpty(failures);
        Assert.True(generated.Emit(path).Success);
        return path;
    }

    private static (Compilation Generated, System.Collections.Immutable.ImmutableArray<Diagnostic> Failures) Drive(string role, string assembly,
        IEnumerable<MetadataReference> references, string[] sources)
    {
        var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(assembly, sources.Select(s => CSharpSyntaxTree.ParseText(s, parse)), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([Generator.AsSourceGenerator()], optionsProvider: new RoleOptions(role), parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var failures);
        return (generated, failures);
    }

    /// <summary>The ids of what the generator refuses in one Contracts project's source, compiled as <c>App.Contracts</c>.</summary>
    public static IReadOnlyList<string> Refusals(string contracts)
    {
        using var build = new Generated();
        return [.. Drive("Contracts", "App.Contracts", [.. Framework(Runtime), .. build.Levee()], [Usings, contracts]).Failures
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id)];
    }

    /// <summary>The operations of one Contracts project, its source compiled as <c>App.Contracts</c>.</summary>
    public static IReadOnlyList<CatalogCommand.OperationView> Catalog(string contracts) => Published(contracts).Operations;

    /// <summary>The catalog of one Contracts project, its operations and its events, its source compiled as <c>App.Contracts</c>.</summary>
    public static CatalogCommand.CatalogView Published(string contracts)
    {
        using var build = new Generated();
        build.Compile("Contracts", "App.Contracts", [.. Framework(Runtime), .. build.Levee()], Usings, contracts);
        return CatalogCommand.Read(build.Directory);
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
