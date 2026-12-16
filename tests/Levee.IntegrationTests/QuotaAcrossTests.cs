using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>A quota counted across a parent or the platform, as the runtime role: the parent the database pins, never one named.</summary>
public sealed class QuotaAcrossTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Caller = new("across");

    private async Task ProjectsAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'across_projects'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table if not exists across_projects (id text primary key, organization text not null);
                {LeveeSchema.PartitionReadOnly("across_projects", "id")}
                {LeveeSchema.ScopeParents("across_projects", "id", "organization")}
                """);
        }
    }

    private async Task<IHost> BuildAsync()
    {
        await ProjectsAsync();
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<AcrossDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<AcrossDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, AcrossAccess>();
        builder.Services.AddSingleton<IAdmission, MovesMidRead>();
        // Every probe here counts in an hour's window.
        await postgres.InOneQuotaWindowAsync(TimeSpan.FromHours(1));
        return builder.Build();
    }

    /// <summary>An organization with projects under it, as the platform writes them: names of their own, so each test counts apart.</summary>
    private async Task<(string Organization, string[] Projects)> OrganizationAsync(int projects)
    {
        await ProjectsAsync();
        var organization = $"org-{Guid.CreateVersion7():N}";
        var made = Enumerable.Range(0, projects).Select(_ => $"p{Guid.CreateVersion7():N}").ToArray();
        await postgres.ExecuteAsync($"""
            select set_config('levee.platform', 'on', true);
            insert into across_projects values {string.Join(", ", made.Select(p => $"('{p}', '{organization}')"))};
            """);
        return (organization, made);
    }

    private Task<long> CountedAsync(string quota, string key) =>
        postgres.CountAsync("select coalesce(sum(count), 0)::int8 from levee_quota where name = $1 and key = $2", quota, key);

    [Fact]
    public async Task A_write_is_counted_by_its_projects_organization_in_any_scope_and_another_organization_counts_apart()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, projects) = await OrganizationAsync(2);
        var (_, others) = await OrganizationAsync(1);

        // A call that fails after its count gives it back.
        Assert.Equal("send.refused", (await dispatcher.SendAsync(new SendAcross(projects[0], Fail: true), Caller, Ct)).Error?.Code);
        Assert.True((await dispatcher.SendAsync(new SendAcross(projects[0]), Caller, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SendAcross(WorkScope.Partitioned(projects[1], "live")), Caller, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new SendAcross(projects[1]), Caller, Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        Assert.True((await dispatcher.SendAsync(new SendAcross(others[0]), Caller, Ct)).IsSuccess);
        Assert.Equal(2, await CountedAsync("probe.org_sends", $"p:{organization}"));
    }

    [Fact]
    public async Task Two_projects_of_one_organization_at_its_last_slot_are_counted_once_each()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (_, projects) = await OrganizationAsync(2);
        Assert.True((await dispatcher.SendAsync(new SendAcross(projects[0]), Caller, Ct)).IsSuccess);

        var both = await Task.WhenAll(
            dispatcher.SendAsync(new SendAcross(projects[0]), Caller, Ct),
            dispatcher.SendAsync(new SendAcross(projects[1]), Caller, Ct));

        Assert.Single(both, r => r.IsSuccess);
        Assert.Single(both, r => r.Error?.Code == LeveeErrors.QuotaExceeded);
    }

    [Fact]
    public async Task A_read_and_its_kept_answer_are_counted_by_its_organization_with_a_read_at_the_organizations_own_level()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, projects) = await OrganizationAsync(2);
        var runs = LookAcrossRuns.Of(projects[0]);

        Assert.True((await dispatcher.SendAsync(new LookAcross(projects[0]), Caller, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new LookAcross(projects[0]), Caller, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new LookAcrossParent(), new Connection($"connection-of-{organization}", organization), Ct)).IsSuccess);
        var fourth = await dispatcher.SendAsync(new LookAcross(projects[1]), Caller, Ct);

        // The second was the kept answer, its handler not run, and still counted.
        Assert.Equal(1, LookAcrossRuns.Of(projects[0]) - runs);
        Assert.Equal(LeveeErrors.QuotaExceeded, fourth.Error?.Code);
        Assert.Equal(3, await CountedAsync("probe.org_looks", $"p:{organization}"));
    }

    [Fact]
    public async Task A_caller_scoped_read_and_write_are_counted_by_the_organization_of_the_project_its_caller_is_in()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, projects) = await OrganizationAsync(2);
        var (first, second) = (new ProjectCaller("ada", WorkScope.Partitioned(projects[0], "live")), new ProjectCaller("grace", projects[1]));

        Assert.True((await dispatcher.SendAsync(new SendMine(), first, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new LookMine(), second, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new SendMine(), second, Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        Assert.Equal(2, await CountedAsync("probe.org_mine", $"p:{organization}"));
    }

    [Fact]
    public async Task A_read_is_counted_under_the_organization_its_transaction_reads_as_though_its_project_moves_before_the_count()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, projects) = await OrganizationAsync(1);
        var (elsewhere, _) = await OrganizationAsync(1);
        MovesMidRead.Moving[projects[0]] = async () =>
            await postgres.ExecuteAsync($"select set_config('levee.platform', 'on', true); update across_projects set organization = '{elsewhere}' where id = '{projects[0]}'");

        Assert.True((await dispatcher.SendAsync(new LookAcross(projects[0]), Caller, Ct)).IsSuccess);

        Assert.Equal(elsewhere, await postgres.TextAsync("select organization from across_projects where id = $1", projects[0]));
        Assert.Equal((1, 0), (await CountedAsync("probe.org_looks", $"p:{organization}"), await CountedAsync("probe.org_looks", $"p:{elsewhere}")));
    }

    [Fact]
    public async Task A_project_under_no_organization_is_refused_never_run_uncounted_and_nothing_is_counted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var orphan = $"p{Guid.CreateVersion7():N}";
        var runs = LookAcrossRuns.Of(orphan);

        var written = await dispatcher.SendAsync(new SendAcross(orphan), Caller, Ct);
        var read = await dispatcher.SendAsync(new LookAcrossAllowed(orphan), Caller, Ct);

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ParentElsewhere), (written.Error?.Kind, written.Error?.Code));
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ParentElsewhere), (read.Error?.Kind, read.Error?.Code));
        Assert.Equal(runs, LookAcrossRuns.Of(orphan));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_quota where name in ('probe.org_sends', 'probe.org_looks_allowed') and key not like 'p:org-%'"));
    }

    [Fact]
    public async Task A_read_under_an_organization_whose_count_cant_be_taken_runs_as_it_declares_and_one_under_none_is_still_refused()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (_, projects) = await OrganizationAsync(1);
        var orphan = $"p{Guid.CreateVersion7():N}";
        // Checked at its first operation, which the store passes; the count is lost after.
        Assert.True((await dispatcher.SendAsync(new LookAcrossAllowed(projects[0]), Caller, Ct)).IsSuccess);
        await postgres.ExecuteAsync("revoke execute on function levee_quota_take_across(text, text, integer, integer) from app");
        try
        {
            var allowed = await dispatcher.SendAsync(new LookAcrossAllowed(projects[0]), Caller, Ct);
            var refused = await dispatcher.SendAsync(new LookAcrossAllowed(orphan), Caller, Ct);

            Assert.True(allowed.IsSuccess, allowed.Error?.Message);
            Assert.Equal(LeveeErrors.ParentElsewhere, refused.Error?.Code);
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
    }

    [Fact]
    public async Task A_platforms_count_is_one_whoever_calls_in_any_scope_or_none()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (_, projects) = await OrganizationAsync(2);

        Assert.True((await dispatcher.SendAsync(new SendPlatformWide(projects[0]), Caller, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SendPlatformWide($"t{Guid.CreateVersion7():N}"), Caller, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SendPlatformWideUnscoped(), Caller, Ct)).IsSuccess);

        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new SendPlatformWide(projects[1]), Caller, Ct)).Error?.Code);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new SendPlatformWideUnscoped(), Caller, Ct)).Error?.Code);
        Assert.Equal(3, await CountedAsync("probe.platform_sends", "g:"));
    }

    [Fact]
    public async Task Its_key_is_the_parent_the_database_pins_and_no_other_place_is_counted_across()
    {
        var name = $"probe.pinned_{Guid.CreateVersion7():N}";
        var (organization, projects) = await OrganizationAsync(1);

        await TakeAcrossAsync([("levee.scope", WorkScope.Partitioned(projects[0], "test"))], name, "parent");
        // A pin the unit of work set is read as it's set: the parent, not whatever the session names elsewhere.
        await TakeAcrossAsync([("levee.scope", projects[0]), ("levee.parent", "=org-pinned")], name, "parent");
        await TakeAcrossAsync([], name, "platform");
        var unheld = await Assert.ThrowsAsync<PostgresException>(() => TakeAcrossAsync([("levee.scope", projects[0]), ("levee.parent", "=")], name, "parent"));
        var nowhere = await Assert.ThrowsAsync<PostgresException>(() => TakeAcrossAsync([("levee.platform", "on")], name, "parent"));
        var unknown = await Assert.ThrowsAsync<PostgresException>(() => TakeAcrossAsync([("levee.scope", projects[0])], name, "scope"));

        Assert.Equal((LeveeSchema.QuotaNoParentState, LeveeSchema.QuotaNoParentState, "22023"), (unheld.SqlState, nowhere.SqlState, unknown.SqlState));
        Assert.Equal($"g:,p:{organization},p:org-pinned",
            await postgres.TextAsync("select string_agg(key, ',' order by key collate \"C\") from levee_quota where name = $1", name));
    }

    [Fact]
    public async Task Before_its_upgrade_a_Host_counting_across_doesnt_start_and_names_only_those_operations()
    {
        using var host = await BuildAsync();
        await postgres.ExecuteAsync("revoke execute on function levee_quota_take_across(text, text, integer, integer) from app");
        try
        {
            var problems = await ProblemsAsync(host);

            var across = Assert.Single(problems, p => p.Contains("levee_quota_take_across", StringComparison.Ordinal));
            Assert.StartsWith("probe.across_look, probe.across_look_allowed, probe.across_look_mine, probe.across_parent_look, probe.across_send, "
                + "probe.across_send_mine, probe.platform_send, probe.platform_send_unscoped are counted across a parent or the platform", across, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
        Assert.DoesNotContain(await ProblemsAsync(host), p => p.Contains("levee_quota_take_across", StringComparison.Ordinal));
    }

    /// <summary>levee_quota_take_across as the runtime role, in a transaction with <paramref name="settings"/> as a unit of work sets them.</summary>
    private async Task TakeAcrossAsync((string Name, string Value)[] settings, string name, string across)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        foreach (var (setting, value) in settings)
        {
            await using var set = new NpgsqlCommand("select set_config($1, $2, true)", app, tx) { Parameters = { new() { Value = setting }, new() { Value = value } } };
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var take = new NpgsqlCommand("select levee_quota_take_across($1, $2, 5, 3600)", app, tx)
        {
            Parameters = { new() { Value = name }, new() { Value = across } },
        };
        await take.ExecuteScalarAsync(Ct);
        await tx.CommitAsync(Ct);
    }

    private sealed class AcrossDb(DbContextOptions<AcrossDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<AcrossProject>(e =>
        {
            e.ToTable("across_projects");
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Organization).HasColumnName("organization");
        });
    }

    private sealed record AcrossProject(string Id, string Organization);

    private static async Task<IReadOnlyList<string>> ProblemsAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<AcrossDb>().ProblemsAsync(scope.ServiceProvider, Ct);
    }
}

[Operation("probe.across_send", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["send.refused"])]
[Quota("probe.org_sends", By = QuotaBy.Parent, Limit = 2, WindowSeconds = 3600)]
public sealed record SendAcross(string Project, bool Fail = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

[Operation("probe.across_look", "member", Summary = "Looks, counted by the project's organization.")]
[Cached(Seconds = 60)]
[Quota("probe.org_looks", By = QuotaBy.Parent, Limit = 3, WindowSeconds = 3600)]
public sealed record LookAcross(string Project) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

[Operation("probe.across_parent_look", "member", Summary = "Looks at the organization's own level, counted with its projects' looks.", Level = ScopeLevel.Parent)]
[Quota("probe.org_looks", By = QuotaBy.Parent, Limit = 3, WindowSeconds = 3600)]
public sealed record LookAcrossParent : IOperation<int>;

[Operation("probe.across_look_allowed", "member", Summary = "Looks, counted by the organization where it can be.")]
[Quota("probe.org_looks_allowed", By = QuotaBy.Parent, Limit = 5, WindowSeconds = 3600, WhenUncounted = Uncounted.Allow)]
public sealed record LookAcrossAllowed(string Project) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

/// <summary>A caller held to one project, the scope its operations run in.</summary>
public sealed record ProjectCaller(string Subject, string Project) : Principal(Subject), IScopedPrincipal
{
    string IScopedPrincipal.ScopeKey => Project;
}

[Operation("probe.across_send_mine", "member", CallerScoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
[Quota("probe.org_mine", By = QuotaBy.Parent, Limit = 2, WindowSeconds = 3600)]
public sealed record SendMine : IOperation<Unit>;

[Operation("probe.across_look_mine", "member", CallerScoped = true, Summary = "Looks in the caller's project, counted by its organization.")]
[Quota("probe.org_mine", By = QuotaBy.Parent, Limit = 2, WindowSeconds = 3600)]
public sealed record LookMine : IOperation<int>;

internal sealed class SendMineHandler : IOperationHandler<SendMine, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendMine operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

internal sealed class LookMineHandler : IOperationHandler<LookMine, int>
{
    public Task<Result<int>> HandleAsync(LookMine operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

[Operation("probe.platform_send", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
[Quota("probe.platform_sends", By = QuotaBy.Platform, Limit = 3, WindowSeconds = 3600)]
public sealed record SendPlatformWide(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.platform_send_unscoped", "member", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
[Quota("probe.platform_sends", By = QuotaBy.Platform, Limit = 3, WindowSeconds = 3600)]
public sealed record SendPlatformWideUnscoped : IOperation<Unit>;

internal sealed class SendAcrossHandler : IOperationHandler<SendAcross, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendAcross operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(operation.Fail ? Error.Conflict("send.refused", "Refused after its count.") : Result<Unit>.Success(Unit.Value));
}

internal sealed class LookAcrossHandler : IOperationHandler<LookAcross, int>
{
    public Task<Result<int>> HandleAsync(LookAcross operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(LookAcrossRuns.Next(operation.Project));
}

internal sealed class LookAcrossParentHandler : IOperationHandler<LookAcrossParent, int>
{
    public Task<Result<int>> HandleAsync(LookAcrossParent operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class LookAcrossAllowedHandler : IOperationHandler<LookAcrossAllowed, int>
{
    public Task<Result<int>> HandleAsync(LookAcrossAllowed operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(LookAcrossRuns.Next(operation.Project));
}

internal sealed class SendPlatformWideHandler : IOperationHandler<SendPlatformWide, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendPlatformWide operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

internal sealed class SendPlatformWideUnscopedHandler : IOperationHandler<SendPlatformWideUnscoped, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendPlatformWideUnscoped operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<Unit>.Success(Unit.Value));
}

internal static class LookAcrossRuns
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Runs = new(StringComparer.Ordinal);

    public static int Of(string project) => Runs.GetValueOrDefault(project);

    public static int Next(string project) => Runs.AddOrUpdate(project, 1, (_, n) => n + 1);
}

/// <summary>The system in any scope, an organization's connection at its own level, and a project's caller in its project.</summary>
[Refuses("access.denied")]
internal sealed class AcrossAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is SystemPrincipal or Connection or ProjectCaller ? null : Error.Forbidden("access.denied", "No."));
}

/// <summary>Moves a project to another organization while a read of it is admitted: after its transaction pinned its parent, before its count.</summary>
internal sealed class MovesMidRead : IAdmission
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Func<Task>> Moving = new(StringComparer.Ordinal);

    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is LookAcross look && Moving.TryRemove(look.Project, out var move))
        {
            await move();
        }
        return null;
    }
}
