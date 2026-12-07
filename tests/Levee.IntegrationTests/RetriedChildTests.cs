using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A keyed write whose handler sent writes that commit on their own, then rolled back, retried under its key: each write it
/// sends is kept under a key of the parent's, by its place among the parent's sends of it, so the retry is answered what each
/// committed rather than writing again. Matched by place, not by what it says, and a place no earlier attempt reached runs.
/// </summary>
public sealed class RetriedChildTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<IReadOnlyList<string>> NotesAsync(string tenant) =>
        (await postgres.TextAsync("select coalesce(string_agg(text, '|' order by text), '') from notes where tenant = $1", tenant)).Split('|', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Sends the parent under one key, once per attempt its plan has, each but the last refused after its sends.</summary>
    private static async Task<IReadOnlyList<Result<string>>> RetriedAsync(IHost host, Principal caller, string tenant, params Child[][] attempts)
    {
        var run = Guid.CreateVersion7().ToString("N");
        KeyedParentHandler.Plans[run] = attempts;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        List<Result<string>> answered = [];
        foreach (var _ in attempts)
        {
            answered.Add(await dispatcher.SendAsync(new KeyedParent(tenant, run), caller, $"key-{run}", Ct));
        }
        return answered;
    }

    [Fact]
    public async Task A_retry_after_its_parent_rolled_back_is_answered_what_each_child_committed_and_two_sends_of_one_are_two()
    {
        using var host = StepHosts.Build(postgres);
        var (tenant, ada) = StepHosts.NewTenant();

        var answered = await RetriedAsync(host, ada, tenant, [Child.Note("a"), Child.Note("b")], [Child.Note("a"), Child.Note("b")]);

        Assert.Equal("probe.refused", answered[0].Error!.Code);
        Assert.Equal("a,b", answered[1].Value);
        Assert.Equal(["a", "b"], await NotesAsync(tenant));
    }

    /// <summary>The cost of matching by place: a retry that sends only the second child is answered, in the first place, what the first child committed.</summary>
    [Fact]
    public async Task A_retry_that_sends_fewer_is_answered_by_place_not_by_what_it_sends()
    {
        using var host = StepHosts.Build(postgres);
        var (tenant, ada) = StepHosts.NewTenant();

        var answered = await RetriedAsync(host, ada, tenant, [Child.Note("a"), Child.Note("b")], [Child.Note("b")]);

        Assert.Equal("a", answered[1].Value);
        Assert.Equal(["a", "b"], await NotesAsync(tenant));
    }

    [Fact]
    public async Task A_retry_that_sends_more_runs_each_place_no_earlier_attempt_reached()
    {
        using var host = StepHosts.Build(postgres);
        var (tenant, ada) = StepHosts.NewTenant();

        var answered = await RetriedAsync(host, ada, tenant, [Child.Note("a")], [Child.Note("a"), Child.Note("b")]);

        Assert.Equal("a,b", answered[1].Value);
        Assert.Equal(["a", "b"], await NotesAsync(tenant));
    }

    /// <summary>Each operation's sends are placed apart, so a retry that sends two of them in the other order is answered each; a child's own child is kept the same way.</summary>
    [Fact]
    public async Task A_retry_sending_two_operations_in_another_order_is_answered_each_and_a_childs_child_too()
    {
        using var host = StepHosts.Build(postgres);
        var (tenant, ada) = StepHosts.NewTenant();

        var answered = await RetriedAsync(host, ada, tenant, [Child.Note("a"), Child.Recorded()], [Child.Recorded(), Child.Note("a")]);

        Assert.True(answered[1].IsSuccess, answered[1].Error?.Message);
        Assert.Equal(["a", "as the recorder"], await NotesAsync(tenant));
    }

    /// <summary>A child sent with a key of its own is kept under that one, as a caller's would be.</summary>
    [Fact]
    public async Task A_child_sent_with_its_own_key_keeps_it()
    {
        using var host = StepHosts.Build(postgres);
        var (tenant, ada) = StepHosts.NewTenant();

        var answered = await RetriedAsync(host, ada, tenant, [Child.Note("a", key: "mine")], [Child.Note("a", key: "mine")]);

        // Its own key compares what it's sent, as a caller's does: the retry's note has another id.
        Assert.Equal(LeveeErrors.IdempotencyMismatch, answered[1].Error!.Code);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and key = 'mine'", tenant));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and key like '%child' || chr(31) || '%'", tenant));
    }

    /// <summary>One caller, one key, two tenants: each parent's child is its own, though both write where the other's does.</summary>
    [Fact]
    public async Task One_callers_key_in_two_scopes_keeps_each_parents_children_apart()
    {
        using var host = StepHosts.Build(postgres);
        var (shared, _) = StepHosts.NewTenant();
        var (first, _) = StepHosts.NewTenant();
        var (second, _) = StepHosts.NewTenant();
        var platform = new SystemPrincipal("operator");
        var run = Guid.CreateVersion7().ToString("N");
        KeyedParentHandler.Plans[run] = [[Child.Note("each", tenant: shared)]];
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new KeyedParent(first, run), platform, "one-key", Ct);
        await dispatcher.SendAsync(new KeyedParent(second, run), platform, "one-key", Ct);

        Assert.Equal(["each", "each"], await NotesAsync(shared));
    }

    /// <summary>A process step's write whose children committed and which rolled back is retried by the step: its children are answered what they committed, sealed as the process's results are, and released with its job.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_steps_write_retried_is_answered_its_childrens_kept_answers_which_go_with_its_job(bool seal, bool asCaller)
    {
        using var host = StepHosts.Build(postgres, seal);
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();
        var run = Guid.CreateVersion7().ToString("N");
        // Sent as the run's own principal, the child is still its parent's, by place, not the step's by what it is.
        var child = asCaller ? Child.AsCaller("a") : Child.Note("a");
        KeyedParentHandler.Plans[run] = [[child], [child]];

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartChildStep(tenant, run), ada, Ct)).IsSuccess);
        await StepHosts.EventuallyAsync(() => Task.FromResult(ChildStepProcess.Answers.ContainsKey(run)));

        Assert.Equal(["a"], await NotesAsync(tenant));
        Assert.Equal("a", ChildStepProcess.Answers[run]);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and starts_with(key, 'process' || chr(31)) "
            + "and key like '%' || chr(31) || 'child' || chr(31) || '%'", tenant));
        await host.StopAsync(Ct);
        if (seal)
        {
            // A sealed job's args name no tenant to find it by; its keys go as the unsealed one's do.
            return;
        }
        await postgres.ExecuteAsync($"delete from oxbow_job where args::text like '%{tenant}%'");
        await postgres.ExecuteAsync("revoke all on oxbow_job from app");
        try
        {
            await host.Services.GetRequiredService<Dispatcher>().SweepProcessKeysAsync("public.oxbow_job", Ct);
            Assert.Equal(0, await StepHosts.KeysAsync(postgres, tenant));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
    }
}

