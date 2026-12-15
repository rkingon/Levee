using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary>
/// A job queued before 0.17 kept no holder on its row: it was authorized holding none, reaching no other holder's rows, and is
/// run, cancelled and discarded so whatever its operation declares now.
/// </summary>
public sealed partial class HolderPropagationTests
{
    private static readonly SystemPrincipal Platform = new("ops");

    /// <summary>A caller holding none whose jobs this app's policy lets run: their subject names their tenant.</summary>
    private static ApiKey Manager(string tenant) => new($"manager@{tenant}", tenant);

    /// <summary>The row as a node before 0.17 left it: no holder, nor every-holder reach; before 0.11, no target either.</summary>
    private Task AsQueuedBeforeHoldersAsync(long job, bool targetKept = true, string? args = null) =>
        postgres.ExecuteAsync($"""
            update oxbow_job set metadata = metadata - 'levee:holder' - 'levee:holders'{(targetKept ? "" : " - 'levee:target'")},
              args = args || '{args ?? "{}"}'::jsonb
            where id = {job}
            """);

    private async Task<long> SentAsync(Dispatcher dispatcher, IOperation<long> operation, Principal by)
    {
        var queued = await dispatcher.SendAsync(operation, by, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Code);
        return queued.Value;
    }

    private async Task<string> EndedAsync(long job)
    {
        var state = "";
        await StepHosts.EventuallyAsync(async () =>
            (state = await postgres.TextAsync("select coalesce(max(state::text), '') from oxbow_job where id = $1 and state in ('completed', 'cancelled', 'discarded')", job)) != "");
        return state;
    }

    private Task<string> MarksAsync(string tenant) => postgres.TextAsync(
        $"select coalesce(string_agg(coalesce(holder, '') || '=' || seen, ';' order by seen), '') from {HeldMetersDb.Marks} where tenant = $1", tenant);

    private Task<string> ErrorsAsync(long job) =>
        postgres.TextAsync("select coalesce(string_agg(e ->> 'error', ';'), '') from oxbow_job, unnest(errors) e where id = $1", job);

