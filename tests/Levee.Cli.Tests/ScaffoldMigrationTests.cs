using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet ef migrations add</c> writes in its own style (a block namespace, array arguments), which the scaffold's
/// warnings-as-errors build refused. Its <c>.editorconfig</c> marks a migration generated: the .NET rules that skip generated
/// code skip it, and Levee's, which don't, still judge what's written by hand there.
/// </summary>
public sealed class ScaffoldMigrationTests
{
    private const string Root = "/app/Acme.Billing";
    private const string Migration = Root + "/src/Acme.Billing.Adapters/Migrations/20261128000000_Init.cs";
    private const string Context = Root + "/src/Acme.Billing.Adapters/AppDbContext.cs";

    private static readonly DiagnosticAnalyzer[] LeveeRules = [.. Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generator", "Levee.Analyzers.dll"))
        .GetTypes()
        .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && t.IsDefined(typeof(DiagnosticAnalyzerAttribute), inherit: false))
        .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)];

    [Theory]
    [InlineData(Migration, true)]
    [InlineData(Root + "/src/Acme.Billing.Tool/Data/Migrations/20261128000000_Init.cs", true)]
    [InlineData(Context, false)]
    [InlineData(Root + "/tests/Acme.Billing.PipelineTests/Migrations/InitTests.cs", false)]
    public void New_marks_dotnet_efs_migrations_generated(string path, bool generated)
    {
        var options = EditorConfig().GetOptionsForSourcePath(path).AnalyzerOptions;

        Assert.Equal(generated, options.TryGetValue("generated_code", out var value) && value == "true");
    }

    [Fact]
    public async Task What_skips_generated_code_skips_a_migration_and_Levees_rules_still_judge_it()
    {
        const string ef = """
            namespace Microsoft.EntityFrameworkCore.Migrations
            {
                public class MigrationBuilder
                {
                    public void CreateIndex(string name, string table, string[] columns, bool unique) { }
                    public void Sql(string sql) { }
                }
                public abstract class Migration { protected abstract void Up(MigrationBuilder migrationBuilder); }
            }
            """;
        const string migration = """
            using Microsoft.EntityFrameworkCore.Migrations;

            #nullable disable

            namespace Acme.Billing.Adapters.Migrations
            {
                public partial class Init : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.CreateIndex(name: "IX_orders_tenant_number", table: "orders", columns: new[] { "tenant", "number" }, unique: true);
                        migrationBuilder.Sql("select levee_audit_write(null, null, 'x', 'y', '{}')");
                    }

                    public static string Forge() => "select set_config('levee.scope', 'acme', true)";

                    public static DateTimeOffset Stamp() => DateTimeOffset.UtcNow;

            #pragma warning disable LEVEE005
                }
            }
            """;
        const string context = "namespace Acme.Billing.Adapters { internal static class AppDbContext { } }";
        var ct = TestContext.Current.CancellationToken;
        using var build = new Generated();
        var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        SyntaxTree Source(string text, string path) => CSharpSyntaxTree.ParseText(text, parse, path, cancellationToken: ct);
        var compilation = CSharpCompilation.Create("Acme.Billing.Adapters",
            [Source(Generated.Usings, Root + "/obj/Usings.cs"), Source(ef, Root + "/obj/Ef.cs"), Source(migration, Migration), Source(context, Context)],
            [.. Generated.Framework(Generated.Runtime), .. build.Levee()], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.Empty(compilation.GetDiagnostics(ct).Where(d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await compilation.WithAnalyzers([new BlockNamespace(), .. LeveeRules], new AnalyzerOptions([], new ScaffoldOptions(EditorConfig(), "Adapter")))
            .GetAnalyzerDiagnosticsAsync(ct);

        var found = diagnostics.Select(d => (d.Id, d.Location.SourceTree?.FilePath)).ToList();
        Assert.DoesNotContain(found, d => d.Id == "AD0001");
        Assert.DoesNotContain((BlockNamespace.Id, Migration), found);
        Assert.Contains((BlockNamespace.Id, Context), found);
        // The forged helper alone: SQL handed to the builder where it's written is the owner's.
        Assert.Single(found, d => d == ("LEVEE004", Migration));
        Assert.Contains(("LEVEE003", Migration), found);
        Assert.Contains(("LEVEE006", Migration), found);
    }

    private static AnalyzerConfigSet EditorConfig() =>
        AnalyzerConfigSet.Create(ImmutableArray.Create(AnalyzerConfig.Parse(NewApp.Templates("Acme.Billing", Levee.Cli.Cli.Version, packageSource: null)[".editorconfig"], Root + "/.editorconfig")));

    /// <summary>A rule of the kind IDE0161 is: one that, as .NET's own do, skips generated code.</summary>
#pragma warning disable RS1036, RS1041, RS2008 // A stand-in for .NET's rules, run only here: never loaded by a compiler, never shipped.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class BlockNamespace : DiagnosticAnalyzer
    {
        public const string Id = "STYLE0001";

        private static readonly DiagnosticDescriptor Rule = new(Id, "Block namespace", "Block namespace", "Style", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(c => c.ReportDiagnostic(Diagnostic.Create(Rule, ((NamespaceDeclarationSyntax)c.Node).Name.GetLocation())),
                SyntaxKind.NamespaceDeclaration);
        }
    }
#pragma warning restore RS1036, RS1041, RS2008

    /// <summary>Each source's options as the compiler reads them from the .editorconfig over its path, beside the project's role.</summary>
    private sealed class ScaffoldOptions(AnalyzerConfigSet config, string role) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(ImmutableDictionary<string, string>.Empty.Add("build_property.LeveeRole", role));

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            new Options(config.GetOptionsForSourcePath(tree.FilePath).AnalyzerOptions.Add("build_property.LeveeRole", role));

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class Options(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