/// <summary>What one attempt of the parent sends: a note, a recorder (whose own handler writes a note as the system), or a note under a key of its own.</summary>
public sealed record Child(string Kind, string Text, string? Key, string? Tenant)
{
    public static Child Note(string text, string? key = null, string? tenant = null) => new("note", text, key, tenant);

    public static Child Recorded() => new("recorder", "", null, null);

    /// <summary>A note sent as the parent's own caller: in a process's step, the run's principal, which the step's key would otherwise take.</summary>
    public static Child AsCaller(string text) => new("caller", text, null, null);
}

/// <summary>A keyed write that sends, as the system, writes that commit on their own, and is refused on every attempt but its plan's last.</summary>
[Operation("probe.keyed_parent", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record KeyedParent(string Tenant, string Run) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class KeyedParentHandler(Dispatcher dispatcher) : IOperationHandler<KeyedParent, string>
{
    private static readonly SystemPrincipal Recorder = new("recorder");

    public static ConcurrentDictionary<string, Child[][]> Plans { get; } = new();

    private static readonly ConcurrentDictionary<(string Run, string Tenant), int> Attempts = new();

    public async Task<Result<string>> HandleAsync(KeyedParent operation, OperationContext context, CancellationToken ct)
    {
        var plan = Plans[operation.Run];
        var attempt = Attempts.AddOrUpdate((operation.Run, operation.Tenant), 1, (_, n) => n + 1);
        List<string> said = [];
        foreach (var child in plan[Math.Min(attempt, plan.Length) - 1])
        {
            if (child.Kind is "note" or "caller")
            {
                var note = new CreateNote(context.NewId(), child.Tenant ?? operation.Tenant, child.Text);
                var by = child.Kind == "caller" ? context.Principal : Recorder;
                var sent = child.Key is null ? await dispatcher.SendAsync(note, by, ct) : await dispatcher.SendAsync(note, by, child.Key, ct);
                if (!sent.IsSuccess)
                {
                    return sent.Error;
                }
                said.Add(sent.Value.Text);
            }
            else
            {
                var sent = await dispatcher.SendAsync(new WriteNoteAsRecorder(operation.Tenant, context.NewId()), Recorder, ct);
                if (!sent.IsSuccess)
                {
                    return sent.Error;
                }
            }
        }
        return attempt < plan.Length ? Error.Conflict("probe.refused", "Refused after its sends.") : string.Join(",", said);
    }
}

[Operation("probe.start_child_step", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartChildStep(string Tenant, string Run) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record ChildStepInput(string Tenant, string Run);

internal sealed class StartChildStepHandler(IJobs jobs) : IOperationHandler<StartChildStep, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartChildStep operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new ChildStepInput(operation.Tenant, operation.Run), new JobOptions(MaxAttempts: 5), ct);
        return Unit.Value;
    }
}

/// <summary>A step sending the keyed parent: refused the first time, so the run fails and the step's write is sent again.</summary>
internal sealed class ChildStepProcess : IProcess<ChildStepInput>
{
    public static ConcurrentDictionary<string, string> Answers { get; } = new();

    public async Task RunAsync(ChildStepInput input, ProcessContext context, CancellationToken ct)
    {
        var sent = await context.StepAsync("send", t => context.SendAsync(new KeyedParent(input.Tenant, input.Run), t), ct);
        if (!sent.IsSuccess)
        {
            throw new InvalidOperationException(sent.Error.Code);
        }
        Answers[input.Run] = sent.Value;
    }
}
