using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE040: Npgsql given a connection string by hand (<c>NpgsqlDataSource.Create</c>, a data source builder,
/// <c>AddNpgsqlDataSource</c>, <c>UseNpgsql(string)</c>, and in a Tool <c>new NpgsqlConnection</c>) where the app composes
/// or connects: an Adapter, Infrastructure, Composition, Host or Tool. <c>LeveeDataSource.Create</c> is the one way a data
/// source is made, from the app's Postgres settings and held to verified TLS outside Development. EF's design-time factory,
/// which <c>dotnet ef</c> calls to build migrations, is left out; a connection a Host or Composition opens is LEVEE018's.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DataSourceAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.DataSourceByHand);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role is not (Role.Adapter or Role.Infrastructure or Role.Composition or Role.Host or Role.Tool) || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            start.RegisterOperationAction(c => Known.Unless(c, () => OnCall(c, role)), OperationKind.Invocation, OperationKind.ObjectCreation);
        });
    }

    private static void OnCall(OperationAnalysisContext context, Role role)
    {
        if (context.ContainingSymbol.ContainingType is { } type && type.AllInterfaces.Any(i => i.Name == "IDesignTimeDbContextFactory"))
        {
            return;
        }
        var made = context.Operation switch
        {
            IInvocationOperation { TargetMethod: var method } when method.Name == "Create" && Is(method.ContainingType, "Npgsql.NpgsqlDataSource") => "NpgsqlDataSource.Create",
            IInvocationOperation { TargetMethod: var method } when method.Name.StartsWith("Add", StringComparison.Ordinal) && method.Name.EndsWith("DataSource", StringComparison.Ordinal)
                && method.ContainingType?.Name == "NpgsqlServiceCollectionExtensions" => method.Name,
            IInvocationOperation { TargetMethod: var method } when method.Name == "UseNpgsql"
                && method.Parameters.Any(p => p.Name == "connectionString" && p.Type.SpecialType == SpecialType.System_String) => "UseNpgsql(connectionString)",
            IObjectCreationOperation { Type: INamedTypeSymbol created } when Is(created, "Npgsql.NpgsqlDataSourceBuilder") || Is(created, "Npgsql.NpgsqlSlimDataSourceBuilder")
                || Is(created, "Npgsql.NpgsqlMultiHostDataSource") => $"new {created.Name}",
            // Outside a Tool, a connection of its own is LEVEE018's.
            IObjectCreationOperation { Type: INamedTypeSymbol created } when role == Role.Tool && Is(created, "Npgsql.NpgsqlConnection") => $"new {created.Name}",
            _ => null,
        };
        if (made is null)
        {
            return;
        }
        var fix = role == Role.Tool
            ? made == "new NpgsqlConnection"
                ? "make the owner's data source from the Tool's host, await using var <yourDataSource> = LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\"), and open its connection: await <yourDataSource>.OpenConnectionAsync()"
                : made == "UseNpgsql(connectionString)"
                    ? "make the owner's data source from the Tool's host, await using var <yourDataSource> = LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\"), and hand it to the context: UseNpgsql(<yourDataSource>)"
                    : "make it from the Tool's host and the Postgres settings: await using var <yourDataSource> = LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\")"
            : made == "UseNpgsql(connectionString)"
                ? "register the login's data source once, services.AddSingleton(_ => LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, \"<YourLogin>\")), and hand it to the context: UseNpgsql(<YourServices>.GetRequiredService<NpgsqlDataSource>())"
                : "make it from the Postgres settings, LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, \"<YourLogin>\") (\"app\", \"jobs\"), a callback a connection string can't carry in its o => o.Builder";
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.DataSourceByHand, context.Operation.Syntax.GetLocation(), made, fix));
    }

    private static bool Is(INamedTypeSymbol? type, string name) => type?.OriginalDefinition.ToDisplayString() == name;
}
