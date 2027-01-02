using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.Plans.Tests;

/// <summary>
/// What the platform decides for a tenant, as the app's own role meets it: a partition reads its plan, its flags and its
/// settings in its operation's transaction and never another's; only a platform write changes them; an operation behind a
/// flag that's off is refused and unlisted; and a quota counted by scope holds to its partition's plan's limit.
/// </summary>
public sealed class PlansTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Staff Operator = new("ops");

    private static Task<LeveePostgres> StartAsync() =>
        LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = LeveeComposition.Modules,
        }, Ct);

    private static async Task<IHost> HostAsync(LeveePostgres postgres, Action<IServiceCollection>? more = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<PlansDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<PlansDb>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        more?.Invoke(builder.Services);
        var host = builder.Build();
        await host.StartAsync(Ct);
        await InOneQuotaWindowAsync(postgres);
        return host;
    }

    /// <summary>
    /// Returns once the server's clock has at least a minute left in the hour's quota window its plans count in, far longer than
    /// a test's calls take: windows are cut from the epoch, so calls straddling one's end are counted in two.
    /// </summary>
    private static async Task InOneQuotaWindowAsync(LeveePostgres postgres)
    {
        var window = TimeSpan.FromHours(1);
        await using var source = NpgsqlDataSource.Create(postgres.App);
        await using var read = source.CreateCommand("select floor(extract(epoch from clock_timestamp()) * 1000)::int8 % $1");
        read.Parameters.AddWithValue((long)window.TotalMilliseconds);
        TimeSpan left;
        while ((left = window - TimeSpan.FromMilliseconds((long)(await read.ExecuteScalarAsync(Ct))!)) < TimeSpan.FromMinutes(1))
        {
            await Task.Delay(left + TimeSpan.FromMilliseconds(100), Ct);
        }
    }

    private static string Tenant() => $"t-{Guid.NewGuid():N}";

    private static Task<Result<T>> Send<T>(IHost host, IOperation<T> operation, Principal principal) =>
        host.Services.GetRequiredService<Dispatcher>().SendAsync(operation, principal, Ct);

    private static async Task<IReadOnlyList<string>> ListedAsync(IHost host, string tenant) =>
        [.. (await host.Services.GetRequiredService<Dispatcher>().ListedAsync(new Member("ada", tenant), LeveeComposition.Catalog.All, Ct)).Value.Select(o => o.Name)];

    [Fact]
    public async Task A_partition_the_platform_set_nothing_for_is_on_the_default_plan_and_its_gated_operation_is_refused_and_unlisted()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        var ada = new Member("ada", tenant);

        Assert.Equal("free", (await Send(host, new MyPlan(tenant), ada)).Value);
        var refused = await Send(host, new ExportCsv(tenant), ada);
        Assert.Equal(LeveeErrors.FlagOff, refused.Error!.Code);
        Assert.Equal("exports.csv is behind the flag exports.csv, which is off for this tenant.", refused.Error.Message);
        Assert.DoesNotContain("exports.csv", await ListedAsync(host, tenant));
        Assert.Contains("lookups.run", await ListedAsync(host, tenant));
    }

    [Fact]
    public async Task Put_on_a_plan_by_the_platform_its_flags_turn_on_for_that_partition_alone()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (pro, free) = (Tenant(), Tenant());

        Assert.True((await Send(host, new SetPlan(pro, "pro"), Operator)).IsSuccess);

        Assert.Equal("pro", (await Send(host, new MyPlan(pro), new Member("ada", pro))).Value);
        Assert.Equal("id,body", (await Send(host, new ExportCsv(pro), new Member("ada", pro))).Value);
        Assert.Contains("exports.csv", await ListedAsync(host, pro));
        Assert.Equal(LeveeErrors.FlagOff, (await Send(host, new ExportCsv(free), new Member("bo", free))).Error!.Code);
        // Its subscopes read its plan as it does.
        Assert.Equal("pro", (await Send(host, new MyPlan(WorkScope.Partitioned(pro, "test")), new Member("ada", pro))).Value);
    }

    [Fact]
    public async Task The_platforms_own_setting_of_a_flag_comes_before_the_plans_and_cleared_gives_it_back()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        var ada = new Member("ada", tenant);
        await Send(host, new SetPlan(tenant, "pro"), Operator);

        Assert.True((await Send(host, new SetFlag(tenant, "exports.csv", false), Operator)).IsSuccess);
        Assert.Equal(LeveeErrors.FlagOff, (await Send(host, new ExportCsv(tenant), ada)).Error!.Code);

        Assert.True((await Send(host, new SetFlag(tenant, "exports.csv", null), Operator)).IsSuccess);
        Assert.True((await Send(host, new ExportCsv(tenant), ada)).IsSuccess);

        Assert.False((await Send(host, new Search(tenant), ada)).Value);
        Assert.True((await Send(host, new SetFlag(tenant, "search.beta", true), Operator)).IsSuccess);
        Assert.True((await Send(host, new Search(tenant), ada)).Value);
    }

    [Fact]
    public async Task A_plan_or_a_flag_no_record_declares_is_invalid_input_and_sets_nothing()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();

        Assert.Equal(LeveeErrors.InvalidInput, (await Send(host, new SetPlan(tenant, "gold"), Operator)).Error!.Code);
        Assert.Equal(LeveeErrors.InvalidInput, (await Send(host, new SetFlag(tenant, "exports.pdf", true), Operator)).Error!.Code);
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
    }

    [Fact]
    public async Task The_apps_flag_source_answers_what_it_says_Levee_Plans_the_rest_and_a_plans_limit_still_holds()
    {
        await using var postgres = await StartAsync();
        var answers = new AppFlagAnswers();
        using var host = await HostAsync(postgres, s => s.AddSingleton(answers).AddScoped<IFlagSource, AppFlagSource>());
        var (pro, held, free) = (Tenant(), Tenant(), Tenant());
        await Send(host, new SetPlan(pro, "pro"), Operator);
        await Send(host, new SetPlan(held, "pro"), Operator);
        answers.On[("search.beta", free)] = true;
        answers.On[("exports.csv", held)] = false;

        // What the source says stands, whatever the platform set for the partition.
        Assert.True((await Send(host, new SetFlag(free, "search.beta", false), Operator)).IsSuccess);
        Assert.True((await Send(host, new Search(free), new Member("ada", free))).Value);
        Assert.True((await Send(host, new SearchFlagged(free), new Member("ada", free))).Value);
        Assert.True((await Send(host, new SetFlag(held, "exports.csv", true), Operator)).IsSuccess);
        Assert.Equal(LeveeErrors.FlagOff, (await Send(host, new ExportCsv(held), new Member("bo", held))).Error!.Code);
        Assert.DoesNotContain("exports.csv", await ListedAsync(host, held));
        // What it leaves is the plan's.
        Assert.Equal("id,body", (await Send(host, new ExportCsv(pro), new Member("cy", pro))).Value);
        Assert.Contains("exports.csv", await ListedAsync(host, pro));
        Assert.False((await Send(host, new SearchFlagged(pro), new Member("cy", pro))).Value);
        // A plan's limit is Levee.Plans' alone, whatever answers its flags.
        for (var i = 0; i < 4; i++)
        {
            Assert.True((await Send(host, new Lookup(pro), new Member("cy", pro))).IsSuccess);
        }
        Assert.Equal(LeveeErrors.QuotaExceeded, (await Send(host, new Lookup(pro), new Member("cy", pro))).Error!.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_flag_source_that_throws_or_isnt_made_fails_the_call_and_the_listing_whatever_the_plan_would_say(bool made)
    {
        await using var postgres = await StartAsync();
        var answers = new AppFlagAnswers();
        using var host = await HostAsync(postgres, s => s.AddSingleton(answers)
            .AddScoped<IFlagSource>(p => made ? ActivatorUtilities.CreateInstance<AppFlagSource>(p) : null!));
        var pro = Tenant();
        await Send(host, new SetPlan(pro, "pro"), Operator);
        answers.Throws = true;

        var sent = await Send(host, new ExportCsv(pro), new Member("cy", pro));
        var listed = await host.Services.GetRequiredService<Dispatcher>().ListedAsync(new Member("cy", pro), LeveeComposition.Catalog.All, Ct);

        Assert.Equal(LeveeErrors.Internal, sent.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, listed.Error?.Code);
    }

    [Fact]
    public async Task Composed_over_operations_none_of_which_is_gated_its_listing_is_still_the_callers()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeComposition(new OperationCatalog([LeveeComposition.Catalog.Find("lookups.run")!]), null, null, LeveeComposition.Modules);
        services.AddDbContext<PlansDb>(o => o.UseNpgsql("Host=unused"));
        services.AddLeveePostgres<PlansDb>();
        services.AddSingleton<IAccessPolicy, GrantsAll>();
        await using var provider = services.BuildServiceProvider();

        await using var listing = provider.GetRequiredService<Dispatcher>().Listing();

        Assert.True(listing.ByCaller);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("pro", 4)]
    [InlineData("team", 3)]
    public async Task A_reads_quota_counted_by_scope_holds_to_its_partitions_plans_limit_else_its_own(string? plan, int limit)
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        var ada = new Member("ada", tenant);
        if (plan is not null)
        {
            await Send(host, new SetPlan(tenant, plan), Operator);
        }

        for (var i = 0; i < limit; i++)
        {
            Assert.True((await Send(host, new Lookup(tenant), ada)).IsSuccess);
        }
        var spent = await Send(host, new Lookup(tenant), ada);

        Assert.Equal(LeveeErrors.QuotaExceeded, spent.Error!.Code);
        Assert.StartsWith($"lookups.run's quota lookups allows {limit} calls in 3600 seconds", spent.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_writes_quota_holds_to_its_plans_limit_in_its_own_transaction_and_another_tenant_keeps_its_own()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (free, team) = (Tenant(), Tenant());
        await Send(host, new SetPlan(team, "team"), Operator);

        Assert.True((await Send(host, new AddNote(free), new Member("ada", free))).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await Send(host, new AddNote(free), new Member("ada", free))).Error!.Code);
        Assert.True((await Send(host, new AddNote(team), new Member("bo", team))).IsSuccess);
        Assert.True((await Send(host, new AddNote(team), new Member("bo", team))).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await Send(host, new AddNote(team), new Member("bo", team))).Error!.Code);
    }

    [Fact]
    public async Task A_partitions_own_write_never_changes_what_the_platform_decided_for_it()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        var ada = new Member("ada", tenant);
        await Send(host, new SetPlan(tenant, "team"), Operator);

        // Through the port: refused before any SQL, a tenant's write being no platform write.
        Assert.Equal(LeveeErrors.Internal, (await Send(host, new ReachPlan(tenant, "port"), ada)).Error!.Code);
        // Around it: Postgres's policy refuses the insert and lets the update change nothing.
        var unset = Tenant();
        Assert.Equal(LeveeErrors.ScopeViolation, (await Send(host, new ReachPlan(unset, "insert"), new Member("bo", unset))).Error!.Code);
        Assert.Equal(0, (await Send(host, new ReachPlan(tenant, "update"), ada)).Value);

        Assert.Equal("team", (await Send(host, new MyPlan(tenant), ada)).Value);
    }

    [Fact]
    public async Task A_plan_is_set_by_the_platforms_declared_write_never_by_its_operation_declaring_only_a_vendors_effect()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        await Send(host, new SetPlan(tenant, "team"), Operator);

        var outside = await Send(host, new SetPlanOutside(tenant, "pro"), Operator);

        Assert.Equal(PlansChecks.OutsidePlatformWrite.Format(nameof(IPlans.SetPlanAsync), "from plans.set_outside, which declares no write"), outside.Value);
        Assert.Equal("team", (await Send(host, new MyPlan(tenant), new Member("ada", tenant))).Value);
    }

    [Fact]
    public async Task A_partition_reads_its_own_rows_in_every_subscope_and_none_of_another_partitions()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (mine, theirs) = (Tenant(), Tenant());
        await Send(host, new SetPlan(mine, "pro"), Operator);
        await Send(host, new SetPlan(theirs, "team"), Operator);

        Assert.Equal(1L, (await Send(host, new PlanRows(mine), new Member("ada", mine))).Value);
        Assert.Equal(1L, (await Send(host, new PlanRows(WorkScope.Partitioned(mine, "test")), new Member("ada", mine))).Value);
        var unset = Tenant();
        Assert.Equal(0L, (await Send(host, new PlanRows(unset), new Member("cy", unset))).Value);
    }

    [Fact]
    public async Task A_tenants_settings_read_as_the_records_defaults_until_the_platform_sets_them_and_a_kept_read_moves_on()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (tenant, other) = (Tenant(), Tenant());
        var ada = new Member("ada", tenant);

        Assert.Equal(new Branding(), (await Send(host, new ReadBranding(tenant), ada)).Value);

        Assert.True((await Send(host, new SetBranding(tenant, new Branding("#ff0000", 25)), Operator)).IsSuccess);

        Assert.Equal(new Branding("#ff0000", 25), (await Send(host, new ReadBranding(tenant), ada)).Value);
        Assert.Equal(new Branding(), (await Send(host, new ReadBranding(other), new Member("bo", other))).Value);
    }

    [Fact]
    public async Task A_platform_write_that_fails_after_setting_leaves_what_was_there()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        var ada = new Member("ada", tenant);
        await Send(host, new SetPlan(tenant, "team"), Operator);
        await Send(host, new SetBranding(tenant, new Branding("#00ff00")), Operator);
        Assert.Equal(new Branding("#00ff00"), (await Send(host, new ReadBranding(tenant), ada)).Value);

        Assert.False((await Send(host, new SetPlan(tenant, "pro", Fail: true), Operator)).IsSuccess);
        Assert.False((await Send(host, new SetBranding(tenant, new Branding("#0000ff"), Fail: true), Operator)).IsSuccess);

        Assert.Equal("team", (await Send(host, new MyPlan(tenant), ada)).Value);
        Assert.Equal(new Branding("#00ff00"), (await Send(host, new ReadBranding(tenant), ada)).Value);
    }

    [Fact]
    public async Task A_setter_called_from_an_admission_of_a_platform_write_is_refused_before_anything_changes()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres, s => s.AddScoped<IAdmission, SettingAdmission>());
        var tenant = Tenant();

        Assert.Equal(LeveeErrors.Internal, (await Send(host, new SetFlag(tenant, "from.admission", true), Operator)).Error!.Code);
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
    }

    [Fact]
    public async Task A_partition_on_a_plan_no_record_declares_fails_what_reads_its_plan_rather_than_guess_its_limits()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        await postgres.ExecuteAsync($"insert into public.levee_tenant_plan (partition, plan) values ('{tenant}', 'gold')", Ct);

        Assert.Equal(LeveeErrors.Internal, (await Send(host, new Lookup(tenant), new Member("ada", tenant))).Error!.Code);
        Assert.Equal(LeveeErrors.Internal, (await Send(host, new MyPlan(tenant), new Member("ada", tenant))).Error!.Code);
        // Settings are the partition's, not its plan's.
        Assert.Equal(new Branding(), (await Send(host, new ReadBranding(tenant), new Member("ada", tenant))).Value);
    }

    [Fact]
    public async Task A_tenants_settings_kept_as_JSON_null_fail_rather_than_read_as_nothing()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        await postgres.ExecuteAsync($"insert into public.levee_tenant_settings (partition, name, value) values ('{tenant}', 'branding', 'null'::jsonb)", Ct);

        Assert.Equal(LeveeErrors.Internal, (await Send(host, new ReadBranding(tenant), new Member("ada", tenant))).Error!.Code);
    }

    [Fact]
    public async Task A_table_whose_isolation_was_replaced_stops_the_Host()
    {
        await using var postgres = await StartAsync();
        await postgres.ExecuteAsync("""
            drop policy levee_partition_write on public.levee_tenant_plan;
            create policy levee_partition_write on public.levee_tenant_plan for all using (true) with check (true);
            """, Ct);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => HostAsync(postgres));

        Assert.Contains("public.levee_tenant_plan isn't held as Levee.Plans installs it", refused.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_again_the_install_changes_nothing_and_each_table_keeps_Levees_two_policies()
    {
        await using var postgres = await StartAsync();

        await postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules), Ct);
        await postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules), Ct);

        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var policies = new NpgsqlCommand("""
            select count(*) from pg_policy
            where polrelid in ('public.levee_tenant_plan'::regclass, 'public.levee_tenant_flag'::regclass, 'public.levee_tenant_settings'::regclass)
            """, owner);
        Assert.Equal(6L, (long)(await policies.ExecuteScalarAsync(Ct))!);
        await using var version = new NpgsqlCommand("select version from public.levee_module where name = 'plans'", owner);
        Assert.Equal(PlansSchema.Version, (int)(await version.ExecuteScalarAsync(Ct))!);
    }

    private static async Task<long> OwnerCountAsync(LeveePostgres postgres, string tenant)
    {
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("""
            select (select count(*) from public.levee_tenant_plan where partition = $1)
              + (select count(*) from public.levee_tenant_flag where partition = $1)
              + (select count(*) from public.levee_tenant_settings where partition = $1)
            """, owner) { Parameters = { new() { Value = tenant } } };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>
    /// A tenant closed by its own write: its plan, flags and settings go with it, another tenant's stay, and the platform sets
    /// nothing for it after.
    /// </summary>
    [Fact]
    public async Task An_ended_partitions_plan_flags_and_settings_go_with_it_and_the_platform_sets_none_after()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (tenant, other) = (Tenant(), Tenant());
        foreach (var partition in new[] { tenant, other })
        {
            await Send(host, new SetPlan(partition, "team"), Operator);
            await Send(host, new SetFlag(partition, "search.beta", true), Operator);
            await Send(host, new SetBranding(partition, new Branding("#ff0000")), Operator);
        }

        var closed = await Send(host, new CloseTenant(tenant), new Member("ada", tenant));
        var planAfter = await Send(host, new SetPlan(tenant, "pro"), Operator);
        var flagAfter = await Send(host, new SetFlag(tenant, "search.beta", null), Operator);
        var brandingAfter = await Send(host, new SetBranding(tenant, new Branding()), Operator);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
        Assert.Equal(3L, await OwnerCountAsync(postgres, other));
        Assert.All(new[] { planAfter.Error?.Code, flagAfter.Error?.Code, brandingAfter.Error?.Code }, code => Assert.Equal(LeveeErrors.PartitionEnded, code));
    }

    /// <summary>
    /// The platform's write of a tenant's plan against the tenant's ending, as the runtime role, in each order: holding the tenant
    /// first, it commits and the ending removes what it set; begun while the ending holds it, it waits and is refused.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_plan_set_racing_the_ending_commits_first_and_is_removed_or_waits_and_is_refused(bool endFirst)
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(Ct);
        }

        if (endFirst)
        {
            await RunAsync($"""
                select set_config('levee.scope', '{tenant}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
                  levee_partition_fence('{tenant}', 'exclusive');
                select o_refused from levee_partition_end();
                """);
            var setting = Task.Run(() => Send(host, new SetPlan(tenant, "pro"), Operator), Ct);
            await WaitingAsync(postgres, "advisory");
            await RunAsync("select count(*) from levee_partition_end_finish()");
            await transaction.CommitAsync(Ct);

            Assert.Equal(LeveeErrors.PartitionEnded, (await setting).Error?.Code);
        }
        else
        {
            await RunAsync($"""
                select set_config('levee.platform', 'on', true), levee_tenant_plan_fence('{tenant}');
                insert into levee_tenant_plan values ('{tenant}', 'pro');
                """);
            var closing = Task.Run(() => Send(host, new CloseTenant(tenant), new Member("ada", tenant)), Ct);
            await WaitingAsync(postgres, "PgSleep");
            await transaction.CommitAsync(Ct);

            Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        }
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
    }

    /// <summary>
    /// A row of the app's referencing the tenant's plan holds its ending, naming it, rather than be cascaded into: another
    /// partition's, and one a holder's policy hides from the ending's own caller.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_row_referencing_the_tenants_plan_holds_its_ending_and_is_never_cascaded_into(bool held)
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (tenant, other) = (Tenant(), Tenant());
        var table = $"plan_refs_{Guid.NewGuid():N}";
        await Send(host, new SetPlan(tenant, "team"), Operator);
        await postgres.ExecuteAsync($"""
            create table {table} (id uuid primary key, account text not null, holder text, plan_of text not null references levee_tenant_plan (partition) on delete cascade);
            {LeveeSchema.Isolation(table, "account")}
            {(held ? LeveeSchema.HolderIsolation(table, "holder") : "")}
            select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true);
            insert into {table} values (gen_random_uuid(), '{other}', {(held ? "'agent-1'" : "null")}, '{tenant}');
            """, Ct);

        var closed = await Send(host, new CloseTenant(tenant), new Member("ada", tenant));

        Assert.Equal(LeveeErrors.PartitionHeld, closed.Error?.Code);
        Assert.StartsWith($"The partition {tenant} has rows in {table} that reference its rows in Levee's levee_tenant_plan, so nothing was ended. Fix: ", closed.Error?.Message,
            StringComparison.Ordinal);
        Assert.Equal(1L, await OwnerCountAsync(postgres, tenant));
    }

    /// <summary>
    /// A migration adding a cascading foreign key into the tenant's plan while its ending looks for what references it, held there
    /// by a key it reads into a table the test holds: the key waits for the ending, and another partition's row it would have
    /// cascaded into is kept.
    /// </summary>
    [Fact]
    public async Task A_foreign_key_added_while_the_ending_looks_for_references_waits_for_it_and_cascades_into_nothing()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (tenant, other) = (Tenant(), Tenant());
        var (table, gate) = ($"plan_refs_{Guid.NewGuid():N}", $"plan_gate_{Guid.NewGuid():N}");
        await Send(host, new SetPlan(tenant, "team"), Operator);
        await Send(host, new SetPlan(other, "team"), Operator);
        await postgres.ExecuteAsync($"""
            create table {gate} (plan_of text references levee_tenant_plan (partition));
            create table {table} (id uuid primary key, account text not null, plan_of text not null);
            {LeveeSchema.Isolation(table, "account")}
            select set_config('levee.platform', 'on', true);
            insert into {table} values (gen_random_uuid(), '{other}', '{tenant}');
            """, Ct);
        await using var holder = new NpgsqlConnection(postgres.Owner);
        await holder.OpenAsync(Ct);
        await using var held = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand($"lock table {gate} in access exclusive mode", holder, held))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var closing = Task.Run(() => Send(host, new CloseTenant(tenant), new Member("ada", tenant)), Ct);
        await WaitingAsync(postgres, Ungranted(gate, "AccessShareLock"));
        var adding = Task.Run(() => postgres.ExecuteAsync($"alter table {table} add foreign key (plan_of) references levee_tenant_plan (partition) on delete cascade", Ct), Ct);
        var waited = await WaitedAsync(postgres, adding, Ungranted("levee_tenant_plan", "ShareRowExclusiveLock"));
        await held.RollbackAsync(Ct);
        var closed = await closing;
        var added = await Record.ExceptionAsync(() => adding);

        Assert.True(waited, "The foreign key was added while the ending held the table.");
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (added as PostgresException)?.SqlState);
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
        Assert.Equal(1L, await OwnerCountAsync(postgres, other));
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand($"select count(*) from {table}", owner);
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    /// <summary>
    /// A migration's cascading foreign key into the tenant's plan, uncommitted as the ending begins: the ending waits for it, sees
    /// it once committed, and is held by the row it would have cascaded into, which is kept.
    /// </summary>
    [Fact]
    public async Task A_foreign_key_the_ending_waits_on_is_seen_once_committed_and_holds_the_ending()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (tenant, other) = (Tenant(), Tenant());
        var table = $"plan_refs_{Guid.NewGuid():N}";
        await Send(host, new SetPlan(tenant, "team"), Operator);
        await postgres.ExecuteAsync($"""
            create table {table} (id uuid primary key, account text not null, plan_of text not null);
            {LeveeSchema.Isolation(table, "account")}
            select set_config('levee.platform', 'on', true);
            insert into {table} values (gen_random_uuid(), '{other}', '{tenant}');
            """, Ct);
        await using var migration = new NpgsqlConnection(postgres.Owner);
        await migration.OpenAsync(Ct);
        await using var adding = await migration.BeginTransactionAsync(Ct);
        await using (var add = new NpgsqlCommand($"alter table {table} add foreign key (plan_of) references levee_tenant_plan (partition) on delete cascade", migration, adding))
        {
            await add.ExecuteNonQueryAsync(Ct);
        }

        var closing = Task.Run(() => Send(host, new CloseTenant(tenant), new Member("ada", tenant)), Ct);
        await WaitingAsync(postgres, Ungranted("levee_tenant_plan", "RowExclusiveLock"));
        await adding.CommitAsync(Ct);
        var closed = await closing;

        Assert.Equal(LeveeErrors.PartitionHeld, closed.Error?.Code);
        Assert.StartsWith($"The partition {tenant} has rows in {table} that reference its rows in Levee's levee_tenant_plan, so nothing was ended. Fix: ", closed.Error?.Message,
            StringComparison.Ordinal);
        Assert.Equal(1L, await OwnerCountAsync(postgres, tenant));
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand($"select count(*) from {table}", owner);
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    /// <summary>Two tenants' endings at once: the second runs while the first, its plan removed, is still open, and both commit.</summary>
    [Fact]
    public async Task Two_tenants_endings_run_beside_each_other()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var (tenant, other) = (Tenant(), Tenant());
        await Send(host, new SetPlan(tenant, "team"), Operator);
        await Send(host, new SetPlan(other, "team"), Operator);
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var ending = new NpgsqlCommand($"""
            select set_config('levee.scope', '{tenant}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
              levee_partition_fence('{tenant}', 'exclusive');
            select o_refused from levee_partition_end();
            select count(*) from levee_partition_end_finish();
            """, connection, transaction))
        {
            await ending.ExecuteNonQueryAsync(Ct);
        }

        var closed = await Send(host, new CloseTenant(other), new Member("ada", other)).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await transaction.CommitAsync(Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
        Assert.Equal(0L, await OwnerCountAsync(postgres, other));
    }

    /// <summary>
    /// Under a schema owner row-level security binds (neither superuser nor BYPASSRLS), as a production owner is: another
    /// partition's row, held by a holder, referencing the tenant's plan by a cascading key holds the tenant's ending, and is
    /// never deleted by it.
    /// </summary>
    [Fact]
    public async Task Under_an_owner_row_security_binds_a_held_row_of_another_partition_referencing_the_plan_holds_the_ending()
    {
        await using var postgres = await StartAsync();
        var id = Guid.NewGuid().ToString("N");
        var (schema, role, tenant, other) = ($"bound_{id}", $"bound_owner_{id}", Tenant(), Tenant());
        await postgres.ExecuteAsync($"create role {role} login password 'bound' nosuperuser nobypassrls; create schema {schema} authorization {role};", Ct);
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = role, Password = "bound" }.ConnectionString);
        await owner.OpenAsync(Ct);
        async Task<object?> RunAsync(string sql, NpgsqlTransaction? transaction = null)
        {
            await using var command = new NpgsqlCommand(sql, owner, transaction);
            return await command.ExecuteScalarAsync(Ct);
        }
        await RunAsync($"""
            {LeveeSchema.Create(schema)}
            {LeveeSchema.Modules(LeveeComposition.Modules, schema)}
            create table {schema}.plan_refs (id uuid primary key, account text not null, holder text,
              plan_of text not null references {schema}.levee_tenant_plan (partition) on delete cascade);
            {LeveeSchema.Isolation($"{schema}.plan_refs", "account", schema: schema)}
            {LeveeSchema.HolderIsolation($"{schema}.plan_refs", "holder", schema: schema)}
            """);
        await using (var seed = await owner.BeginTransactionAsync(Ct))
        {
            await RunAsync($"""
                select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true);
                insert into {schema}.levee_tenant_plan values ('{tenant}', 'team');
                insert into {schema}.plan_refs values (gen_random_uuid(), '{other}', 'agent-1', '{tenant}');
                """, seed);
            await seed.CommitAsync(Ct);
        }

        string? refused;
        await using (var ending = await owner.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct))
        {
            await RunAsync($"""
                select set_config('levee.scope', '{tenant}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
                  {schema}.levee_partition_fence('{tenant}', 'exclusive')
                """, ending);
            refused = await RunAsync($"select o_refused from {schema}.levee_partition_end()", ending) as string;
            if (refused is null)
            {
                await RunAsync($"select count(*) from {schema}.levee_partition_end_finish()", ending);
            }
            await ending.CommitAsync(Ct);
        }
        await using var count = await owner.BeginTransactionAsync(Ct);
        await RunAsync("select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true)", count);
        var left = await RunAsync($"select count(*) from {schema}.plan_refs", count);

        Assert.Equal("has rows in plan_refs that reference its rows in Levee's levee_tenant_plan", refused);
        Assert.Equal(1L, left);
    }

    /// <summary>
    /// The module installed from before its part of an ending (its function gone, its version set back): the tenant's ending is
    /// refused, its rows kept; installed again with the runtime role's grants, it's ended with them.
    /// </summary>
    [Fact]
    public async Task Installed_from_before_its_part_of_an_ending_the_module_refuses_it_until_its_installed_again()
    {
        await using var postgres = await StartAsync();
        using var host = await HostAsync(postgres);
        var tenant = Tenant();
        await Send(host, new SetPlan(tenant, "team"), Operator);
        await postgres.ExecuteAsync("drop function levee_partition_end_plans(text); update levee_module set version = 1 where name = 'plans';", Ct);

        var refused = await Send(host, new CloseTenant(tenant), new Member("ada", tenant));
        var refusedLeft = await OwnerCountAsync(postgres, tenant);
        await postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules) + "\n" + LeveeSchema.Grants("app"), Ct);
        var closed = await Send(host, new CloseTenant(tenant), new Member("ada", tenant));

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Assert.Equal(1L, refusedLeft);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(0L, await OwnerCountAsync(postgres, tenant));
    }

    /// <summary>
    /// Until a backend of the database waits: on an advisory lock, polling for one (PgSleep), or as the count SQL given instead
    /// counts.
    /// </summary>
    private static async Task WaitingAsync(LeveePostgres postgres, string on)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await WaitersAsync(postgres, on) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Nothing waited ({on}).");
            await Task.Delay(25, Ct);
        }
    }

    /// <summary>Whether <paramref name="task"/> came to wait, as the count SQL <paramref name="on"/> counts, before it finished.</summary>
    private static async Task<bool> WaitedAsync(LeveePostgres postgres, Task task, string on)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted)
        {
            if (await WaitersAsync(postgres, on) > 0)
            {
                return true;
            }
            Assert.True(DateTime.UtcNow < deadline, "It neither waited nor finished.");
            await Task.Delay(25, Ct);
        }
        return false;
    }

    private static async Task<long> WaitersAsync(LeveePostgres postgres, string on)
    {
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand(on switch
        {
            "PgSleep" => "select count(*) from pg_stat_activity where datname = current_database() and wait_event = 'PgSleep'",
            "advisory" => "select count(*) from pg_locks l join pg_database d on d.oid = l.database where d.datname = current_database() and l.locktype = 'advisory' and not l.granted",
            _ => on,
        }, owner);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    private static string Ungranted(string relation, string mode) => $"""
        select count(*) from pg_locks l join pg_database d on d.oid = l.database
        where d.datname = current_database() and l.relation = '{relation}'::regclass and l.mode = '{mode}' and not l.granted
        """;
}