    private static async Task ConnectedAsync(Dispatcher dispatcher, string tenant, Principal one, Principal two)
    {
        await ConnectAsync(dispatcher, tenant, one, "a1");
        await ConnectAsync(dispatcher, tenant, two, "a2");
        await ConnectAsync(dispatcher, tenant, Manager(tenant), "p");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_job_queued_before_holders_runs_holding_none(bool targetKept)
    {
        var (host, dispatcher, tenant, one, two, _) = await StartAsync(work: true);
        using var _ = host;
        await ConnectedAsync(dispatcher, tenant, one, two);
        var job = await SentAsync(dispatcher, new HeldEnqueue(tenant), Manager(tenant));
        await AsQueuedBeforeHoldersAsync(job, targetKept);

        await host.StartAsync(Ct);

        Assert.Equal("completed", await EndedAsync(job));
        await host.StopAsync(Ct);
        Assert.Equal("=job:p", await MarksAsync(tenant));
    }

    /// <summary>Its operation since declared Holders.Any: run so, it would read every agent's rows its enqueuer never could.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task A_job_queued_before_holders_whose_operation_now_reaches_every_holder_isnt_run(bool targetKept, bool delivered)
    {
        var (host, dispatcher, tenant, one, two, _) = await StartAsync(work: true);
        using var _ = host;
        await ConnectedAsync(dispatcher, tenant, one, two);
        var job = await SentAsync(dispatcher, new HeldEnqueue(tenant), Manager(tenant));
        // Enqueued by a delivery's handler before 0.17: its binding names the scope, and no holder.
        await AsQueuedBeforeHoldersAsync(job, targetKept, delivered
            ? $$$"""{"operation": "probe.held_mark_every", "bound": {"namespace": "legacy:{{{tenant}}}", "scope": "{{{tenant}}}", "parent": null, "partition": null, "handedTo": null}}"""
            : """{"operation": "probe.held_mark_every"}""");
        Assert.Equal("probe.held_mark_every", await postgres.TextAsync("select args ->> 'operation' from oxbow_job where id = $1", job));

        await host.StartAsync(Ct);

        Assert.Equal("cancelled", await EndedAsync(job));
        await host.StopAsync(Ct);
        Assert.Equal("", await MarksAsync(tenant));
        Assert.Contains(LeveeErrors.ScopeViolation, await ErrorsAsync(job), StringComparison.Ordinal);
    }

    /// <summary>The platform's work for one agent, its input naming it: from before holders, its row says it was authorized holding none.</summary>
    [Fact]
    public async Task A_job_queued_before_holders_whose_input_now_names_a_holder_isnt_run_and_one_queued_for_it_is()
    {
        var (host, dispatcher, tenant, one, two, _) = await StartAsync(work: true);
        using var _ = host;
        await ConnectedAsync(dispatcher, tenant, one, two);
        var current = await SentAsync(dispatcher, new HeldEnqueueFor(tenant, "agent:1"), Platform);
        var legacy = await SentAsync(dispatcher, new HeldEnqueueFor(tenant, "agent:2"), Platform);
        await AsQueuedBeforeHoldersAsync(legacy);

        await host.StartAsync(Ct);

        Assert.Equal("completed", await EndedAsync(current));
        Assert.Equal("cancelled", await EndedAsync(legacy));
        await host.StopAsync(Ct);
        Assert.Equal("agent:1=for:a1,p", await MarksAsync(tenant));
        Assert.Contains(LeveeErrors.ScopeViolation, await ErrorsAsync(legacy), StringComparison.Ordinal);
    }

    /// <summary>From before targets, its end names where it was authorized: a job whose input now points elsewhere isn't run there.</summary>
    [Theory]
    [InlineData(false, "probe.refused")]
    [InlineData(true, LeveeErrors.ScopeViolation)]
    public async Task A_job_queued_before_targets_runs_only_where_its_end_says_it_was_authorized(bool moved, string code)
    {
        var (host, dispatcher, tenant, _, _, _) = await StartAsync(work: true);
        using var _ = host;
        var job = await SentAsync(dispatcher, new HeldEnqueueEnding(Guid.CreateVersion7(), tenant, Every: false), Manager(tenant));
        await AsQueuedBeforeHoldersAsync(job, targetKept: false);
        if (moved)
        {
            await postgres.ExecuteAsync($"update oxbow_job set args = jsonb_set(args, '{{ending,target}}', '\"t{Guid.CreateVersion7():N}\"') where id = {job}");
            Assert.NotEqual(tenant, await postgres.TextAsync("select args #>> '{ending,target}' from oxbow_job where id = $1", job));
        }

        await host.StartAsync(Ct);

        await EndedAsync(job);
        await host.StopAsync(Ct);
        Assert.Equal(code, await postgres.TextAsync(
            "select error_code from levee_job_end where job_id = $1 and job_table = 'public.oxbow_job'::regclass", job));
    }

    [Fact]
    public async Task A_discard_reaches_every_holder_only_where_its_job_did()
    {
        var (host, dispatcher, tenant, _, _, _) = await StartAsync(work: true);
        using var _ = host;
        var (narrows, widens) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var narrowing = await SentAsync(dispatcher, new HeldEnqueueEnding(narrows, tenant, Every: true), Manager(tenant));
        var widening = await SentAsync(dispatcher, new HeldEnqueueEnding(widens, tenant, Every: false), Manager(tenant));

        await host.StartAsync(Ct);

        Assert.Equal("completed", await EndedAsync(narrowing));
        Assert.Equal("completed", await EndedAsync(widening));
        await host.StopAsync(Ct);
        Assert.Equal($"=discarded:{narrows}", await MarksAsync(tenant));
        Assert.Equal($"discard_refused|{LeveeErrors.ScopeViolation}", await postgres.TextAsync(
            "select state || '|' || refused from levee_job_end where job_id = $1 and job_table = 'public.oxbow_job'::regclass", widening));
    }

    /// <summary>An agent's newly issued key, given another's job id: a job from before holders is no more its to cancel than one held none now.</summary>
    [Fact]
    public async Task A_job_queued_before_holders_is_cancelled_by_a_caller_holding_none_alone()
    {
        var (host, dispatcher, tenant, one, _, _) = await StartAsync();
        using var _ = host;
        var manager = Manager(tenant);
        var unheld = await SentAsync(dispatcher, new HeldEnqueue(tenant), manager);
        var legacy = await SentAsync(dispatcher, new HeldEnqueue(tenant), manager);
        var held = await SentAsync(dispatcher, new HeldEnqueue(tenant), one);
        await AsQueuedBeforeHoldersAsync(legacy);

        async Task<string[]> CancelAsync(Principal by, params long[] jobs) => (await dispatcher.SendAsync(new CancelJobs(tenant, jobs), by, Ct)).Value;

        // Each refusal before the cancel that's let: a row already cancelled answers None too.
        Assert.Equal(["None", "None"], await CancelAsync(one, unheld, legacy));
        Assert.Equal(["None"], await CancelAsync(manager, held));
        Assert.Equal(["Waiting"], await CancelAsync(one, held));
        Assert.Equal(["Waiting", "Waiting"], await CancelAsync(manager, unheld, legacy));
    }
}
