using System.Collections.Concurrent;
using System.Data.Common;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.Modules.Tests;

/// <summary>
/// An app that doesn't compose Levee's invitations: no invitation table or function is installed, a person's standing is their
/// memberships alone, read in one statement, and what asks for invitations is refused with the reference that composes them.
/// </summary>
public sealed class InvitationsUncomposedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LeveePostgres> StartAsync(bool jobs = false) =>
        LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = LeveeComposition.Modules,
            Jobs = jobs,
        }, Ct);

    private static IHost Host(LeveePostgres postgres, Commands commands, Logs? logs = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m.Role("owner", "tally.join", "tally.mine")));
        builder.Services.AddDbContext<TallyDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()).AddInterceptors(commands));
        builder.Services.AddLeveePostgres<TallyDb>();
        builder.Services.AddSingleton<IAccessPolicy, PeopleAccess>();
        return builder.Build();
    }

    [Fact]
    public async Task Nothing_of_invitations_is_installed_and_core_still_founds_and_sweeps()
    {
        await using var postgres = await StartAsync(jobs: true);
        await ScalarAsync(postgres.Owner, $"""
            {LeveeSchema.ProcessJobTable()}
            insert into public.levee_idempotency (scope, subject, operation, key, input_hash, expires_at) values
              ('acme', 'ada', 'tally.note', 'spent', '\x00', now() - interval '1 minute'),
              ('acme', 'ada', 'tally.note', 'kept', '\x00', now() + interval '1 day');
            """);

        Assert.Equal(false, await ScalarAsync(postgres.Owner,
            "select to_regclass('public.levee_invitation') is not null or to_regclass('public.levee_parent_invitation') is not null "
            + "or exists (select from pg_proc where proname like 'levee%invitation%')"));
        Assert.Equal(true, await ScalarAsync(postgres.App, "select has_function_privilege('public.levee_membership_found(text)', 'execute')"));
        // Core's sweep, as the jobs' periodic sweep runs it, guards its call to the invitations' sweep, which isn't here.
        await ScalarAsync(postgres.App,
            "do $$ begin perform set_config('levee.platform', 'on', true); perform public.levee_idempotency_sweep_processes('public.oxbow_job'::regclass); end $$");
        Assert.Equal("kept", await ScalarAsync(postgres.Owner, "select string_agg(key, ',') from public.levee_idempotency where scope = 'acme' and subject = 'ada'"));
    }

    [Fact]
    public async Task A_persons_standing_is_their_memberships_alone_partitions_and_parents_in_one_statement()
    {
        await using var postgres = await StartAsync();
        var (workspace, organization) = ($"acme-{Guid.NewGuid():N}", $"org-{Guid.NewGuid():N}");
        await using (var connection = new NpgsqlConnection(postgres.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await LeveeOwner.GrantMembershipAsync(transaction, workspace, "ada", ["owner"], Ct);
            await LeveeOwner.GrantParentMembershipAsync(transaction, organization, "ada", ["owner"], Ct);
            await transaction.CommitAsync(Ct);
        }
        var commands = new Commands();
        using var host = Host(postgres, commands);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        commands.Seen.Clear();
        var standing = await dispatcher.MemberStandingAsync("ada", ["ada@example.test"], Ct);

        Assert.Equal([(workspace, ScopeLevel.Partition), (organization, ScopeLevel.Parent)],
            standing.Memberships.Select(m => (m.Partition, m.Level)).Order().ToArray());
        Assert.Empty(standing.Invitations);
        var read = Assert.Single(commands.Seen, c => c.Contains("levee_membership_mine()", StringComparison.Ordinal));
        Assert.Contains("levee_parent_membership_mine()", read, StringComparison.Ordinal);
        Assert.DoesNotContain("invitation", read, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_asks_for_invitations_is_refused_with_the_reference_that_composes_them()
    {
        await using var postgres = await StartAsync();
        var logs = new Logs();
        using var host = Host(postgres, new Commands(), logs);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var mine = await dispatcher.SendAsync(new MyTallyInvitations(), new Person("ada"), Ct);
        var accepted = await dispatcher.SendAsync(new AcceptTallyInvitation($"acme-{Guid.NewGuid():N}"), new Person("ada"), Ct);
        await host.StopAsync(Ct);

        Assert.Equal((LeveeErrors.Internal, LeveeErrors.Internal), (mine.Error?.Code, accepted.Error?.Code));
        var refusals = logs.Entries.Select(e => e.Exception).OfType<InvalidOperationException>().Select(e => e.Message).ToList();
        Assert.Contains(refusals, m => m.Contains("asked IInvitations to list its own invitations, and the app doesn't compose Levee's invitations", StringComparison.Ordinal));
        Assert.Contains(refusals, m => m.Contains("joins its caller by an invitation (Joins = Join.Invited), and the app doesn't compose Levee's invitations", StringComparison.Ordinal)
            && m.Contains("<PackageReference Include=\"Levee.Invitations\" />", StringComparison.Ordinal));
    }

    private static async Task<object?> ScalarAsync(string connection, string sql)
    {
        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, open);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>Each command the app's context sends, as Postgres is sent it.</summary>
    private sealed class Commands : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Seen { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Seen.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Refuses("access.person")]
    private sealed class PeopleAccess : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
            ValueTask.FromResult(request.Principal is Person ? null : Error.Forbidden("access.person", "People alone."));
    }
}

public sealed record Person(string Subject) : Principal(Subject), IMemberPrincipal;

/// <summary>A person's own pending invitations, which an app composing no invitations has none of.</summary>
[Operation("tally.my_invitations", "tally.mine", Unscoped = true)]
public sealed record MyTallyInvitations : IOperation<int>;

internal sealed class MyTallyInvitationsHandler(IInvitations invitations) : IOperationHandler<MyTallyInvitations, int>
{
    public async Task<Result<int>> HandleAsync(MyTallyInvitations operation, OperationContext context, CancellationToken ct) => (await invitations.MineAsync(ct)).Count;
}

/// <summary>An invitation's acceptance, which the build lets a test's root compose without the module, and the dispatcher refuses.</summary>
[Operation("tally.accept", "tally.join", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptTallyInvitation(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AcceptTallyInvitationHandler : IOperationHandler<AcceptTallyInvitation, Unit>
{
    public Task<Result<Unit>> HandleAsync(AcceptTallyInvitation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
