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
            ? $"builder.Services.{register}(builder.Configuration, builder.Environment);"
            : Registration(name, shape).Body("builder.Services", "builder.Configuration", "builder.Environment", "");
        files[$"src/{name}.Host/Program.cs"] = $$"""
            {{Usings(name, usings)}}
            var builder = WebApplication.CreateBuilder(args);
            {{registration}}{{(shape.Mcp ? "\n// The catalog as MCP tools at /mcp: each call through the pipeline, as the caller its request authenticated, made as /ops makes it.\nbuilder.Services.AddMcpServer().WithHttpTransport().WithLeveeOperations(request => ValueTask.FromResult(Authentication.Principal(request.User)));" : "")}}{{(shape.Http ? DevelopmentAuthentication : "")}}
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
            {{string.Join("\n", (string[])[.. shape.Http ? ["app.UseAuthentication();", "app.MapLeveeOperations(http => Authentication.Principal(http.User));"] : Array.Empty<string>(),
                .. shape.Mcp ? ["app.MapMcp(\"/mcp\");"] : Array.Empty<string>()])}}
            app.Run();

            """;

        var authentication = $$"""
            /// <summary>
            /// Who a {{(shape.Http ? "request" : "call")}} runs as, from what the Host's authentication verified{{(shape.Http ? ": in Development, a web's Development sign-in; the app's own (JwtBearer) everywhere else" : "")}}.
            /// {{(shape.Http && shape.Mcp ? "/ops and MCP alike" : shape.Mcp ? "MCP's" : "/ops's")}}: on Levee.Identity, LeveeSignIn.Principal(user) takes its place.
            /// </summary>
            internal static class Authentication
            {
            {{HttpPrincipal}}
            }
            """;
        string[] authenticationUsings = ["Levee", "System.Security.Claims", .. shape.Composition ? [$"{name}.Composition"] : Array.Empty<string>()];
        files[$"src/{name}.Host/Properties/launchSettings.json"] = $$"""
            {
              "profiles": {
                "{{name}}.Host": {
                  "commandName": "Project",
                  "launchBrowser": false,
                  "applicationUrl": "{{GenerateWeb.LaunchUrl}}",
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  }
                }
              }
            }

            """;
        if (shape.Composition)
        {
            files[$"src/{name}.Host/Authentication.cs"] = $"""
                {Usings(name, authenticationUsings)}
                namespace {name}.Host;

                {authentication}

                """;
            // The Host makes the principals the policy here reads; Composition exposes nothing else (LEVEE014).
            files[$"src/{name}.Composition/{name}.Composition.csproj"] = Project("Composition", references: [$"../{name}.Adapters/{name}.Adapters.csproj"],
                packages: shape.Jobs ? ["Levee.Oxbow"] : null, visibleTo: [$"{name}.Host", $"{name}.Tests"]);
            var composition = Registration(name, shape);
            files[$"src/{name}.Composition/{register[3..]}Composition.cs"] = $$"""
                {{Usings(name, composition.Usings)}}
                namespace {{name}}.Composition;

                /// <summary>The registration every process of the app shares; each Host maps its own surfaces and makes its own principals.</summary>
                public static class {{register[3..]}}Composition
                {
                    public static IServiceCollection {{register}}(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
                    {
                        ArgumentNullException.ThrowIfNull(services);
                        ArgumentNullException.ThrowIfNull(configuration);
                        ArgumentNullException.ThrowIfNull(environment);
                {{composition.Body("services", "configuration", "environment", "        ")}}
                        return services;
                    }
                }

                """;
            files[$"src/{name}.Composition/AccessPolicy.cs"] = $$"""
                using Levee;

                namespace {{name}}.Composition;

                {{AccessPolicy(composition: true)}}
                """;
        }
        else
        {
            files[$"src/{name}.Host/AccessPolicy.cs"] = $"""
                {Usings(name, authenticationUsings)}
                namespace {name}.Host;

                {authentication}

                {AccessPolicy(composition: false)}
                """;
        }

        files[$"tests/{name}.Tests/AccessPolicyTests.cs"] = AccessPolicyTests(name, composes);

        if (shape.Tool)
        {
            files[$"src/{name}.Tool/{name}.Tool.csproj"] = Project("Tool", references: [$"../{name}.Adapters/{name}.Adapters.csproj"],
                packages: ["Microsoft.Extensions.Hosting"], exe: true).Replace("</Project>", """
                  <ItemGroup>
                    <!-- Beside the Tool wherever it runs from (its content root): dotnet levee dev, a deploy's image, a shell. -->
                    <None Update="appsettings*.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>
                </Project>
                """, StringComparison.Ordinal);
            files[$"src/{name}.Tool/Program.cs"] = $$"""
                using Levee.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.Hosting;
                using {{name}}.Adapters;

                // Run as the database's owner (Postgres:Logins:owner), never the app's role: it creates and alters what the app's role
                // may only use. Its host gives it the settings and the environment: verified TLS everywhere but Development. Its content
                // root is beside its build, so its appsettings files are read wherever it runs from.
                var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
                await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");

                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                await db.Database.MigrateAsync();
                Console.WriteLine("Migrated.");

                """;
        }
    }

    /// <summary>The app's registration, as the Host or the Composition project writes it.</summary>
    private static (string[] Usings, Func<string, string, string, string, string> Body) Registration(string name, NewAppShape shape) => (
        [
            "Levee",
            "Levee.EntityFrameworkCore",
            "Levee.Generated",
            .. shape.Jobs ? ["Levee.Oxbow"] : Array.Empty<string>(),
            "Microsoft.EntityFrameworkCore",
            .. shape.Composition ? ["Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting"] : Array.Empty<string>(),
            "Npgsql",
            .. shape.Jobs ? ["Oxbow"] : Array.Empty<string>(),
            $"{name}.Adapters",
        ],
        (services, configuration, environment, indent) => string.Join("\n", ((string[])
        [
            "// The app's role (Postgres:Logins:app), which owns nothing and doesn't bypass row-level security" + (shape.Jobs ? "; the jobs role" : "."),
            .. shape.Jobs ? ["// (Postgres:Logins:jobs), which works Oxbow's queue and reaches none of the app's tables."] : Array.Empty<string>(),
            "// Both on Postgres:Host, over verified TLS outside Development (Postgres:RootCertificate, the CA's path, where the server's",
            "// certificate doesn't chain to the OS's trust store). Unset, the Host refuses to start, naming what sets them: dotnet levee dev.",
            $"{services}.AddSingleton(_ => LeveeDataSource.Create({configuration}, {environment}, \"app\"));",
            $"{services}.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));",
            $"{services}.AddLeveeOperations({configuration});",
            $"{services}.AddLeveePostgres<AppDbContext>();",
            .. shape.Jobs
                ? ["// Enqueues as the app's role, in the operation's transaction; works the default queue as the jobs role. A process that",
                   "// works no queue only enqueues, and runs none of its jobs.",
                   $"{services}.AddLeveeOxbow(_ => LeveeDataSource.Create({configuration}, {environment}, \"jobs\"), o => o.Queues[\"default\"] = new QueueOptions {{ MaxWorkers = 10 }}).AddLeveeJobs();"]
                : Array.Empty<string>(),
            $"{services}.AddSingleton<IAccessPolicy, AccessPolicy>();",
        ]).Select(line => line.Length == 0 ? "" : indent + line)));

    private static string Usings(string name, IEnumerable<string> namespaces) =>
        string.Concat(namespaces.Distinct().OrderBy(n => n.StartsWith(name + ".", StringComparison.Ordinal)).ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => $"using {n};\n"));

    /// <summary>The Host's Development authentication, refused at start anywhere else.</summary>
    private const string DevelopmentAuthentication = """

        // Who a request runs as: in Development, the token a web's Development sign-in made (the fields its form asks, each a
        // claim, no password), until the app's own takes its place (JwtBearer with MapInboundClaims = false, validating its
        // identity provider's tokens, whose claims keep their names); it refuses to start outside Development. Either way,
        // Authentication.Principal makes the caller from the claims.
        var authentication = builder.Services.AddAuthentication();
        if (builder.Environment.IsDevelopment())
        {
            authentication.AddLeveeDevelopment();
        }
        """;

    private const string HttpPrincipal = """
            // A caller signed in is a member of their tenant, by the claims sub and tenant: the app's shape, which each web's
            // Development sign-in asks for by the same names. One who isn't is Levee's own anonymous caller, answered 401 for
            // what needs a caller. Null answers 401: signed in, but naming no tenant.
            public static Principal? Principal(ClaimsPrincipal? user)
            {
                if (user?.Identity?.IsAuthenticated != true)
                {
                    return new AnonymousPrincipal();
                }
                var subject = user.FindFirstValue("sub");
                var tenant = user.FindFirstValue("tenant");
                return string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(tenant) ? null : new Member(subject, tenant);
            }
        """;

    // The Host's own types are public for its tests, which see none of its internals. The Composition project's are
    // internal, seen by the Host and the tests (InternalsVisibleTo).
    private static string AccessPolicy(bool composition) => (composition
        ? """
        /// <summary>A tenant's member, as the Host's authentication verified them: the Host makes it, and sees it (InternalsVisibleTo).</summary>
        internal sealed record Member(string Subject, string Tenant) : Principal(Subject);
        """
        : """
        /// <summary>A tenant's member, as the Host's authentication verified them: public, as a principal the Host's tests send as is.</summary>
        public sealed record Member(string Subject, string Tenant) : Principal(Subject);
        """) + "\n" + Policy(composition ? "internal" : "public");

    /// <summary>
    /// The default policy's own tests: no rule can know an app's tenancy, so these are what fail when a grant stops holding a
    /// member to their own tenant.
    /// </summary>
    private static string AccessPolicyTests(string name, string composes) => $$"""
        using Levee;
        using Levee.Testing;
        using {{name}}.{{composes}};

        namespace {{name}}.Tests;

        /// <summary>
        /// The access policy is the app's, so no rule of Levee's knows whose scope a caller may act in: these do. A grant the
        /// policy gains gets its tests here, the scope it's for and the scopes it isn't.
        /// </summary>
        public sealed class AccessPolicyTests
        {
            private static readonly Member Ada = new("ada", "acme");

            private static async Task<Error?> Authorize(string access, Principal principal, WorkScope scope) =>
                await new AccessPolicy().AuthorizeAsync(AccessRequests.For(access, principal, scope), TestContext.Current.CancellationToken);

            [Fact]
            public async Task A_member_acts_in_their_own_tenants_scope() =>
                Assert.Null(await Authorize("member", Ada, new WorkScope("acme", ReadOnly: false)));

            [Fact]
            public async Task A_member_is_refused_another_tenants_scope() =>
                Assert.Equal((ErrorKind.Forbidden, "access.denied"), await Authorize("member", Ada, new WorkScope("globex", ReadOnly: false)) is { } refused ? (refused.Kind, refused.Code) : default);

            [Fact]
            public async Task A_member_is_refused_every_tenants_scope_which_is_an_operators() =>
                Assert.Equal(ErrorKind.Forbidden, (await Authorize("member", Ada, new WorkScope(null, ReadOnly: true)))?.Kind);

            [Fact]
            public async Task An_access_nothing_grants_is_refused_until_its_written_here() =>
                Assert.Equal("access.unconfigured", (await Authorize("operator", Ada, new WorkScope("acme", ReadOnly: true)))?.Code);

            [Fact]
            public async Task Anyone_is_granted_no_ones_scope_alone()
            {
                var anonymous = new AnonymousPrincipal();

                Assert.Null(await Authorize("anyone", anonymous, new WorkScope(null, ReadOnly: true) { Unscoped = true }));
                Assert.NotNull(await Authorize("anyone", anonymous, new WorkScope("acme", ReadOnly: true)));
                Assert.NotNull(await Authorize("anyone", anonymous, new WorkScope(null, ReadOnly: true)));
            }

            [Fact]
            public async Task No_caller_is_refused_as_unauthenticated_not_forbidden() =>
                Assert.Equal(ErrorKind.Unauthenticated, (await Authorize("member", new AnonymousPrincipal(), new WorkScope("acme", ReadOnly: true)))?.Kind);
        }

        """;

    private static string Policy(string visibility) => $$"""

        /// <summary>
        /// The app's authorization: who may act, and in which scope. Refuses every access it doesn't know, so a new one is
        /// closed until it's written here. A tenant's operation grants a caller whose own tenant is request.Scope.Key, which
        /// AccessPolicyTests holds it to. No caller is 401, and a caller it doesn't grant 403.
        /// </summary>
        [Refuses("access.denied", "access.unconfigured")]
        {{visibility}} sealed class AccessPolicy : IAccessPolicy
        {
            public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
                ValueTask.FromResult((request.Operation.Access, request.Principal) switch
                {
                    // Anyone may call what's in no one's scope: it sees no tenant's rows. The platform's scope (every tenant's)
                    // is an operator's, and no operator is written here yet.
                    ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
                    ("member", Member member) when request.Scope is { Platform: false, Key: { } tenant } && tenant == member.Tenant => null,
                    (var access, AnonymousPrincipal) => Error.Unauthenticated($"'{access}' needs a caller who's signed in: sign in first."),
                    ("member", Member) => Error.Forbidden("access.denied", "A member acts in their own tenant's scope only."),
                    var (access, _) => Error.Forbidden("access.unconfigured", $"Nothing grants '{access}' here yet: write it in AccessPolicy."),
                });
        }

        """;
}
