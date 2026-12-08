using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
    [Fact]
    public async Task A_job_commits_or_rolls_back_with_its_operation()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, bob) = NewTenant();

        var queued = await dispatcher.SendAsync(new CreateNoteLater(acme, "milk"), ada, Ct);
        var refused = await dispatcher.SendAsync(new EnqueueThenRefuse(globex), bob, Ct);

        Assert.True(queued.IsSuccess);
        Assert.Equal("probe.refused", refused.Error!.Code);
        const string Jobs = "select count(*) from oxbow_job where kind = 'levee_operation' and args->'input'->>'tenant' = $1";
        Assert.Equal(1, await postgres.CountAsync(Jobs, acme));
        Assert.Equal(0, await postgres.CountAsync(Jobs, globex));
    }

    [Fact]
    public async Task An_enqueue_is_authorized_as_its_caller()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, _) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueElsewhere(acme, globex), ada, Ct);

        Assert.Equal("access.tenant", result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args->'input'->>'tenant' = $1", globex));
    }

    [Theory]
    [InlineData(Unfit.Repeats, "Idempotency.None")]
    [InlineData(Unfit.Secret, "is a secret")]
    [InlineData(Unfit.Streams, "streams")]
    public async Task An_operation_unfit_to_run_as_a_job_is_refused(Unfit unfit, string why)
    {
        var logs = new Logs();
        using var host = Build(logs: logs);
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueUnfit(acme, unfit), ada, Ct);

        // A bug, not a refusal: the caller gets only the trace; the log has why, under it.
        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal), (result.Error!.Kind, result.Error.Code));
        var logged = Assert.Single(logs.Entries, e => e.Exception is InvalidOperationException);
        Assert.Contains(why, logged.Exception!.Message, StringComparison.Ordinal);
        Assert.Contains(result.Error.Trace!, logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_kind_of_the_apps_own_inserted_from_a_handler_is_refused_by_Postgres()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PingLater(acme, Refuse: false), ada, Ct);

        // The app's role enqueues Levee's envelopes alone, each naming who enqueued it: a kind the worker can't hold to its caller isn't one.
        Assert.False(result.IsSuccess);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where kind = 'probe_ping' and args->>'tenant' = $1", acme));
    }

    [Fact]
    public async Task A_job_with_secret_inputs_is_sealed_at_rest()
    {
        using var host = Build(seal: true);
        var (acme, ada) = NewTenant();
        // A sealed job's tenant isn't readable, and other tests seal jobs into the same table: this one's is the one it adds.
        // The secret quoted, as a job's arguments would carry it, its quotes escaped if they're rendered inside a string: the hex
        // of every job's tenant and ids can hold its digits bare.
        const string Sealed = "select count(*) from oxbow_job where kind = 'levee_operation_sealed' and args #>> '{}' like 'oxbow:enc:%' and args::text !~ '\\\\?\"1234\\\\?\"'";
        var before = await postgres.CountAsync(Sealed);

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueUnfit(acme, Unfit.Secret), ada, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(before + 1, await postgres.CountAsync(Sealed));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where kind like 'levee_operation%' and args::text ~ '\\\\?\"1234\\\\?\"'"));
    }

    [Fact]
    public async Task A_value_object_secret_input_reaches_its_handler_through_a_sealed_job_and_is_kept_nowhere()
    {
        using var host = Build(work: true, seal: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        var later = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PullCreditLater(acme, TaxId.Parse("123-45-6789")), ada, "pull-1", Ct);

        Assert.True(later.IsSuccess);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!PullCreditHandler.Read.ContainsKey(acme) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal("123456789", PullCreditHandler.Read[acme]);
        await host.StopAsync(Ct);
        // The whole tax id, with or without its dashes: the hex of the tenant and every job's ids can hold a part of it.
        Assert.Equal(2, await postgres.CountAsync(
            "select count(*) from levee_audit where scope = $1 and input->>'taxId' = '[secret]' and input::text !~ '123-?45-?6789'", acme));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text ~ '123-?45-?6789'"));
        // The key's hash is the input's with the secret as its marker, never a digest of the tax id.
        var kept = await postgres.TextAsync("select encode(input_hash, 'hex') from levee_idempotency where scope = $1 and key = 'pull-1'", acme);
        var unsecret = LeveeJson.WithoutSecrets(new PullCreditLater(acme, TaxId.Parse("111-22-3333")), typeof(PullCreditLater))!.Value;
        Assert.Equal(Convert.ToHexStringLower(Dispatcher.Hash(new WorkScope(acme, false), unsecret, byValue: true)), kept);
    }

    [Fact]
    public async Task A_job_runs_through_the_pipeline_for_whoever_enqueued_it()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater(acme, "milk"), ada, Ct);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from notes where tenant = $1", acme) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create' and subject = $2", acme, ada.Subject));
        Assert.Contains(ada.Subject, RestoreMembers.Restored);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_caller_scoped_job_runs_in_the_scope_its_enqueuer_carried()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var key = new ApiKey($"key_1@{acme}", acme);

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteMineLater(Guid.CreateVersion7(), "milk"), key, Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from notes where tenant = $1", acme) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'milk'", acme));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_jobs_record_says_its_enqueuer_was_established_by_a_key_and_that_it_came_by_job()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteMineLater(Guid.CreateVersion7(), "keyed"), new ApiKey($"key_2@{acme}", acme), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.note_mine'", acme) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        // The job runs as a JobPrincipal, which carries no credential of its own: what's recorded is how its enqueuer was established.
        Assert.Equal("api_key/job", await postgres.TextAsync(
            "select credential || '/' || entry from levee_audit where scope = $1 and operation = 'probe.note_mine'", acme));
        Assert.Equal("api_key/app", await postgres.TextAsync(
            "select credential || '/' || entry from levee_audit where scope = $1 and operation = 'probe.note_mine_later'", acme));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_whose_caller_is_restored_elsewhere_is_cancelled_not_moved()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var subject = $"moved_1@{acme}";

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteMineLater(Guid.CreateVersion7(), "milk"), new ApiKey(subject, acme), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from oxbow_job where state = 'cancelled' and args::text like '%' || $1 || '%'", subject) == 0
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job where state = 'cancelled' and args::text like '%' || $1 || '%'", subject));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where text = 'milk' and tenant in ($1, 'elsewhere')", acme));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_waits_as_long_as_its_failure_says()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var started = DateTimeOffset.UtcNow;

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new VendorBusyLater(), new ApiKey($"key_2@{acme}", acme), Ct);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        const string Waiting = "select count(*) from oxbow_job where kind = 'levee_operation' and args->>'operation' = 'probe.vendor_busy' and args->>'scope' = $1 and state = 'retryable' and scheduled_at > $2";
        while (await postgres.CountAsync(Waiting, acme, started.AddMinutes(9)) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync(Waiting, acme, started.AddMinutes(9)));
        await host.StopAsync(Ct);
    }
}
