namespace Levee.Cli;

/// <summary>
/// The scaffold's processes as its shape asks: the Host (HTTP, MCP or both, composing itself or taking the Composition
/// project's registration), and the owner's Tool.
/// </summary>
internal static partial class NewApp
{
    private static void Processes(Dictionary<string, string> files, string name, NewAppShape shape)
    {
        var register = $"Add{name.Replace(".", "", StringComparison.Ordinal)}";
        var composes = shape.Composition ? "Composition" : "Host";

        List<string> packages = [];
        if (shape.Jobs && !shape.Composition)
        {
            packages.Add("Levee.Oxbow");
        }
        if (shape.Http)
        {
            packages.Add("Levee.AspNetCore");
        }
        if (shape.Mcp)
        {
            packages.AddRange(["Levee.Mcp", "ModelContextProtocol.AspNetCore"]);
        }
        packages.AddRange(["OpenTelemetry.Extensions.Hosting", "OpenTelemetry.Instrumentation.AspNetCore", "OpenTelemetry.Exporter.OpenTelemetryProtocol"]);
        files[$"src/{name}.Host/{name}.Host.csproj"] = Project("Host", sdk: "Microsoft.NET.Sdk.Web",
            references: [shape.Composition ? $"../{name}.Composition/{name}.Composition.csproj" : $"../{name}.Adapters/{name}.Adapters.csproj"],
            packages: [.. packages]);

        var sources = shape.Jobs ? ", \"Oxbow\"" : "";
        string[] usings =
        [
            "Levee",
            .. shape.Http ? ["Levee.AspNetCore"] : Array.Empty<string>(),
            .. shape.Mcp ? ["Levee.Mcp"] : Array.Empty<string>(),
            .. shape.Composition ? [$"{name}.Composition"] : Registration(name, shape).Usings,
            "OpenTelemetry",
            "OpenTelemetry.Metrics",
            "OpenTelemetry.Trace",
            .. shape.Composition ? Array.Empty<string>() : [$"{name}.Adapters"],
            $"{name}.Host",
        ];
        var registration = shape.Composition
            ? $"builder.Services.{register}(builder.Configuration);"
            : Registration(name, shape).Body("builder.Services", "builder.Configuration", "");
        files[$"src/{name}.Host/Program.cs"] = $$"""
            {{Usings(name, usings)}}
            var builder = WebApplication.CreateBuilder(args);
            {{registration}}{{(shape.Mcp ? "\n// The catalog as MCP tools at /mcp, for the platform's own agents: each call through the pipeline, as the principal Agent makes.\nbuilder.Services.AddMcpServer().WithHttpTransport().WithLeveeOperations(Authentication.Agent);" : "")}}
            // Levee's spans and metric{{(shape.Jobs ? ", Oxbow's" : "")}} and ASP.NET Core's; exported over OTLP to OTEL_EXPORTER_OTLP_ENDPOINT (Aspire's
            // dashboard, the product's collector) when it's set. A request's span names its route, never a value in its path.
            var telemetry = builder.Services.AddOpenTelemetry()
                .WithTracing(t => t.AddSource(LeveeTelemetry.ActivitySourceName{{sources}}).AddAspNetCoreInstrumentation())
                .WithMetrics(m => m.AddMeter(LeveeTelemetry.MeterName{{sources}}).AddAspNetCoreInstrumentation());
            if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            {
                telemetry.UseOtlpExporter();
            }

            var app = builder.Build();
            {{string.Join("\n", (string[])[.. shape.Http ? ["app.MapLeveeOperations(Authentication.Principal);"] : Array.Empty<string>(),
                .. shape.Mcp ? ["app.MapMcp(\"/mcp\");"] : Array.Empty<string>()])}}
            app.Run();

            """;

        var authentication = $$"""
            /// <summary>Who a {{(shape.Http ? "request" : "call")}} runs as. Replace with the app's authentication; until then, everyone is anonymous.</summary>
            internal static class Authentication
            {
            {{string.Join("\n\n", (string[])[
                .. shape.Http ? ["    // Levee's own: the dispatcher answers it 401 for what needs a caller (its own scope, every tenant's).\n    public static Principal? Principal(HttpContext http) => new AnonymousPrincipal();"] : Array.Empty<string>(),
                .. shape.Mcp ? ["    // An MCP call's, as its session authenticated it.\n    public static ValueTask<Principal?> Agent(RequestContext<CallToolRequestParams> request) => ValueTask.FromResult<Principal?>(new AnonymousPrincipal());"] : Array.Empty<string>()])}}
            }
            """;
        string[] authenticationUsings = ["Levee", .. shape.Mcp ? ["ModelContextProtocol.Protocol", "ModelContextProtocol.Server"] : Array.Empty<string>()];
        if (shape.Composition)
        {
            files[$"src/{name}.Host/Authentication.cs"] = $"""
                {Usings(name, authenticationUsings)}
                namespace {name}.Host;

                {authentication}

                """;
            files[$"src/{name}.Composition/{name}.Composition.csproj"] = Project("Composition", references: [$"../{name}.Adapters/{name}.Adapters.csproj"],
                packages: shape.Jobs ? ["Levee.Oxbow"] : null);
            var composition = Registration(name, shape);
            files[$"src/{name}.Composition/{register[3..]}Composition.cs"] = $$"""
                {{Usings(name, composition.Usings)}}
                namespace {{name}}.Composition;

                /// <summary>The registration every process of the app shares; each Host maps its own surfaces and makes its own principals.</summary>
                public static class {{register[3..]}}Composition
                {
                    public static IServiceCollection {{register}}(this IServiceCollection services, IConfiguration configuration)
                    {
                        ArgumentNullException.ThrowIfNull(services);
                        ArgumentNullException.ThrowIfNull(configuration);
                {{composition.Body("services", "configuration", "        ")}}
                        return services;
                    }
                }

                """;
            files[$"src/{name}.Composition/AccessPolicy.cs"] = $$"""
                using Levee;

                namespace {{name}}.Composition;

                {{AccessPolicy}}
                """;
        }
        else
        {
            files[$"src/{name}.Host/AccessPolicy.cs"] = $"""
                {Usings(name, authenticationUsings)}
                namespace {name}.Host;

                {authentication}

                {AccessPolicy}
                """;
        }

        if (shape.Tool)
        {
            files[$"src/{name}.Tool/{name}.Tool.csproj"] = Project("Tool", references: [$"../{name}.Adapters/{name}.Adapters.csproj"], exe: true);
            files[$"src/{name}.Tool/Program.cs"] = $$"""
                using Microsoft.EntityFrameworkCore;
                using {{name}}.Adapters;

                // Run as the database's owner, never the app's role: it creates and alters what the app's role may only use.
                var owner = Environment.GetEnvironmentVariable("ConnectionStrings__Owner")
                    ?? throw new InvalidOperationException("ConnectionStrings__Owner is required: the database's owner, which migrates.");

                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                await db.Database.MigrateAsync();
                Console.WriteLine("Migrated.");

                """;
        }
    }

