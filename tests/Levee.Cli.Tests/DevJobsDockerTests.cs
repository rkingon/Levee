using Npgsql;
using Oxbow;

namespace Levee.Cli.Tests;

/// <summary>
/// The collector's queue on a database dev made, as dev provisions one: read and retried through Oxbow's own client as the
/// jobs role, found by the checkout's container; the app's role, or the owner, named as the jobs role, refused.
/// </summary>
public sealed class DevJobsDockerTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-jobs-docker-").FullName;
    private DevDatabase.Names _names = null!;
    private string _root = null!;
    private string _owner = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (ScaffoldDevTests.Docker() is { } why)
        {
            Assert.Skip($"dev makes each checkout's database in Docker: {why}.");
        }
        // Its own app name, so its container and volume are no other run's.
        File.WriteAllText(Path.Combine(_dir, $"Acme.Queue{Guid.NewGuid().ToString("N")[..8]}.slnx"), "<Solution />");
        _root = DevDatabase.Root(_dir);
        _names = DevDatabase.For(_root);
        var started = await DevDatabase.StartAsync(new DevDatabase.Cli(), _names, DevDatabase.DefaultImage, reset: false,
            refused => DevDatabase.Port(null, refused, DevPorts.Free), Ct);
        _owner = DevDatabase.Connection(_names, started.Port);
        await new DevDatabase.Npgsql(_owner).ReadyAsync(Ct);
        // As dev's provisioning runs it as the owner: the roles, Levee's schema, Oxbow's tables, then the grants.
        foreach (var sql in new[] { OwnerSetup.Roles("app", "jobs"), OwnerSetup.LeveeSchema("public"), OwnerSetup.JobsSchema(), OwnerSetup.Grants("public", "app", "jobs") })
        {
            await OwnerSetup.ExecuteAsync(_owner, sql, Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_names is not null)
        {
            foreach (var args in new[] { new[] { "rm", "--force", "--volumes", _names.Container }, ["volume", "rm", "--force", _names.Volume] })
            {
                await new DevDatabase.Cli().RunAsync(args, CancellationToken.None);
            }
        }
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<long> DeadJobAsync()
    {
        await using var connection = new NpgsqlConnection(_owner);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand("""
            insert into public.oxbow_job (args, kind, max_attempts, queue, state, attempt, finalized_at, errors)
            values ('{"operation":"CreateNote"}', 'levee_operation', 2, 'default', 'discarded', 2, now(),
              array['{"at":"2026-01-01T00:00:00Z","attempt":2,"error":"OperationUnavailableException: internal","trace":null}'::jsonb])
            returning id
            """, connection);
        return (long)(await insert.ExecuteScalarAsync(Ct))!;
    }

    private DevQueues Queues(string role)
    {
        var run = new DevRun(_root);
        run.Add(new DevLaunch("worker", DevProcess.Current, [], JobsRole: role));
        return new DevQueues(_root, run, new DevDatabase.Cli());
    }

    [Fact(Timeout = 10 * 60_000)]
    public async Task The_jobs_role_reads_a_dead_job_and_retries_it_through_oxbows_own_client()
    {
        var id = await DeadJobAsync();
        await using var queues = Queues("jobs");
        var client = (await queues.OpenAsync(Ct)).Client;

        var dead = await DevJobs.ListAsync(client, DevJobs.Asked("dead"), 50, DateTimeOffset.UtcNow, Ct);
        var one = await client.GetAsync(id, Ct);
        var retried = await client.RetryAsync(id, Ct);

        Assert.Equal(id, Assert.Single(dead.Jobs).Id);
        Assert.Equal("internal", Assert.Single(DevJobs.Shown(one!, DateTimeOffset.UtcNow, attempts: true).Attempts!).Code);
        Assert.Equal(JobState.Available, retried!.State);
        Assert.Same(client, (await queues.OpenAsync(Ct)).Client);
    }

    [Fact(Timeout = 10 * 60_000)]
    public async Task The_apps_role_sees_no_job_its_own_transaction_didnt_enqueue_so_the_queue_is_read_as_the_jobs_role()
    {
        await DeadJobAsync();
        await using var connection = new NpgsqlConnection(OwnerSetup.As(_owner, "app"));
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from public.oxbow_job", connection);

        Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
    }

    [Theory(Timeout = 10 * 60_000)]
    [InlineData("app", "no levee_oxbow_worker policy names it")]
    [InlineData("postgres", "bypasses row-level security")]
    public async Task A_launch_that_names_another_role_as_the_jobs_role_is_refused_before_a_row_is_read(string role, string why)
    {
        await using var queues = Queues(role);

        var refused = await Assert.ThrowsAsync<DevQueueRefused>(() => queues.OpenAsync(Ct));

        Assert.Equal(409, refused.Status);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }
}
