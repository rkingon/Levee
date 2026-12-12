using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>A module's note, in its own words: what its grant answers for.</summary>
[Operation("probe.module_note", "module-notes", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record ModuleNote(Guid Id, string Tenant, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The same, later, as a job, into the tenant <paramref name="Into"/> names.</summary>
[Operation("probe.module_note_later", "module-notes", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record ModuleNoteLater(Guid Id, string Tenant, string Into, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ModuleNoteHandler(INotes notes) : IOperationHandler<ModuleNote, Unit>
{
    public Task<Result<Unit>> HandleAsync(ModuleNote operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(operation.Id, operation.Tenant, NoteText.From(operation.Text).Value, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class ModuleNoteLaterHandler(IJobs jobs) : IOperationHandler<ModuleNoteLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ModuleNoteLater operation, OperationContext context, CancellationToken ct)
    {
        var enqueued = await jobs.EnqueueAsync(new ModuleNote(operation.Id, operation.Into, operation.Text), null, ct);
        return enqueued.IsSuccess ? Unit.Value : enqueued.Error;
    }
}

/// <summary>The module's grant: a member in their own tenant, unless the module withdrew them.</summary>
internal sealed class ModuleNotesGrant : IAccessGrants
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Withdrawn = new();

    public IReadOnlyCollection<string> Words => ["module-notes"];

    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Member m && request.Scope.Key == m.Tenant && !Withdrawn.ContainsKey(m.Subject));
}

/// <summary>The app's: what a module granted, accepted; its own words, as TenantAccess decides them.</summary>
[Refuses("access.tenant")]
internal sealed class AcceptsModuleGrants : IAccessPolicy
{
    private static readonly TenantAccess Own = new();

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        request.ModuleGranted ? ValueTask.FromResult<Error?>(null)
        : request.Operation.Access == "module-notes" ? ValueTask.FromResult<Error?>(Error.Forbidden("access.tenant", "Not granted."))
        : Own.AuthorizeAsync(request, ct);
}

public sealed partial class PipelineTests
{
    private IHost BuildGranted() => Build(work: true, more: s => s.AddSingleton<IAccessPolicy, AcceptsModuleGrants>().AddSingleton<IAccessGrants, ModuleNotesGrant>());

    private async Task<string> JobStateAsync(Guid note)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string state;
        while ((state = await postgres.TextAsync("select state::text from oxbow_job where args::text like '%' || $1 || '%'", note.ToString())) is "" or "available" or "running" or "retryable"
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        return state;
    }

    [Fact]
    public async Task A_job_a_modules_grant_authorizes_is_enqueued_and_runs_for_whoever_enqueued_it()
    {
        using var host = BuildGranted();
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ModuleNoteLater(id, acme, acme, "milk"), ada, Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        Assert.Equal("completed", await JobStateAsync(id));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.module_note' and subject = $2", acme, ada.Subject));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_into_a_tenant_the_grant_doesnt_reach_is_refused_as_its_enqueued()
    {
        using var host = BuildGranted();
        var (acme, ada) = NewTenant();
        var (globex, _) = NewTenant();

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ModuleNoteLater(Guid.CreateVersion7(), acme, globex, "planted"), ada, Ct);

        Assert.Equal("access.tenant", sent.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args->'input'->>'tenant' = $1", globex));
    }

    [Fact]
    public async Task A_job_whose_grant_is_withdrawn_before_it_runs_never_reaches_its_handler()
    {
        using var host = BuildGranted();
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ModuleNoteLater(id, acme, acme, "late"), ada, Ct);
        ModuleNotesGrant.Withdrawn[ada.Subject] = true;
        await host.StartAsync(Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        Assert.NotEqual("completed", await JobStateAsync(id));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
        await host.StopAsync(Ct);
    }
}