    /// <summary>The app's registration, as the Host or the Composition project writes it.</summary>
    private static (string[] Usings, Func<string, string, string, string> Body) Registration(string name, NewAppShape shape) => (
        [
            "Levee",
            "Levee.EntityFrameworkCore",
            "Levee.Generated",
            .. shape.Jobs ? ["Levee.Oxbow"] : Array.Empty<string>(),
            "Microsoft.EntityFrameworkCore",
            .. shape.Composition ? ["Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"] : Array.Empty<string>(),
            "Npgsql",
            .. shape.Jobs ? ["Oxbow"] : Array.Empty<string>(),
            $"{name}.Adapters",
        ],
        (services, configuration, indent) => string.Join("\n", ((string[])
        [
            $"var postgres = {configuration}.GetConnectionString(\"Postgres\")",
            "    ?? throw new InvalidOperationException(\"ConnectionStrings:Postgres is required: the app's role, which owns nothing and doesn't bypass row-level security.\");",
            .. shape.Jobs
                ? [$"var jobs = {configuration}.GetConnectionString(\"Jobs\")",
                   "    ?? throw new InvalidOperationException(\"ConnectionStrings:Jobs is required: the jobs role, which works Oxbow's queue and reaches none of the app's tables.\");"]
                : Array.Empty<string>(),
            "",
            $"{services}.AddSingleton(_ => NpgsqlDataSource.Create(postgres));",
            $"{services}.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));",
            $"{services}.AddLeveeOperations({configuration});",
            $"{services}.AddLeveePostgres<AppDbContext>();",
            .. shape.Jobs
                ? ["// Enqueues as the app's role, in the operation's transaction; works the default queue as the jobs role. A process that",
                   "// works no queue only enqueues, and runs none of its jobs.",
                   $"{services}.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o => o.Queues[\"default\"] = new QueueOptions {{ MaxWorkers = 10 }}).AddLeveeJobs();"]
                : Array.Empty<string>(),
            $"{services}.AddSingleton<IAccessPolicy, AccessPolicy>();",
        ]).Select(line => line.Length == 0 ? "" : indent + line)));

    private static string Usings(string name, IEnumerable<string> namespaces) =>
        string.Concat(namespaces.Distinct().OrderBy(n => n.StartsWith(name + ".", StringComparison.Ordinal)).ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => $"using {n};\n"));

    private const string AccessPolicy = """
        /// <summary>
        /// The app's authorization: who may act, and in which scope. Refuses every access it doesn't know, so a new one is
        /// closed until it's written here. A tenant's operation grants a caller whose own tenant is request.Scope.Key.
        /// </summary>
        [Refuses("access.unconfigured")]
        internal sealed class AccessPolicy : IAccessPolicy
        {
            public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
                ValueTask.FromResult(request.Operation.Access switch
                {
                    // Anyone may call what's in no one's scope: it sees no tenant's rows. The platform's scope (every tenant's)
                    // is an operator's, and no caller here belongs to a tenant yet.
                    "anyone" when request.Scope is { Unscoped: true, Key: null } => null,
                    var access => Error.Forbidden("access.unconfigured", $"Nothing grants '{access}' here yet: write it in AccessPolicy."),
                });
        }

        """;
}
