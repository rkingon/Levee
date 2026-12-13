using Examples.Adapters;
using Examples.Composition;
using Examples.Onboarding.Application;
using Examples.Onboarding.Contracts;
using Examples.Onboarding.Domain;
using Examples.Tests.Declared;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>A checklist the module writes into a tenant other than its operation's scope, which the database refuses.</summary>
[Operation("test.onboarding.start_elsewhere", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record StartChecklistElsewhere(string Tenant, string Elsewhere) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartChecklistElsewhereHandler(IChecklists checklists) : IOperationHandler<StartChecklistElsewhere, Unit>
{
    public Task<Result<Unit>> HandleAsync(StartChecklistElsewhere operation, OperationContext context, CancellationToken ct)
    {
        checklists.Add(Checklist.Start(Guid.CreateVersion7(), operation.Elsewhere, "elsewhere"));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>
/// A module of the app's own (Onboarding), its table in the app's one context: written and read through the operation's own
/// context, isolated and held by the app's migration, as the app's role.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed class OnboardingTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task The_modules_repository_writes_in_the_operations_own_context_and_reads_it_back()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var started = await Dispatcher.SendAsync(new StartChecklist(id, ada.Tenant, "Invite the team"), ada, Ct);
        var read = await Dispatcher.SendAsync(new ChecklistOf(id, ada.Tenant), ada, Ct);

        Assert.True(started.IsSuccess, started.Error?.Message);
        Assert.Equal(new ChecklistView(id, "Invite the team", false), read.Value);
    }

    [Fact]
    public async Task Another_tenant_reading_the_same_checklist_finds_none_since_the_database_holds_it_to_its_scope()
    {
        var ada = NewMember();
        var bob = NewMember();
        var id = Guid.CreateVersion7();
        Assert.True((await Dispatcher.SendAsync(new StartChecklist(id, ada.Tenant, "Invite the team"), ada, Ct)).IsSuccess);

        // The read finds by id alone: no filter of the module's keeps bob's scope from ada's row, only the policy its mapping declared.
        var elsewhere = await Dispatcher.SendAsync(new ChecklistOf(id, bob.Tenant), bob, Ct);

        Outcomes.Failed(elsewhere, ErrorKind.NotFound, "checklist.missing");
    }

    [Fact]
    public async Task The_database_refuses_the_module_a_row_written_into_another_tenant()
    {
        var ada = NewMember();

        var written = await Dispatcher.SendAsync(new StartChecklistElsewhere(ada.Tenant, $"globex-{Guid.NewGuid():N}"), ada, Ct);

        Outcomes.Failed(written, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
    }

    [Fact]
    public async Task The_migration_installed_the_declared_policy_and_held_the_modules_aggregate()
    {
        var policy = await Owner.RunAsync(pipeline, """
            select string_agg(polname, ',') from pg_policy where polrelid = 'onboarding_checklists'::regclass
            """, Ct);
        var held = await Owner.RunAsync(pipeline, """
            select count(*) from pg_trigger where tgrelid = 'onboarding_checklists'::regclass and tgname = 'levee_aggregate_root'
            """, Ct);

        Assert.Equal("levee_scope", policy);
        Assert.Equal(1L, held);
    }

    [Fact]
    public async Task HoldAggregates_and_dotnet_ef_build_the_model_the_Host_runs()
    {
        await using var scope = pipeline.Host.Services.CreateAsyncScope();
        var running = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model;
        await using var designed = new DesignTimeAppDbContext().CreateDbContext([]);

        var holds = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        holds.HoldAggregates<AppDbContext>();

        Assert.Equal(LeveeSchema.HoldAggregates(running), Assert.IsType<SqlOperation>(Assert.Single(holds.Operations)).Sql);
        Assert.Equal(Mapping(running), Mapping(designed.Model));
    }

    [Fact]
    public async Task A_module_resolves_DbContext_as_the_scopes_own_context()
    {
        await using var one = pipeline.Host.Services.CreateAsyncScope();
        await using var other = pipeline.Host.Services.CreateAsyncScope();

        Assert.Same(one.ServiceProvider.GetRequiredService<AppDbContext>(), one.ServiceProvider.GetRequiredService<DbContext>());
        Assert.NotSame(one.ServiceProvider.GetRequiredService<DbContext>(), other.ServiceProvider.GetRequiredService<DbContext>());
    }

    [Fact]
    public async Task The_Host_maps_the_modules_Host_part_its_callers_made_as_every_requests_and_sent_through_the_pipeline()
    {
        using var http = pipeline.Host.CreateClient(new() { AllowAutoRedirect = false });

        // Signed in as no one, the Host's mapping makes an anonymous caller, and the app's policy refuses it the module's write.
        var started = await http.PostAsync($"/onboarding/acme/checklists/{Guid.CreateVersion7()}", null, Ct);

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, started.StatusCode);
        Assert.Contains("\"code\":\"access.denied\"", await started.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_the_Host_refuses_is_answered_401_by_the_Host_parts_route_before_anything_is_sent()
    {
        using var http = pipeline.Host.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Authorization = new("Bearer", "not-a-token-the-platform-issued");

        var started = await http.PostAsync($"/onboarding/acme/checklists/{Guid.CreateVersion7()}", null, Ct);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, started.StatusCode);
    }

    /// <summary>The module's table as a model maps it: its name, key, each column's name and store type, and its declared isolation.</summary>
    private static string Mapping(IModel model)
    {
        var checklist = model.FindEntityType(typeof(Checklist))!;
        var table = StoreObjectIdentifier.Table(checklist.GetTableName()!, checklist.GetSchema());
        return string.Join("; ", [
            table.DisplayName(),
            string.Join(",", checklist.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName(table))),
            .. checklist.GetProperties().Select(p => $"{p.GetColumnName(table)} {p.GetColumnType()}").Order(StringComparer.Ordinal),
            checklist.FindAnnotation("Levee:ScopeIsolation")?.Value as string ?? "none"]);
    }
}
