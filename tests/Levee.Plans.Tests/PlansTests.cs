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
        Assert.Equal(1, (int)(await version.ExecuteScalarAsync(Ct))!);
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
}
