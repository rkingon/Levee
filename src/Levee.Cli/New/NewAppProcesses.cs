namespace Levee.Cli;

/// <summary>
/// The scaffold's processes as its shape asks: the Host (HTTP, MCP or both, composing itself or taking the Composition
/// project's registration), and the owner's Tool.
/// </summary>
internal static partial class NewApp
{
    private static void Processes(Dictionary<string, string> files, string name, NewAppShape shape)
    {
        var register = Register(name);
        var composes = shape.Composition ? "Composition" : "Host";

        List<string> packages = [];
        if (shape.Jobs && !shape.Composition)
        {
            packages.Add("Levee.Oxbow");
        }
        // Every Host answers its orchestrator's probes, whatever surface it serves.
        packages.Add("Levee.AspNetCore");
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
            "Levee.AspNetCore",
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
                .. shape.Mcp ? ["app.MapMcp(\"/mcp\");"] : Array.Empty<string>(),
                "// /health/live and /health/ready, for the orchestrator's probes, which carry no credential: each answers its status alone.",
                "app.MapLeveeHealth().AllowAnonymous();"])}}
            app.Run();

            """;

        var authentication = $$"""
            /// <summary>
            /// Who a {{(shape.Http ? "request" : "call")}} runs as, from what the Host's authentication verified{{(shape.Http ? ": in Development, a web's Development sign-in; anywhere else, none until the app's own (JwtBearer) is added, so every caller there is anonymous" : "")}}.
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
                packages: shape.Jobs ? ["Levee.Oxbow"] : null, visibleTo: [$"{name}.Host", $"{name}.PipelineTests"]);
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

                {{AccessPolicy(composition: true, shape.Jobs)}}
                """;
        }
        else
        {
            files[$"src/{name}.Host/AccessPolicy.cs"] = $"""
                {Usings(name, authenticationUsings)}
                namespace {name}.Host;

                {authentication}

                {AccessPolicy(composition: false, shape.Jobs)}
                """;
        }

        files[$"tests/{name}.PipelineTests/AccessPolicyTests.cs"] = AccessPolicyTests(name, composes, shape.Jobs);
        if (shape.Jobs)
        {
            files[$"tests/{name}.PipelineTests/JobPrincipalsTests.cs"] = JobPrincipalsTests(name, composes);
        }

        if (shape.Tool)
        {
            // With a Composition, the Tool calls its registration as a Host does, to read the drains it declares.
            files[$"src/{name}.Tool/{name}.Tool.csproj"] = Project("Tool", references: [$"../{name}.Adapters/{name}.Adapters.csproj",
                    .. shape.Composition ? [$"../{name}.Composition/{name}.Composition.csproj"] : Array.Empty<string>()],
                packages: [.. shape.Jobs ? ["Levee.Oxbow"] : Array.Empty<string>(), "Microsoft.Extensions.Hosting"], exe: true).Replace("</Project>", """
                  <ItemGroup>
                    <!-- Beside the Tool wherever it runs from (its content root): dotnet levee dev, a deploy's image, a shell. -->
                    <None Update="appsettings*.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>
                </Project>
                """, StringComparison.Ordinal);
            files[$"src/{name}.Tool/Program.cs"] = Tool(name, shape);
        }
    }

    /// <summary>The Composition's registration, as the Host and the Tool call it.</summary>
    private static string Register(string name) => $"Add{name.Replace(".", "", StringComparison.Ordinal)}";

    /// <summary>
    /// The owner's work, every deploy, in the order docs/postgres.md's Tool runs it: the migrations, Oxbow's tables, the roles the
    /// Hosts connect as, then the modules, the leads and every role's grants in one transaction.
    /// </summary>
    private static string Tool(string name, NewAppShape shape)
    {
        string[] usings =
        [
            "Levee",
            "Levee.EntityFrameworkCore",
            "Levee.Generated",
            .. shape.Jobs ? ["Levee.Oxbow"] : Array.Empty<string>(),
            "Microsoft.EntityFrameworkCore",
            "Microsoft.Extensions.Hosting",
            "Npgsql",
            $"{name}.Adapters",
            .. shape.ApiAccess ? [$"{name}.Contracts"] : Array.Empty<string>(),
            .. shape.Composition ? [$"{name}.Composition", "Microsoft.Extensions.DependencyInjection"] : Array.Empty<string>(),
        ];
        var jobs = shape.Jobs;
        return $$""""
            {{Usings(name, usings)}}
            // Run as the database's owner (Postgres:Logins:owner), never the app's role: it creates and alters what the app's role
            // may only use. Its host gives it the settings and the environment: verified TLS everywhere but Development. Its content
            // root is beside its build, so its appsettings files are read wherever it runs from. Each step is safe to run again, so
            // every deploy runs all of them and the database comes up to the code.
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
            await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");

            // The roles the Hosts connect as, by the logins they're given (dotnet levee dev gives this Tool the same).
            var app = builder.Configuration["Postgres:Logins:app:Username"] ?? "app";{{(jobs ? """

            var jobs = builder.Configuration["Postgres:Logins:jobs:Username"] ?? "jobs";
            """ : "")}}{{(shape.Composition ? $$"""

            // Each drain's role, by the login the app's registration names for it, read as a Host composes it: a login merely in the
            // settings is granted nothing, and one the registration names is granted as the role its settings give it.
            var registered = new ServiceCollection();
            registered.{{Register(name)}}(builder.Configuration, builder.Environment);
            (string Login, string Role)[] drains = [.. LeveeOwnerPlan.Of(registered).DrainLogins.Select(l => (l, builder.Configuration[$"Postgres:Logins:{l}:Username"]
                ?? throw new InvalidOperationException($"The app's registration declares a drain with the login {l}, which the settings don't name (Postgres:Logins:{l}:Username). Fix: give it its role's name there, as the Hosts are given it.")))];
            """ : "")}}

            // The app's migrations first: the first makes Levee's schema, which every step after it needs.
            using (LeveeOwner.Run())
            {
                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                await db.Database.MigrateAsync();
            }
            await using var connection = await owner.OpenConnectionAsync();{{(jobs ? """


            // Oxbow's tables and Levee's guard on them: installed the first time, migrated to this release's after.
            await using (var jobsSchema = new NpgsqlCommand(LeveeJobsSchema.Create(), connection))
            {
                await jobsSchema.ExecuteNonQueryAsync();
            }
            """ : "")}}

            // The app's logins, made the first time and held every deploy to what the grants accept: no superuser, no bypassing
            // row-level security, no making roles or databases. A role this Tool makes gets the password it's given for that
            // login, where it's given one; a role already there keeps its own, since changing one under running Hosts is the
            // deployment's step. Then, in the same transaction so all hold or none: the modules of Levee's own the app composes,
            // installed the first time and brought up to their package's release after;{{(shape.ApiAccess ? "\n// the credential leads the Host composes with, from its one declaration;" : "")}}
            // and Levee's grants, which reset the app's role to its allow-list with each module's functions{{(jobs ? ";\n// then Oxbow's, which follow them" : "")}}{{(shape.Composition ? ";\n// then the drains' roles the app declares, and what a drain no longer declared was granted, taken back" : "")}}.
            (string Login, string Role)[] logins = [("app", app){{(jobs ? ", (\"jobs\", jobs)" : "")}}{{(shape.Composition ? ", .. drains" : "")}}];
            await using (var setup = await connection.BeginTransactionAsync())
            {
                foreach (var (login, role) in logins)
                {
                    if (builder.Configuration[$"Postgres:Logins:{login}:Password"] is { Length: > 0 } password)
                    {
                        // Read by the server from the transaction's own settings, so the password is in no statement's text.
                        await using var given = new NpgsqlCommand("select set_config('tool.role', $1, true), set_config('tool.password', $2, true)", connection, setup)
                        {
                            Parameters = { new() { Value = role }, new() { Value = password } },
                        };
                        await given.ExecuteNonQueryAsync();
                        await using var made = new NpgsqlCommand("""
                            do $made$
                            begin
                              if not exists (select from pg_catalog.pg_roles where rolname = current_setting('tool.role')) then
                                execute format('create role %I login password %L', current_setting('tool.role'), current_setting('tool.password'));
                              end if;
                            end $made$
                            """, connection, setup);
                        await made.ExecuteNonQueryAsync();
                    }
                }
                await using var grants = new NpgsqlCommand($"""
                    {LeveeSchema.Roles([.. logins.Select(l => l.Role)])}
                    {LeveeSchema.Modules(LeveeComposition.Modules)}{{(shape.ApiAccess ? $"\n        {{LeveeSchema.CredentialLeads({Credentials(name)}.Leads)}}" : "")}}
                    {LeveeSchema.Grants(app)}{{(jobs ? "\n        {LeveeJobsSchema.Grants(app, jobs)}" : "")}}{{(shape.Composition ? "\n        {LeveeSchema.Drains([.. drains.Select(d => d.Role)])}" : "")}}
                    """, connection, setup);
                try
                {
                    await grants.ExecuteNonQueryAsync();
                }
                // What this command refuses (a schema no Host would start on) is the deploy's to fix: said as its one line, the
                // problem and its Fix, and the run failed with this transaction rolled back.
                catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.RaiseException)
                {
                    Console.Error.WriteLine(refused.Hint is { Length: > 0 } hint ? $"{refused.MessageText} {hint}" : refused.MessageText);
                    Environment.ExitCode = 1;
                    return;
                }
                await setup.CommitAsync();
            }
            Console.WriteLine("Migrated.");

            """";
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
            $"{name}.Contracts",
        ],
        (services, configuration, environment, indent) => string.Join("\n", ((string[])
        [
            "// The app's role (Postgres:Logins:app), which owns nothing and doesn't bypass row-level security" + (shape.Jobs ? "; the jobs role" : "."),
            .. shape.Jobs ? ["// (Postgres:Logins:jobs), which works Oxbow's queue and reaches none of the app's tables."] : Array.Empty<string>(),
            "// Both on Postgres:Host, over verified TLS outside Development (Postgres:RootCertificate, the CA's path, where the server's",
            "// certificate doesn't chain to the OS's trust store). Unset, the Host refuses to start, naming what sets them: dotnet levee dev.",
            $"{services}.AddSingleton(_ => LeveeDataSource.Create({configuration}, {environment}, \"app\"));",
            $"{services}.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));",
            "// A person belongs to tenants by membership, Levee's table, which the database holds them to: each role here, the access",
            "// words it grants, the first the top one, which no change leaves a tenant without." + (shape.ApiAccess ? " The prefixes of the credentials it" : ""),
            .. shape.ApiAccess
                ? (string[])[$"// hands out (API keys, clients) are its own, declared once in {NewApp.Credentials(name)}.",
                   $"{services}.AddLeveeOperations({configuration}, o => o.Membership(m => m.Role(\"owner\", \"owner\", \"member\").Role(\"member\", \"member\"))",
                   $"    .CredentialLeads({NewApp.Credentials(name)}.Leads));"]
                : (string[])[$"{services}.AddLeveeOperations({configuration}, o => o.Membership(m => m.Role(\"owner\", \"owner\", \"member\").Role(\"member\", \"member\")));"],
            $"{services}.AddLeveePostgres<AppDbContext>();",
            .. shape.Jobs
                ? ["// Enqueues as the app's role, in the operation's transaction; works the default queue as the jobs role. A process that",
                   "// works no queue only enqueues, and runs none of its jobs.",
                   $"{services}.AddLeveeOxbow(_ => LeveeDataSource.Create({configuration}, {environment}, \"jobs\"), o => o.Queues[\"default\"] = new QueueOptions {{ MaxWorkers = 10 }}).AddLeveeJobs();"]
                : Array.Empty<string>(),
            $"{services}.AddSingleton<IAccessPolicy, AccessPolicy>();",
            .. shape.Jobs ? [$"{services}.AddSingleton<IJobPrincipals, JobPrincipals>();"] : Array.Empty<string>(),
        ]).Select(line => line.Length == 0 ? "" : indent + line)));

    private static string Usings(string name, IEnumerable<string> namespaces) =>
        string.Concat(namespaces.Distinct().OrderBy(n => n.StartsWith(name + ".", StringComparison.Ordinal)).ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => $"using {n};\n"));

    /// <summary>The Host's Development authentication, registered in Development alone.</summary>
    private const string DevelopmentAuthentication = """

        // Who a request runs as: in Development, the token a web's Development sign-in made (the fields its form asks, each a
        // claim, no password), until the app's own takes its place (JwtBearer with MapInboundClaims = false, validating its
        // identity provider's tokens, whose claims keep their names). Registered anywhere else, the Host would refuse to start;
        // so elsewhere, until then, it has no scheme: every caller is anonymous, and only what anyone may run answers. Either way,
        // Authentication.Principal makes the caller from the claims.
        var authentication = builder.Services.AddAuthentication();
        if (builder.Environment.IsDevelopment())
        {
            authentication.AddLeveeDevelopment();
        }
        """;

    private const string HttpPrincipal = """
            // A caller signed in is a member, by the claim sub alone: where they belong is their memberships, never a claim the
            // token carries. One who isn't is Levee's own anonymous caller, answered 401 for what needs a caller. Null answers
            // 401: signed in, but naming no subject.
            public static Principal? Principal(ClaimsPrincipal? user)
            {
                if (user?.Identity?.IsAuthenticated != true)
                {
                    return new AnonymousPrincipal();
                }
                return user.FindFirstValue("sub") is { } subject && !string.IsNullOrWhiteSpace(subject) ? new Member(subject) : null;
            }
        """;

    // The Host's own types are public for its tests, which see none of its internals. The Composition project's are
    // internal, seen by the Host and the tests (InternalsVisibleTo).
    private static string AccessPolicy(bool composition, bool jobs) => (composition
        ? """
        /// <summary>
        /// A person signed in, a member of the tenants their memberships name: the Host makes it, and sees it (InternalsVisibleTo).
        /// The record Levee.Identity's sign-in makes too (LeveeSignIn.Principal), once the app moves to it.
        /// </summary>
        [SignedIn(Caller.Person)]
        internal sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
        """
        : """
        /// <summary>
        /// A person signed in, a member of the tenants their memberships name: public, as a principal the Host's tests send as is.
        /// The record Levee.Identity's sign-in makes too (LeveeSignIn.Principal), once the app moves to it.
        /// </summary>
        [SignedIn(Caller.Person)]
        public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
        """) + "\n" + Policy(composition ? "internal" : "public", jobs) + (jobs ? JobPrincipals(composition ? "internal" : "public") : "");

    /// <summary>
    /// The default policy's own tests: no rule can know an app's grants, so these are what fail when one widens. Which tenant a
    /// member may act in is the database's (their membership), which the app's pipeline tests show.
    /// </summary>
    private static string AccessPolicyTests(string name, string composes, bool jobs) => $$"""
        using Levee;
        using Levee.Testing;
        using {{name}}.{{composes}};

        namespace {{name}}.PipelineTests;

        /// <summary>
        /// The access policy is the app's, so no rule of Levee's knows what a caller may do: these do. A grant the policy gains
        /// gets its tests here, the scope it's for and the scopes it isn't.
        /// </summary>
        public sealed class AccessPolicyTests
        {
            private static readonly Member Ada = new("ada");

            private static async Task<Error?> Authorize(string access, Principal principal, WorkScope scope) =>
                await new AccessPolicy().AuthorizeAsync(AccessRequests.For(access, principal, scope), TestContext.Current.CancellationToken);

            [Fact]
            public async Task A_member_is_granted_a_tenants_scope_which_the_database_holds_to_their_membership() =>
                Assert.Null(await Authorize("member", Ada, new WorkScope("acme", ReadOnly: false)));

            [Fact]
            public async Task An_owners_work_is_granted_only_where_the_database_checks_their_role()
            {
                Assert.Null(await Authorize("owner", Ada, new WorkScope("acme", ReadOnly: false)));
                Assert.Null(await Authorize("owner", Ada, new WorkScope(null, ReadOnly: false) { Parent = "globex" }));
                Assert.Equal("access.unconfigured", (await Authorize("owner", Ada, new WorkScope(null, ReadOnly: false)))?.Code);
                Assert.Equal("access.unconfigured", (await Authorize("owner", Ada, new WorkScope(null, ReadOnly: false) { Unscoped = true }))?.Code);
                Assert.Equal("access.unconfigured", (await new AccessPolicy().AuthorizeAsync(
                    AccessRequests.For("owner", Ada, new WorkScope("acme", ReadOnly: false), Join.Invited), TestContext.Current.CancellationToken))?.Code);
            }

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
                Assert.Equal(ErrorKind.Unauthenticated, (await Authorize("member", new AnonymousPrincipal(), new WorkScope("acme", ReadOnly: true)))?.Kind);{{(jobs ? """


                [Fact]
                public async Task A_job_nothing_restores_is_refused_naming_where_its_restored() =>
                    Assert.Contains("IJobPrincipals", (await Authorize("member", new JobPrincipal("ada", System: false), new WorkScope("acme", ReadOnly: false)))?.Message, StringComparison.Ordinal);
            """ : "")}}
        }

        """;

    /// <summary>Who a job runs as: no rule can know an app's principals, so these hold JobPrincipals to the member who enqueued it.</summary>
    private static string JobPrincipalsTests(string name, string composes) => $$"""
        using Levee;
        using {{name}}.{{composes}};

        namespace {{name}}.PipelineTests;

        public sealed class JobPrincipalsTests
        {
            private static async Task<Principal> Restore(JobPrincipal job) => await new JobPrincipals().RestoreAsync(job, TestContext.Current.CancellationToken);

            [Fact]
            public async Task A_members_job_runs_as_that_member_held_to_their_membership_as_it_is_then() =>
                Assert.Equal(new Member("ada"), await Restore(new JobPrincipal("ada", System: false) { Member = true }));

            [Fact]
            public async Task The_platforms_own_job_runs_as_itself()
            {
                var job = new JobPrincipal("levee.system", System: true);

                Assert.Same(job, await Restore(job));
            }
        }

        """;

    private static string Policy(string visibility, bool jobs) => $$"""

        /// <summary>
        /// The app's authorization: who may act, and in which scope. Refuses every access it doesn't know, so a new one is
        /// closed until it's written here. A member is granted by their kind: the database admits them only to a tenant they
        /// belong to, by what their role there grants (scope.member, scope.role), so no tenant comparison is the policy's.
        /// No caller is 401, and a caller it doesn't grant 403 (access.unconfigured). Where a caller may act at all is Levee's,
        /// judged before this is asked: a member sending a platform operation (every tenant's rows) is scope.member, whatever
        /// this grants.
        /// </summary>
        [Refuses("access.unconfigured")]
        {{visibility}} sealed class AccessPolicy : IAccessPolicy
        {
            public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
                ValueTask.FromResult((request.Operation.Access, request.Principal) switch
                {
                    // Anyone may call what's in no one's scope: it sees no tenant's rows. The platform's scope (every tenant's)
                    // is an operator's, and no operator is written here yet.
                    ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
                    // In a tenant, the database holds a member to their membership and its role; in no one's scope, to nothing.
                    ("member", Member) => null,
                    // An owner's work is a tenant's or a parent's (an organization's, at its level), where the database checks their
                    // role there: never across every scope or in no one's, or a write that makes its caller a member, whose role is
                    // the one it joins as.
                    ("owner", Member) when (request.Scope.Key ?? request.Scope.Parent) is not null && request.Operation.Joins == Join.None => null,
                    // A module's own words, as its grant (IAccessGrants) decided them: an arm above this one refuses what it grants.
                    _ when request.ModuleGranted => null,
                    (var access, AnonymousPrincipal) => Error.Unauthenticated($"'{access}' needs a caller who's signed in: sign in first."),
                    {{(jobs ? JobArm + "\n            " : "")}}var (access, _) => Error.Forbidden("access.unconfigured", $"Nothing grants '{access}' here yet: write it in AccessPolicy."),
                });
        }

        """;

    // A job or a process's step runs as whoever enqueued it, as JobPrincipals restores them: what reaches the policy as the
    // job itself is the platform's, or someone JobPrincipals doesn't restore.
    private const string JobArm = """
        (var access, JobPrincipal) => Error.Forbidden("access.unconfigured", $"Nothing grants '{access}' to this job, which runs as the app's IJobPrincipals "
                        + "(JobPrincipals) restores whoever enqueued it: a member as their Member, anyone else as the job itself. Fix: restore them in JobPrincipals; "
                        + $"the platform's own work is granted here, (\"{access}\", JobPrincipal {{ System: true }}) => null."),
        """;

    private static string JobPrincipals(string visibility) => $$"""

        /// <summary>
        /// Who a job or a process's step runs as: a member's as that member, held to their membership as it is when it runs; the
        /// platform's own as itself. JobPrincipalsTests holds it to that.
        /// </summary>
        {{visibility}} sealed class JobPrincipals : IJobPrincipals
        {
            public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
                ValueTask.FromResult<Principal>(job.Member ? new Member(job.Subject) : job);
        }

        """;
}
