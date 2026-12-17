namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Theory]
    [InlineData("public")]
    [InlineData("current_user")]
    public async Task Db_grants_refuses_a_jobs_role_postgres_reads_as_someone_else(string jobs)
    {
        var refused = await Run(_dir, "db", "grants", "app", "--jobs-role", jobs);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains($"\"{jobs}\" isn't a role a grant can name", refused.Error, StringComparison.Ordinal);
        Assert.Empty(refused.Output);
    }

    /// <summary>An app of a Composition, a Host and a pipeline test project, each with the source given, or none.</summary>
    private string LeadsApp(string name, string composition, string? tests = null, string? migration = null)
    {
        var root = Path.Combine(_dir, name);
        foreach (var (project, role, source) in new[] { ("Acme.Composition", "Composition", composition), ("Acme.Host", "Host", "class Program;"),
            ("Acme.PipelineTests", "PipelineTest", tests ?? "class Fixture;"), ("Acme.Adapters", "Adapters", migration ?? "class Context;") })
        {
            Directory.CreateDirectory(Path.Combine(root, "src", project));
            File.WriteAllText(Path.Combine(root, "src", project, $"{project}.csproj"),
                $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><LeveeRole>{role}</LeveeRole></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(root, "src", project, "Code.cs"), source);
        }
        File.WriteAllText(Path.Combine(root, "Acme.slnx"), "<Solution>" + string.Concat(new[] { "Acme.Composition", "Acme.Host", "Acme.PipelineTests", "Acme.Adapters" }
            .Select(p => $"<Project Path=\"src/{p}/{p}.csproj\" />")) + "</Solution>");
        return root;
    }

    [Fact]
    public async Task Db_leads_prints_the_leads_the_composition_declares_and_nothing_where_it_cant_read_them_whole()
    {
        const string Composed = """
            // o.CredentialLeads(new CredentialLeads { ApiKeys = new("commentk_") }) is no declaration.
            services.AddLeveeOperations(configuration, o => o.CredentialLeads(new CredentialLeads { RegisteredClients = new("acme_", "lvs_"), ApiKeys = new("acmek_") }));
            """;
        // A migration's write of leads the app has since moved off is never the composition's.
        const string Historic = """
            [Migration("1_Leads")] class Leads { void Up(MigrationBuilder b) => b.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new("oldk_") })); }
            """;
        var printed = await Run(LeadsApp("composed", Composed, migration: Historic), "db", "leads");
        Assert.Equal((0, Levee.EntityFrameworkCore.LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("acme_", "lvs_"), ApiKeys = new("acmek_") }) + "\n"),
            (printed.Code, printed.Output.ReplaceLineEndings("\n")));

        // The leads passed by name, from the one property declaring them.
        const string Named = """
            private static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new("acme_") };
            static void Add(IServiceCollection services) => services.AddLeveeOperations(configuration, o => o.Staff().CredentialLeads(Leads));
            """;
        Assert.Contains("('registered_client', 'acme_', true)", (await Run(LeadsApp("named", "class Composition {\n" + Named + "\n}"), "db", "leads")).Output, StringComparison.Ordinal);
        Assert.Contains("('registered_client', 'other_', true)", (await Run(LeadsApp("qualified", """
            class Elsewhere { public static CredentialLeads Leads => new CredentialLeads { RegisteredClients = new("other_") }; }
            class Composition { private static CredentialLeads Leads { get; } = Make(); void Add() => services.AddLeveeOperations(configuration, o => o.CredentialLeads(Elsewhere.Leads)); }
            """), "db", "leads")).Output, StringComparison.Ordinal);

        foreach (var (name, composition, tests) in new (string, string, string?)[]
        {
            // The migration's leads alone, or a pipeline fixture's composing a Host of its own, aren't the app's composition.
            ("historic", "class Composition;", null),
            ("tested", "class Composition;", Composed),
            // A lead's literal kept as written: "acme _" is no lead, never acme_.
            ("spaced", Composed.Replace("\"acme_\"", "\"acme _\"", StringComparison.Ordinal), null),
            ("escaped", Composed.Replace("\"acme_\"", "\"acme\\u005f\"", StringComparison.Ordinal), null),
            ("conditional", "#if false\n" + Composed + "\n#endif", null),
            ("spaced-directive", "# if false\n" + Composed + "\n# endif", null),
            ("conditional-named", "class Composition {\n# if false\n" + Named + "\n# endif\n}", null),
            ("unnamed", "o => o.CredentialLeads(Leads);", null),
            // Bound to the member its own class declares: another class's of the same name is no part of it, and one it can't read
            // whole is unreadable.
            ("elsewhere", """
                class Computed { public static CredentialLeads Leads { get; } = Make(); }
                class Literal { public static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new("acme_") }; }
                class Composition { void Add() => services.AddLeveeOperations(configuration, o => o.CredentialLeads(Computed.Leads)); }
                """, null),
            ("nested", """
                class Composition
                {
                    static CredentialLeads Leads => Make();
                    class Inner { static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new("acme_") }; }
                    void Add() => services.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));
                }
                """, null),
            ("local", """
                class Composition
                {
                    static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new("acme_") };
                    void Add() { var Leads = Make(); services.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads)); }
                }
                """, null),
            ("shadowed", """
                class Composition
                {
                    static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new("acme_") };
                    void Add(CredentialLeads Leads) => services.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));
                }
                """, null),
            ("computed", "o => o.CredentialLeads(new CredentialLeads { ApiKeys = new(Prefix) });", null),
            ("two", Composed + Composed.Replace("acmek_", "otherk_", StringComparison.Ordinal), null),
        })
        {
            var refused = await Run(LeadsApp(name, composition, tests, Historic), "db", "leads");
            Assert.Equal((name, 1, ""), (name, refused.Code, refused.Output));
            Assert.Contains(name switch
            {
                "spaced" => "The credential lead 'acme _'",
                "conditional" or "spaced-directive" or "conditional-named" => "declares its credential leads on a condition",
                // None declared at all: the app composes no API access, whose leads these are.
                "historic" or "tested" => "declares no credential leads, so there are none to write",
                _ => "declares no credential leads dev can read",
            }, refused.Error, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Leads declared on a condition at runtime are one way's: the database holds one set, so dev prints none and says why. Only
    /// a declaration in the lambda the registration is passed itself is read; one kept apart runs when something else calls it.
    /// </summary>
    [Fact]
    public async Task Db_leads_prints_nothing_for_leads_declared_on_a_condition_or_apart_from_the_registration()
    {
        const string Leads = "new CredentialLeads { RegisteredClients = new(\"acme_\") }";
        const string Field = $"static CredentialLeads Leads = {Leads};";
        string In(string body) => $"class Composition\n{{\n{Field}\nvoid Add(IServiceCollection services, WebApplicationBuilder builder)\n{{\n{body}\n}}\n}}";
        foreach (var (name, body) in new (string, string)[]
        {
            ("if-braced", $"if (builder.Environment.IsDevelopment())\n{{\n    services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));\n}}"),
            ("if-braceless", $"if (builder.Environment.IsDevelopment()) services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("if-generic-chain", $"if (dev) services.AddSingleton<IClock, SystemClock>().AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("if-inside", $"services.AddLeveeOperations(configuration, o => {{ if (builder.Environment.IsDevelopment()) o.CredentialLeads({Leads}); }});"),
            ("else", $"if (production) {{ }} else services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("ternary", $"services.AddLeveeOperations(configuration, dev ? o => o.CredentialLeads({Leads}) : null);"),
            ("null-conditional", $"services.AddLeveeOperations(configuration, o => options?.CredentialLeads({Leads}));"),
            ("and", $"_ = dev && services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads})) is not null;"),
            ("case", $"switch (mode) {{ case \"dev\": services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads})); break; }}"),
            ("loop", $"foreach (var mode in modes) {{ services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads})); }}"),
            ("early-return", $"if (!builder.Environment.IsDevelopment()) return;\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("early-return-inside", $"services.AddLeveeOperations(configuration, o => {{ if (!dev) {{ return; }} o.CredentialLeads({Leads}); }});"),
            ("caught", $"try {{ if (!dev) throw new InvalidOperationException(); services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads})); }} catch (InvalidOperationException) {{ }}"),
            ("preprocessor", $"#if DEBUG\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));\n#endif"),
        })
        {
            var refused = await Run(LeadsApp(name, In(body)), "db", "leads");
            Assert.Equal((name, 1, ""), (name, refused.Code, refused.Output));
            Assert.Contains("declares its credential leads on a condition", refused.Error, StringComparison.Ordinal);
        }

        // Apart from the registration, or the member it names given another value somewhere: what it runs with isn't read.
        foreach (var (name, body, members) in new (string, string, string)[]
        {
            ("callback", $"Action<LeveeOptions> configure = o => o.CredentialLeads({Leads});\nservices.AddLeveeOperations(configuration, dev ? configure : null);", ""),
            ("nested-lambda", $"services.AddLeveeOperations(configuration, o => {{ Action apply = () => o.CredentialLeads({Leads}); if (dev) apply(); }});", ""),
            ("local-function", $"services.AddLeveeOperations(configuration, o => {{ void Apply() {{ o.CredentialLeads({Leads}); }} if (dev) Apply(); }});", ""),
            ("wrapped", $"services.AddLeveeOperations(configuration, OnlyInDevelopment(o => o.CredentialLeads({Leads})));", ""),
            ("helper", "services.AddLeveeOperations(configuration, Configure);", $"static void Configure(LeveeOptions o) => o.CredentialLeads({Leads});"),
            ("reassigned", $"if (dev) Leads = new CredentialLeads {{ RegisteredClients = new(\"dev_\") }};\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));", ""),
            ("out", "if (dev) Load(out Leads);\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));", ""),
            ("deconstructed", "if (dev) (Leads, mode) = ReadSettings();\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));", ""),
            ("out-qualified", "if (dev) Load(out Acme.Composition.Leads);\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));", ""),
            ("instance", "services.AddLeveeOperations(configuration, o => o.CredentialLeads(Leads));", "static void Main() { if (dev) composition.Leads = DevLeads; }"),
        })
        {
            var refused = await Run(LeadsApp(name, In(body).Replace(Field, Field + "\n" + members, StringComparison.Ordinal)), "db", "leads");
            Assert.Equal((name, 1, ""), (name, refused.Code, refused.Output));
            Assert.Contains("declares no credential leads dev can read", refused.Error, StringComparison.Ordinal);
        }

        // Reached however the Host runs: past a finished branch, a switch broken out of, a lambda's own return, inside a try with no
        // catch or a using, in the registration's own block body, returned, after a guard that throws; another type's member of the
        // same name given a value elsewhere is no part of it.
        foreach (var (name, body) in new (string, string)[]
        {
            ("generic-chain", $"services.AddSingleton<IClock, SystemClock>().AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("after-if", $"if (dev) {{ services.AddSingleton<Dev>(); }}\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("after-switch", $"switch (mode) {{ case 1: services.AddSingleton<Dev>(); break; }}\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("after-lambda-return", $"services.AddSingleton<Clock>(_ => {{ if (dev) return new Clock(); return Clock.System; }});\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("try-finally", $"try {{ services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads})); }} finally {{ Log(); }}"),
            ("using", $"using (var scope = Begin()) {{ services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads})); }}"),
            ("block-lambda", $"services.AddLeveeOperations(configuration, o =>\n{{\n    o.Staff();\n    o.CredentialLeads({Leads});\n}});"),
            ("returned", $"return services.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("guarded", $"ArgumentNullException.ThrowIfNull(services);\nvar key = configuration[\"Key\"] ?? throw new InvalidOperationException();\nif (key.Length == 0) throw new InvalidOperationException();\nservices.AddLeveeOperations(configuration, o => o.CredentialLeads({Leads}));"),
            ("named", "Other.Leads = null;\nservices.AddLeveeOperations(configuration, o => o.Staff().CredentialLeads(Leads));"),
        })
        {
            var printed = await Run(LeadsApp(name, In(body) + "\nclass Other { public static CredentialLeads Leads { get; set; } }"), "db", "leads");
            Assert.Equal((name, 0, ""), (name, printed.Code, printed.Error));
            Assert.Contains("('registered_client', 'acme_', true)", printed.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Db_prints_what_the_owner_runs()
    {
        var schema = (await Run(_dir, "db", "schema")).Output;
        var withJobs = (await Run(_dir, "db", "schema", "--jobs")).Output;
        var isolate = (await Run(_dir, "db", "isolate", "notes", "tenant_id")).Output;
        var grants = (await Run(_dir, "db", "grants", "app", "--jobs-role", "jobs")).Output;

        Assert.Contains("create table if not exists public.levee_audit", schema, StringComparison.Ordinal);
        // Oxbow's tables only with --jobs (the schema names Oxbow's job table for processes' keys only where it's there).
        Assert.DoesNotMatch(@"(?i)create\s+table\s+(if\s+not\s+exists\s+)?(public\.)?oxbow_", schema);
        Assert.Matches(@"(?i)create\s+table\s+(if\s+not\s+exists\s+)?(public\.)?oxbow_job\b", withJobs);
        Assert.Contains("insert into public.levee_process_job_table (job_table) values ('\"public\".\"oxbow_job\"'::regclass)", withJobs, StringComparison.Ordinal);
        Assert.Contains("create trigger levee_oxbow_enqueue before insert on public.oxbow_job", withJobs, StringComparison.Ordinal);
        Assert.Contains("create trigger levee_oxbow_enqueue", (await Run(_dir, "db", "jobs-guard")).Output, StringComparison.Ordinal);
        Assert.Contains("(\"tenant_id\")::text operator(pg_catalog.=) (select nullif(public.levee_scope(), '')) collate pg_catalog.\"C\"", isolate, StringComparison.Ordinal);
        Assert.Contains("create table if not exists elsewhere.levee_audit", (await Run(_dir, "db", "schema", "--schema", "elsewhere")).Output, StringComparison.Ordinal);
        Assert.Contains("grant usage on schema elsewhere to app", (await Run(_dir, "db", "grants", "app", "--schema", "elsewhere")).Output, StringComparison.Ordinal);
        Assert.Contains("then 'grant select on %s to app'", grants, StringComparison.Ordinal);
        Assert.DoesNotContain("commit;", grants, StringComparison.Ordinal);
        Assert.Contains("grant execute on function public.levee_audit_write", grants, StringComparison.Ordinal);
        // The app's role enqueues; the jobs role works the queue.
        Assert.Contains("create policy levee_oxbow_enqueue on public.oxbow_job for insert to app", grants, StringComparison.Ordinal);
        Assert.Contains("revoke insert, update, delete on public.oxbow_migration from jobs;", grants, StringComparison.Ordinal);
        Assert.Contains("create policy levee_oxbow_worker on public.oxbow_job to jobs using (true)", grants, StringComparison.Ordinal);
        Assert.DoesNotContain("on public.oxbow_job_step to app", grants, StringComparison.Ordinal);
        Assert.Contains("grant insert (args, kind, max_attempts, metadata, priority, queue, scheduled_at, state, tags, unique_key, unique_states, batch_id, sequence_key, sequence_continue_on, partition_key) on public.oxbow_job to app;", grants, StringComparison.Ordinal);
        Assert.DoesNotContain("levee_oxbow_live_job(bytea, bytea) to", grants, StringComparison.Ordinal);
        // Oxbow's tables stay in public whatever the app's schema is; the policy reads Levee's functions where they are.
        var elsewhere = (await Run(_dir, "db", "grants", "app", "--jobs-role", "jobs", "--schema", "elsewhere")).Output;
        Assert.Contains("on public.oxbow_migration from jobs;", elsewhere, StringComparison.Ordinal);
        Assert.Contains("elsewhere.levee_platform()", elsewhere, StringComparison.Ordinal);
        Assert.Contains("create policy levee_shared_read on \"public\".\"plans\" for select using (true);", (await Run(_dir, "db", "share", "plans")).Output, StringComparison.Ordinal);
        Assert.Contains("create policy levee_platform_only on \"public\".\"staff\"", (await Run(_dir, "db", "platform", "staff")).Output, StringComparison.Ordinal);
        // The drains' own role: the audit, every scope's, through a policy of its own, and nothing of the app's.
        var drain = (await Run(_dir, "db", "drain", "levee_drain")).Output;
        Assert.Contains("create policy levee_drain_levee_drain on public.levee_audit for select to levee_drain using (true)", drain, StringComparison.Ordinal);
        // Each module's tables as it declared them when installed, its records read where the grants run.
        Assert.Contains("from public.levee_module_table t where t.role = 'drain'", drain, StringComparison.Ordinal);
        // Reset to exactly that, as the runtime role's grants are.
        Assert.Contains("revoke all on %s from levee_drain", drain, StringComparison.Ordinal);
        // EF's names, case kept.
        var pascal = (await Run(_dir, "db", "isolate", "Tickets", "TeamId")).Output;
        Assert.Contains("create policy levee_scope on \"public\".\"Tickets\"", pascal, StringComparison.Ordinal);
        Assert.Contains("(\"TeamId\")::text operator(pg_catalog.=) (select nullif(public.levee_scope(), ''))", pascal, StringComparison.Ordinal);
        // A type is no longer the installer's to name: every key is compared as its column's own text.
        var typed = await Run(_dir, "db", "isolate", "Tickets", "TeamId", "--type", "uuid");
        Assert.NotEqual(0, typed.Code);
        Assert.Contains("--type is gone", typed.Error, StringComparison.Ordinal);
        // A table in a schema of its own, its policy calling Levee's functions where they are.
        var billing = (await Run(_dir, "db", "isolate", "billing.invoices", "tenant_id", "--schema", "levee")).Output;
        Assert.Contains("on \"billing\".\"invoices\"", billing, StringComparison.Ordinal);
        Assert.Contains("levee.levee_scope()", billing, StringComparison.Ordinal);
        Assert.Contains("on \"billing\".\"plans\" for select", (await Run(_dir, "db", "share", "billing.plans")).Output, StringComparison.Ordinal);
        // Every subscope of the key's partition, the part before its first ':'.
        var partition = (await Run(_dir, "db", "isolate", "tenant_connections", "tenant_id", "--partition")).Output;
        Assert.Contains("(\"tenant_id\")::text operator(pg_catalog.=) (select nullif(split_part(public.levee_scope(), ':', 1), '')) collate pg_catalog.\"C\"", partition, StringComparison.Ordinal);
        Assert.DoesNotContain("split_part", isolate, StringComparison.Ordinal);
        // The partition's rows it reads, written by the platform alone; --read-only is a partition's only.
        var kept = (await Run(_dir, "db", "isolate", "tenant_plans", "tenant_id", "--partition", "--read-only")).Output.ReplaceLineEndings("\n");
        Assert.Contains("create policy levee_partition_read on \"public\".\"tenant_plans\" for select\n  using ((select public.levee_platform()) or (\"tenant_id\")::text "
            + "operator(pg_catalog.=) (select nullif(split_part(public.levee_scope(), ':', 1), '')) collate pg_catalog.\"C\");", kept, StringComparison.Ordinal);
        Assert.Contains("create policy levee_partition_write on \"public\".\"tenant_plans\" for all\n  using ((select public.levee_platform())) with check ((select public.levee_platform()));",
            kept, StringComparison.Ordinal);
        var unpartitioned = await Run(_dir, "db", "isolate", "tenant_plans", "tenant_id", "--read-only");
        Assert.NotEqual(0, unpartitioned.Code);
        Assert.Contains("--read-only is a partition's", unpartitioned.Error, StringComparison.Ordinal);
        // A parent's rows, read by its partitions, written by the platform alone; and where each partition's parent is.
        var parent = (await Run(_dir, "db", "isolate", "org_members", "organization_id", "--parent")).Output;
        Assert.Contains("(\"organization_id\")::text operator(pg_catalog.=) (select nullif(public.levee_parent(), '')) collate pg_catalog.\"C\"", parent, StringComparison.Ordinal);
        Assert.Contains("create policy levee_parent_write on \"public\".\"org_members\" for all\n  using ((select public.levee_platform())) with check ((select public.levee_platform()));", parent.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        // A parent's rows its members write at its level too; --members-write is a parent's only.
        var members = (await Run(_dir, "db", "isolate", "org_profiles", "organization_id", "--parent", "--members-write")).Output.ReplaceLineEndings("\n");
        Assert.Contains("create policy levee_parent_member_write on \"public\".\"org_profiles\" for all\n", members, StringComparison.Ordinal);
        Assert.Contains("(\"organization_id\")::text operator(pg_catalog.=) (select nullif(public.levee_parent_writer(), '')) collate pg_catalog.\"C\"", members, StringComparison.Ordinal);
        Assert.DoesNotContain("create policy levee_parent_write ", members, StringComparison.Ordinal);
        var unparented = await Run(_dir, "db", "isolate", "org_profiles", "organization_id", "--members-write");
        Assert.NotEqual(0, unparented.Code);
        Assert.Contains("--members-write is a parent's", unparented.Error, StringComparison.Ordinal);
        var parents = (await Run(_dir, "db", "parents", "projects", "id", "organization_id")).Output;
        Assert.Contains("after update on %s referencing old table as old_rows new table as new_rows", parents, StringComparison.Ordinal);
        // The app's roles, made or held to what the grants accept, never with a password of Levee's.
        var roles = (await Run(_dir, "db", "roles", "app", "--jobs-role", "jobs")).Output;
        Assert.Contains("create role app login;", roles, StringComparison.Ordinal);
        Assert.Contains("if r.rolbypassrls then alter role jobs nobypassrls; end if;", roles, StringComparison.Ordinal);
        Assert.Contains("revoke create, usage on schema public from public;", roles, StringComparison.Ordinal);
        // As each grantor of what PUBLIC holds, which the role running it may not be (a managed database's master).
        Assert.Contains("perform pg_catalog.set_config('role', granted_by, true);", roles, StringComparison.Ordinal);
        Assert.DoesNotContain("password", roles, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--jobs", "Jobs are worked by a role of their own: --jobs-role <jobs_role>")]
    [InlineData("--jobs-role=app", "app can't be both")]
    public async Task Db_grants_refuse_jobs_without_a_role_of_their_own(string jobs, string refusal)
    {
        var (code, _, error) = await Run(_dir, ["db", "grants", "app", .. jobs.Split('=')]);

        Assert.NotEqual(0, code);
        Assert.Contains(refusal, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Db_replay_asks_for_a_drains_rejections_again_every_one_or_each_named()
    {
        var every = (await Run(_dir, "db", "replay", "ware'house")).Output;
        var named = (await Run(_dir, "db", "replay", "warehouse", "--event", "a1", "--event", "b'2:1", "--schema", "levee")).Output;

        // Run inside the owner's block as a literal of its own, so each quote is doubled again.
        Assert.Contains("insert into public.levee_event_replay (drain, event_id)", every, StringComparison.Ordinal);
        Assert.Contains("where drain = ''ware''''house''\n", every.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("from levee.levee_event_rejected where drain = ''warehouse'' and event_id = any (array[''a1'', ''b''''2:1''])", named, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--events", "a1")]
    [InlineData("a1")]
    public async Task Db_replay_refuses_what_would_widen_it_to_every_rejection(params string[] stray)
    {
        var (code, output, error) = await Run(_dir, ["db", "replay", "warehouse", .. stray]);

        Assert.NotEqual(0, code);
        Assert.Contains("dotnet levee db replay takes the drain, then --event ID for each event and --schema S", error, StringComparison.Ordinal);
        Assert.Empty(output);
    }
}
