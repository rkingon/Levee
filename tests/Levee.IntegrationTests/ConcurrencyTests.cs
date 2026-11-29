using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed class ConcurrencyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build<TContext>()
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddLeveeOxbow();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    /// <summary>The orders table, once per database: every test in a class shares its fixture's. An order's lines are on its row.</summary>
    private async Task OrdersAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'orders'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table orders (id uuid primary key, tenant text not null, lines jsonb not null default '[]', label text unique);
                {LeveeSchema.Isolation("orders", "tenant")}
                """);
        }
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task Overlapping_edits_of_one_aggregate_commit_one_and_refuse_the_other_as_stale()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;

        // Both read the same version before either writes: no ExpectedVersion, only the overlap itself.
        var edits = await Task.WhenAll(
            dispatcher.SendAsync(new EditHeld(tenant, note.Id, "mine"), ada, Ct),
            dispatcher.SendAsync(new EditHeld(tenant, note.Id, "theirs"), ada, Ct));

        Assert.Single(edits, e => e.IsSuccess);
        Assert.Equal(LeveeErrors.Stale, Assert.Single(edits, e => !e.IsSuccess).Error!.Code);
        var won = edits.Single(e => e.IsSuccess).Value;
        Assert.Equal(won, Assert.Single((await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct)).Value).Text);
    }

    [Fact]
    public async Task An_edit_made_on_a_version_someone_else_changed_since_is_refused()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var seen = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;

        var edited = await dispatcher.SendAsync(new EditNote(seen.Id, tenant, "second", seen.Version), ada, Ct);
        var stale = await dispatcher.SendAsync(new EditNote(seen.Id, tenant, "third", seen.Version), ada, Ct);
        // The same text would write nothing, but the version is the edit's precondition: it's refused all the same.
        var unchanged = await dispatcher.SendAsync(new EditNote(seen.Id, tenant, "second", seen.Version), ada, Ct);
        var current = await dispatcher.SendAsync(new EditNote(seen.Id, tenant, "fourth", edited.Value.Version), ada, Ct);

        Assert.True(edited.IsSuccess);
        Assert.NotEqual(seen.Version, edited.Value.Version);
        Assert.Equal(LeveeErrors.Stale, stale.Error!.Code);
        Assert.Equal(LeveeErrors.Stale, unchanged.Error!.Code);
        Assert.Equal("fourth", current.Value.Text);
    }

    [Fact]
    public async Task A_child_added_to_an_aggregate_is_a_change_to_its_root()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);

        // Each adds a row of its own and changes no column of the order: only the aggregate's version can tell them apart.
        var added = await Task.WhenAll(
            dispatcher.SendAsync(new AddLineHeld(tenant, order, 1), ada, Ct),
            dispatcher.SendAsync(new AddLineHeld(tenant, order, 2), ada, Ct));

        Assert.Single(added, a => a.IsSuccess);
        Assert.Equal(LeveeErrors.Stale, Assert.Single(added, a => !a.IsSuccess).Error!.Code);
        Assert.Equal(1, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    /// <summary>Teams and seats, once per database: a team's members on its row, a seat a row of its own.</summary>
    private async Task TeamsAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'teams'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table teams (id uuid primary key, tenant text not null, members jsonb not null default '[]');
                create table seats (id uuid primary key, tenant text not null, team uuid not null, admin boolean not null);
                {LeveeSchema.Isolation("teams", "tenant")}
                {LeveeSchema.Isolation("seats", "tenant")}
                """);
        }
    }

    [Fact]
    public async Task A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once()
    {
        await TeamsAsync();
        using var host = Build<TeamsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new FormTeam(tenant, team, [first, second]), ada, Ct)).IsSuccess);

        // Each changes a different member, read committed, with no lock: the team's version is all that holds the rule.
        var demoted = await Task.WhenAll(
            dispatcher.SendAsync(new DemoteHeld(tenant, team, first), ada, Ct),
            dispatcher.SendAsync(new DemoteHeld(tenant, team, second), ada, Ct));

        Assert.Single(demoted, d => d.IsSuccess);
        Assert.Equal(LeveeErrors.Stale, Assert.Single(demoted, d => !d.IsSuccess).Error!.Code);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from teams, jsonb_array_elements(members) m where id = $1 and (m->>'Admin')::boolean", team));
        // Retried on the version that won, the rule refuses it.
        var retried = await dispatcher.SendAsync(new DemoteHeld(tenant, team, demoted[0].IsSuccess ? second : first), ada, Ct);
        Assert.Equal("team.admin", retried.Error!.Code);
    }

    [Fact]
    public async Task Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them()
    {
        // The shape the rule above can't hold in: each seat's version is its own row's, so changing two seats conflicts nowhere.
        await TeamsAsync();
        using var host = Build<SeatsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new SeatAdmins(tenant, team, [first, second]), ada, Ct)).IsSuccess);

        var demoted = await Task.WhenAll(
            dispatcher.SendAsync(new DemoteSeatHeld(tenant, team, first), ada, Ct),
            dispatcher.SendAsync(new DemoteSeatHeld(tenant, team, second), ada, Ct));

        Assert.All(demoted, d => Assert.True(d.IsSuccess));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from seats where team = $1 and admin", team));
    }

    [Fact]
    public async Task A_root_without_a_version_is_refused_at_start()
    {
        using var host = Build<UnversionedOrdersDb>();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Order is an aggregate root without a version", refused.Message, StringComparison.Ordinal);
        Assert.Contains("configurationBuilder.AddLeveeConventions()", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_of_the_apps_own_is_no_version()
    {
        using var host = Build<StampedOrdersDb>();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Order is an aggregate root without a version", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_uint_token_of_the_apps_own_is_no_version_moved()
    {
        using var host = Build<RevisedOrdersDb>();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Order is an aggregate root without a version", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_version_a_naming_pass_renamed_is_refused_naming_its_column()
    {
        using var host = Build<RenamedVersionNotesDb>();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Note's version, Version, is mapped to the column \"version\", not xmin", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Property(x => x.Version).HasColumnName(\"xmin\")", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_naming_convention_after_Levees_leaves_the_version_on_xmin()
    {
        using var host = Build<SnakeCaseNotesDb>();

        await host.StartAsync(Ct);

        await using var scope = host.Services.CreateAsyncScope();
        var notes = scope.ServiceProvider.GetRequiredService<SnakeCaseNotesDb>().Model.FindEntityType(typeof(Sample.Domain.Note))!;
        Assert.Equal("xmin", notes.FindProperty(nameof(Sample.Domain.Note.Version))!.GetColumnName());
        Assert.Equal("created_at", notes.FindProperty(nameof(Sample.Domain.Note.CreatedAt))!.GetColumnName());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_versioned_edit_changes_one_aggregate_however_often_it_flushes()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var first = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        var second = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "second"), ada, Ct)).Value;

        var both = await dispatcher.SendAsync(new EditTwo(tenant, first.Id, second.Id, first.Version), ada, Ct);

        Assert.Equal(ErrorKind.Internal, both.Error!.Kind);
        Assert.Equal(["first", "second"], (await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct)).Value.Select(n => n.Text));
    }

    [Fact]
    public async Task A_child_moved_between_aggregates_changes_both()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (from, to, line) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, from), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, to), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new AddLine(tenant, from, line), ada, Ct)).IsSuccess);
        Task<string> Version(Guid order) => postgres.TextAsync("select xmin::text from orders where id = $1", order);
        var (fromBefore, toBefore) = (await Version(from), await Version(to));

        var moved = await dispatcher.SendAsync(new MoveLine(tenant, from, to, line), ada, Ct);

        Assert.True(moved.IsSuccess, moved.Error?.Message);
        Assert.NotEqual(fromBefore, await Version(from));
        Assert.NotEqual(toBefore, await Version(to));
    }

    [Fact]
    public async Task A_save_refused_as_stale_stays_refused_however_often_it_is_tried()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);
        // Loaded at the version its caller saw, then moved by another before its save: the write's WHERE refuses it.
        Competing.Writes[order] = () => postgres.ExecuteAsync($"update orders set label = 'theirs-{order:N}' where id = '{order}'");

        var added = await dispatcher.SendAsync(new AddLineVersioned(tenant, order, version, "after a failed save"), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, added.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    [Fact]
    public async Task A_stale_save_caught_and_reloaded_around_stays_refused()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);
        // Loaded at the version its caller saw, then moved by another before its save: the write's WHERE refuses it.
        Competing.Writes[order] = () => postgres.ExecuteAsync($"update orders set label = 'theirs-{order:N}' where id = '{order}'");

        var added = await dispatcher.SendAsync(new AddLineVersioned(tenant, order, version, "reloaded after a failed save"), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, added.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.order_add_line_versioned'", tenant));
    }

    [Fact]
    public async Task A_failed_save_caught_by_its_handler_fails_the_operation_and_moves_no_version()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (order, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, other), ada, Ct)).IsSuccess);
        var before = await postgres.TextAsync("select xmin::text from orders where id = $1", order);

        // Its save writes the order's line, then an order whose id is taken, which the database refuses.
        var caught = await dispatcher.SendAsync(new AddLineCaught(tenant, order, other), ada, Ct);

        Assert.Equal(LeveeErrors.Conflict, caught.Error!.Code);
        Assert.Equal(before, await postgres.TextAsync("select xmin::text from orders where id = $1", order));
    }

    [Fact]
    public async Task A_save_around_the_unit_of_work_is_refused()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);

        var saved = await dispatcher.SendAsync(new AddLineSavedItself(tenant, order), ada, Ct);

        Assert.Equal(ErrorKind.Internal, saved.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    [Fact]
    public async Task A_save_a_callback_makes_inside_the_unit_of_works_own_fails_it_though_caught()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);

        var echoed = await dispatcher.SendAsync(new AddLineEchoed(tenant, order), ada, Ct);

        Assert.Equal(ErrorKind.Internal, echoed.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    [Fact]
    public async Task The_same_root_loaded_again_is_the_same_aggregate()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var added = await dispatcher.SendAsync(new AddLineVersioned(tenant, order, version, "reloaded"), ada, Ct);

        Assert.True(added.IsSuccess, added.Error?.Message);
        Assert.Equal(2, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    [Fact]
    public async Task A_versioned_edit_whose_callback_opens_another_aggregate_is_refused()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (order, opened) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var added = await dispatcher.SendAsync(new AddLineOpening(tenant, order, opened, version), ada, Ct);

        Assert.Equal(ErrorKind.Internal, added.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from orders where id = $1", opened));
    }

    [Fact]
    public async Task A_versioned_edit_whose_callback_removes_another_aggregate_is_refused()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (order, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, other), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var added = await dispatcher.SendAsync(new AddLineRemoving(tenant, order, other, version), ada, Ct);

        Assert.Equal(ErrorKind.Internal, added.Error!.Kind);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from orders where id = $1", other));
    }

    [Fact]
    public async Task A_stale_edit_is_stale_whatever_else_its_write_would_trip_over()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (order, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, other), ada, Ct)).IsSuccess);
        var label = $"label-{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"update orders set label = '{label}' where id = '{other}'");
        var stale = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture) - 1;

        // Named as the other order is: the write would trip over that too, but it's stale first.
        var named = await dispatcher.SendAsync(new NameOrder(tenant, order, label, stale), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, named.Error!.Code);
    }

    [Fact]
    public async Task An_aggregate_is_removed_with_the_parts_on_its_row()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new AddLine(tenant, order, Guid.CreateVersion7()), ada, Ct)).IsSuccess);

        var removed = await dispatcher.SendAsync(new RemoveOrder(tenant, order), ada, Ct);

        Assert.True(removed.IsSuccess, removed.Error?.Message);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from orders where id = $1", order));
    }

    [Fact]
    public async Task A_versioned_edit_that_replaces_its_root_creates_one_and_is_refused()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new AddLine(tenant, order, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var replaced = await dispatcher.SendAsync(new ReplaceOrder(tenant, order, version), ada, Ct);

        Assert.Equal(ErrorKind.Internal, replaced.Error!.Kind);
        Assert.Equal(1, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    [Fact]
    public async Task A_versioned_edit_whose_callback_changes_another_aggregate_is_refused()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (order, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, other), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var added = await dispatcher.SendAsync(new AddLineAlongside(tenant, order, other, version), ada, Ct);

        Assert.Equal(ErrorKind.Internal, added.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select sum(jsonb_array_length(lines))::bigint from orders where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_root_referring_to_another_by_a_key_alone_is_inserted_after_it_in_one_save()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'yards'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table yards (id uuid primary key, tenant text not null);
                create table pallets (id uuid primary key, tenant text not null, yard_id uuid not null references yards (id));
                {LeveeSchema.Isolation("yards", "tenant")}
                {LeveeSchema.Isolation("pallets", "tenant")}
                """);
        }
        using var host = Build<YardsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (yard, pallet) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var opened = await dispatcher.SendAsync(new OpenYard(tenant, yard, pallet), ada, Ct);

        Assert.True(opened.IsSuccess, opened.Error?.Message);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from pallets where yard_id = $1", yard));
    }

    [Fact]
    public async Task A_stale_edit_is_refused_as_it_loads_its_root_before_its_handler_acts_on_it()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var stale = await dispatcher.SendAsync(new PriceLine(tenant, order, version - 1), ada, Ct);
        var priced = CountingVendor.Calls(order);
        var current = await dispatcher.SendAsync(new PriceLine(tenant, order, version), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, stale.Error!.Code);
        Assert.Equal(0, priced);
        Assert.True(current.IsSuccess, current.Error?.Message);
        Assert.Equal(1, CountingVendor.Calls(order));
    }

    [Fact]
    public async Task A_stale_load_caught_by_its_handler_fails_the_operation()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var stale = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture) - 1;

        var caught = await dispatcher.SendAsync(new AddLineVersioned(tenant, order, stale, "caught at load"), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, caught.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.order_add_line_versioned'", tenant));
    }

    [Fact]
    public async Task A_stale_root_read_without_tracking_is_refused_as_it_loads()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        var stale = await dispatcher.SendAsync(new PriceLine(tenant, order, version - 1, Untracked: true), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, stale.Error!.Code);
        Assert.Equal(0, CountingVendor.Calls(order));
    }

    [Fact]
    public async Task A_typed_id_holds_its_root_and_not_another_read_beside_it()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'bins'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table bins (id uuid primary key);
                create table trays (id uuid primary key);
                {LeveeSchema.Shared("bins")}
                {LeveeSchema.Shared("trays")}
                """);
        }
        var (bin, tray) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await postgres.ExecuteAsync($"insert into bins values ('{bin}'); insert into trays values ('{tray}');");
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from bins where id = $1", bin), System.Globalization.CultureInfo.InvariantCulture);
        using var host = Build<BinsDb>();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BinsDb>();
        using var owner = LeveeOwner.Run();

        async Task<Exception?> LoadAsync(uint expected)
        {
            Levee.EntityFrameworkCore.Aggregates.Begin(db);
            try
            {
                Levee.EntityFrameworkCore.Aggregates.Name(db, new EditBin(new BinId(bin), expected));
                Levee.EntityFrameworkCore.Aggregates.Expect(db);
                await db.Set<Tray>().AsNoTracking().SingleAsync(t => t.Id == new TrayId(tray), Ct);
                return await Record.ExceptionAsync(() => db.Set<Bin>().AsNoTracking().SingleAsync(b => b.Id == new BinId(bin), Ct));
            }
            finally
            {
                Levee.EntityFrameworkCore.Aggregates.End(db);
            }
        }

        Assert.Null(await LoadAsync(version));
        Assert.IsType<DbUpdateConcurrencyException>(await LoadAsync(version - 1));
    }

    [Fact]
    public async Task A_versioned_edit_that_reads_another_root_first_commits()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (order, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, other), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);
        Assert.NotEqual(version.ToString(System.Globalization.CultureInfo.InvariantCulture), await postgres.TextAsync("select xmin::text from orders where id = $1", other));

        var added = await dispatcher.SendAsync(new AddLineAfterReading(tenant, other, order, version), ada, Ct);

        Assert.True(added.IsSuccess, added.Error?.Message);
        Assert.Equal(1, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    [Fact]
    public async Task Two_edits_that_load_the_version_their_callers_saw_are_held_to_it_as_they_write()
    {
        await OrdersAsync();
        using var host = Build<OrdersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var order = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new OpenOrder(tenant, order), ada, Ct)).IsSuccess);
        var version = uint.Parse(await postgres.TextAsync("select xmin::text from orders where id = $1", order), System.Globalization.CultureInfo.InvariantCulture);

        // Both load the root at the version their callers saw; only the write's WHERE can tell them apart.
        var added = await Task.WhenAll(
            dispatcher.SendAsync(new AddLineHeldAt(tenant, order, 1, version), ada, Ct),
            dispatcher.SendAsync(new AddLineHeldAt(tenant, order, 2, version), ada, Ct));

        Assert.Single(added, a => a.IsSuccess);
        Assert.Equal(LeveeErrors.Stale, Assert.Single(added, a => !a.IsSuccess).Error!.Code);
        Assert.Equal(1, await postgres.CountAsync("select jsonb_array_length(lines)::bigint from orders where id = $1", order));
    }

    public static TheoryData<string, string> Unnamed() => new()
    {
        { nameof(EditPlain), "doesn't name the root it edits" },
        { nameof(EditEither), "names more than one root it edits" },
        { nameof(EditRack), "which keys Rack and Shelved in RestrictedDb" },
        { nameof(EditByName), "no aggregate root in RestrictedDb is keyed by one" },
        { nameof(EditPair), "Pair's key is composite (Left, Right)" },
    };

    [Theory]
    [MemberData(nameof(Unnamed))]
    public void A_versioned_operation_names_one_root_of_the_model(string operation, string refused)
    {
        using var db = operation == nameof(EditPair) ? (DbContext)Model<PairsDb>() : Model<RestrictedDb>();
        var type = typeof(ConcurrencyTests).Assembly.GetType($"Levee.IntegrationTests.{operation}")!;

        var (root, problem) = Levee.EntityFrameworkCore.VersionedRoots.Of(db, type);

        Assert.Null(root);
        Assert.Contains(refused, problem, StringComparison.Ordinal);
        Assert.Contains("Fix: ", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_typed_id_names_the_one_root_it_keys()
    {
        using var db = Model<BinsDb>();

        var (root, problem) = Levee.EntityFrameworkCore.VersionedRoots.Of(db, typeof(EditBin));

        Assert.Null(problem);
        Assert.Equal(typeof(Bin), root!.ClrType);
    }

    [Fact]
    public async Task A_versioned_operation_whose_id_keys_more_than_one_root_is_refused_at_start()
    {
        using var host = Build<YardsDb>();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains("EditNote names the root it edits by a Guid, which keys Pallet and Yard in YardsDb", failure?.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string?> Mappings() => new()
    {
        { nameof(OrdersDb), null },
        { nameof(OwnedOnTheRowDb), "an entity, from an aggregate root" },
        { nameof(TptOrdersDb), "aggregate root in an inheritance hierarchy" },
        { nameof(DerivedRootDb), "aggregate root in an inheritance hierarchy" },
        { nameof(SplitOrdersDb), "split across several" },
        { nameof(ChildTableDb), "navigates to Slat" },
        { nameof(RootReferenceDb), "navigates to Crate" },
        { nameof(OwnedTableDb), "navigates to Slat" },
        { nameof(OwnedSplitDb), "navigates to Lid" },
        { nameof(LinkedDb), "navigates to CrateTag" },
        { nameof(CascadingDb), "by a key whose delete deletes Shelved" },
        { nameof(CascadingThroughDb), "by a key whose delete deletes Shelved" },
        { nameof(RestrictedDb), null },
    };

    [Theory]
    [MemberData(nameof(Mappings))]
    public void An_aggregate_is_mapped_on_its_roots_row(string context, string? refused)
    {
        using var db = context switch
        {
            nameof(OrdersDb) => (DbContext)Model<OrdersDb>(),
            nameof(OwnedOnTheRowDb) => Model<OwnedOnTheRowDb>(),
            nameof(TptOrdersDb) => Model<TptOrdersDb>(),
            nameof(DerivedRootDb) => Model<DerivedRootDb>(),
            nameof(SplitOrdersDb) => Model<SplitOrdersDb>(),
            nameof(ChildTableDb) => Model<ChildTableDb>(),
            nameof(RootReferenceDb) => Model<RootReferenceDb>(),
            nameof(OwnedTableDb) => Model<OwnedTableDb>(),
            nameof(OwnedSplitDb) => Model<OwnedSplitDb>(),
            nameof(CascadingDb) => Model<CascadingDb>(),
            nameof(CascadingThroughDb) => Model<CascadingThroughDb>(),
            nameof(RestrictedDb) => Model<RestrictedDb>(),
            _ => Model<LinkedDb>(),
        };

        var problem = Levee.EntityFrameworkCore.AggregateLanguage.Problem(db.Model);

        if (refused is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(refused, problem, StringComparison.Ordinal);
        }
    }

    /// <summary>A context's model alone, built without a database.</summary>
    private static TContext Model<TContext>()
        where TContext : DbContext =>
        (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=unused").Options)!;

    [Fact]
    public void The_version_is_Postgres_s_own_and_no_migration_creates_it()
    {
        using var db = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql("Host=unused").Options);

        var version = db.Model.FindEntityType(typeof(Sample.Domain.Note))!.FindProperty(nameof(Sample.Domain.Note.Version))!;

        Assert.Equal("xmin", version.GetColumnName());
        Assert.True(version.IsConcurrencyToken);
        Assert.DoesNotContain("xmin", db.Database.GenerateCreateScript(), StringComparison.Ordinal);
    }
}

/// <summary>Two calls that meet here have both read before either writes.</summary>
internal static class Overlap
{
    private static readonly ConcurrentDictionary<Guid, (TaskCompletionSource Both, int[] Arrived)> Gates = new();

    public static async Task MeetAsync(Guid key, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd(key, _ => (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), [0]));
        if (Interlocked.Increment(ref gate.Arrived[0]) == 2)
        {
            gate.Both.SetResult();
        }
        await gate.Both.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }
}

/// <summary>An edit with no expected version, held until another has read the same note.</summary>
[Operation("probe.edit_held", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditHeld(string Tenant, Guid Id, string Text) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EditHeldHandler(INotes notes, IFlush flush) : IOperationHandler<EditHeld, string>
{
    public async Task<Result<string>> HandleAsync(EditHeld operation, OperationContext context, CancellationToken ct)
    {
        var note = (await notes.FindAsync(operation.Id, ct))!;
        await Overlap.MeetAsync(operation.Id, ct);
        note.Edit(Sample.Domain.NoteText.From(operation.Text).Value);
        await flush.FlushAsync(ct);
        return note.Text.Value;
    }
}

public sealed class Order : IAggregateRoot
{
    private readonly List<OrderLine> _lines = [];

    private Order(Guid id, string tenant)
    {
        Id = id;
        Tenant = tenant;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    /// <summary>On the order's own row, so a change to one is a write of the order.</summary>
    public IReadOnlyList<OrderLine> Lines => _lines;

    public string? Label { get; private set; }

    public static Order Open(Guid id, string tenant) => new(id, tenant);

    public void Name(string label) => Label = label;

    public void Add(Guid line, int amount) => _lines.Add(new OrderLine(line, amount));

    public void Take(Order from, Guid line)
    {
        var taken = from._lines.Single(l => l.Id == line);
        from._lines.Remove(taken);
        _lines.Add(taken);
    }
}

public sealed record OrderLine(Guid Id, int Amount);

internal class OrdersDb : DbContext
{
    public OrdersDb(DbContextOptions<OrdersDb> options)
        : base(options)
    {
        SavingChanges += (_, _) =>
        {
            if (Alongside is { } other)
            {
                Alongside = null;
                other.Add(Guid.CreateVersion7(), 1);
            }
            if (Opening is { } opened)
            {
                Opening = null;
                Add(opened);
            }
            if (Removing is { } removed)
            {
                Removing = null;
                Remove(Set<Order>().Single(o => o.Id == removed));
            }
        };
        SavedChanges += (_, _) =>
        {
            if (Echo is { } echo)
            {
                Echo = null;
                echo.Order.Add(echo.Line, 1);
                try
                {
                    SaveChanges();
                }
                catch (InvalidOperationException)
                {
                    // Caught, as a callback that means well would: the operation must fail all the same.
                }
            }
        };
    }

    /// <summary>A line a callback adds and saves after the unit of work's own save: a save inside a save.</summary>
    public (Order Order, Guid Line)? Echo { get; set; }

    /// <summary>An order a callback adds a line to as the next save begins, beside whatever the save writes.</summary>
    public Order? Alongside { get; set; }

    /// <summary>An order a callback opens as the next save begins, beside whatever the save writes.</summary>
    public Order? Opening { get; set; }

    /// <summary>An order a callback loads and removes as the next save begins, beside whatever the save writes.</summary>
    public Guid? Removing { get; set; }

    protected OrdersDb(DbContextOptions options)
        : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Order>(e =>
        {
            e.ToTable("orders");
            e.Property(o => o.Id).HasColumnName("id");
            e.Property(o => o.Tenant).HasColumnName("tenant");
            e.Property(o => o.Label).HasColumnName("label");
            // The private list is what's mapped; what the order shows is a read-only view of it.
            e.Ignore(o => o.Lines);
            e.ComplexCollection<List<OrderLine>, OrderLine>("_lines", l => l.ToJson("lines"));
        });
    }
}

/// <summary>Its root versioned by a token of the app's own, which nothing but the app moves.</summary>
internal sealed class StampedOrdersDb(DbContextOptions<StampedOrdersDb> options) : OrdersDb(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().Property<string>("Stamp").IsConcurrencyToken();
    }
}

/// <summary>Notes with every column renamed snake_case in the model, the version too, as an app's naming pass might.</summary>
internal sealed class RenamedVersionNotesDb(DbContextOptions<RenamedVersionNotesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Sample.Domain.Note>().ToTable(SampleDbContext.NotesTable).Property(n => n.Text).HasConversion(SampleDbContext.TextColumn);
        foreach (var property in modelBuilder.Entity<Sample.Domain.Note>().Metadata.GetProperties())
        {
            property.SetColumnName(SnakeCaseColumns.Snake(property.Name));
        }
    }
}

/// <summary>Notes named by a naming convention the app adds after Levee's.</summary>
internal sealed class SnakeCaseNotesDb(DbContextOptions<SnakeCaseNotesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.AddLeveeConventions();
        configurationBuilder.Conventions.Add(_ => new SnakeCaseColumns());
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Sample.Domain.Note>().ToTable(SampleDbContext.NotesTable).Property(n => n.Text).HasConversion(SampleDbContext.TextColumn);
    }
}

/// <summary>Every Note column snake_case, at a convention's precedence, as a naming package's convention renames them.</summary>
internal sealed class SnakeCaseColumns : Microsoft.EntityFrameworkCore.Metadata.Conventions.IModelFinalizingConvention
{
    public static string Snake(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));

    public void ProcessModelFinalizing(Microsoft.EntityFrameworkCore.Metadata.Builders.IConventionModelBuilder modelBuilder,
        Microsoft.EntityFrameworkCore.Metadata.Conventions.IConventionContext<Microsoft.EntityFrameworkCore.Metadata.Builders.IConventionModelBuilder> context)
    {
        foreach (var property in modelBuilder.Metadata.FindEntityType(typeof(Sample.Domain.Note))!.GetProperties())
        {
            property.Builder.HasColumnName(Snake(property.Name));
        }
    }
}

/// <summary>Its root held by a uint token of the app's own, without Levee's conventions.</summary>
internal sealed class RevisedOrdersDb(DbContextOptions<RevisedOrdersDb> options) : OrdersDb(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().Property<uint>("Revision").IsConcurrencyToken();
    }
}

internal sealed class UnversionedOrdersDb(DbContextOptions<UnversionedOrdersDb> options) : OrdersDb(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }
}

[Operation("probe.order_open", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record OpenOrder(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Adds a line, held until another has read the same order.</summary>
[Operation("probe.order_add_line_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record AddLineHeld(string Tenant, Guid Order, int Amount) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.order_add_line", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record AddLine(string Tenant, Guid Order, Guid Line) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.order_move_line", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MoveLine(string Tenant, Guid From, Guid To, Guid Line) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Adds a line and opens an order whose id is taken, catches the save's refusal, lets go of both, and goes on as if it had written.</summary>
[Operation("probe.order_add_line_caught", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record AddLineCaught(string Tenant, Guid Order, Guid Taken) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AddLineCaughtHandler(IOrders orders) : IOperationHandler<AddLineCaught, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineCaught operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.Add(Order.Open(operation.Taken, operation.Tenant));
        try
        {
            await orders.SaveAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Swallowed, and both let go of: the commit has nothing left to write.
            orders.Forget();
        }
        return Unit.Value;
    }
}

[Operation("probe.order_remove", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RemoveOrder(string Tenant, Guid Order) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RemoveOrderHandler(IOrders orders) : IOperationHandler<RemoveOrder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RemoveOrder operation, OperationContext context, CancellationToken ct)
    {
        orders.Remove(await orders.FindAsync(operation.Order, ct));
        return Unit.Value;
    }
}

/// <summary>Held to one order's version, adds a line to it while the context's callback opens another order.</summary>
[Operation("probe.order_add_line_opening", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineOpening(string Tenant, Guid Order, Guid Opened, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineOpeningHandler(IOrders orders) : IOperationHandler<AddLineOpening, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineOpening operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.OpenAlongside(operation.Opened, operation.Tenant);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to one order's version, adds a line to it while the context's callback removes another order.</summary>
[Operation("probe.order_add_line_removing", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineRemoving(string Tenant, Guid Order, Guid Removed, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineRemovingHandler(IOrders orders) : IOperationHandler<AddLineRemoving, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineRemoving operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.RemoveAlongside(operation.Removed);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to a version, names its order.</summary>
[Operation("probe.order_name", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NameOrder(string Tenant, Guid Order, string Label, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class NameOrderHandler(IOrders orders) : IOperationHandler<NameOrder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NameOrder operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Name(operation.Label);
        return Unit.Value;
    }
}

/// <summary>Held to a version, removes its order, then opens one with the same id in its place.</summary>
[Operation("probe.order_replace", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplaceOrder(string Tenant, Guid Order, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class ReplaceOrderHandler(IOrders orders) : IOperationHandler<ReplaceOrder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReplaceOrder operation, OperationContext context, CancellationToken ct)
    {
        orders.Remove(await orders.FindAsync(operation.Order, ct));
        await orders.SaveAsync(ct);
        orders.Add(Order.Open(operation.Order, operation.Tenant));
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to one order's version, adds a line to it while the context's callback adds one to another.</summary>
[Operation("probe.order_add_line_alongside", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineAlongside(string Tenant, Guid Order, Guid Other, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineAlongsideHandler(IOrders orders) : IOperationHandler<AddLineAlongside, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineAlongside operation, OperationContext context, CancellationToken ct)
    {
        orders.ChangeAlongside(await orders.FindAsync(operation.Other, ct));
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Adds a line and saves through EF itself.</summary>
[Operation("probe.order_add_line_saved_itself", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineSavedItself(string Tenant, Guid Order) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AddLineSavedItselfHandler(IOrders orders) : IOperationHandler<AddLineSavedItself, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineSavedItself operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        await orders.SaveItselfAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Adds a line and saves, while the context's callback saves another inside that save.</summary>
[Operation("probe.order_add_line_echoed", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record AddLineEchoed(string Tenant, Guid Order) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AddLineEchoedHandler(IOrders orders) : IOperationHandler<AddLineEchoed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineEchoed operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.EchoOnSave(operation.Order, context.NewId());
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to one note's version, then edits that note and another, saving between.</summary>
[Operation("probe.edit_two", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditTwo(string Tenant, Guid First, Guid Second, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => First;
}

internal sealed class EditTwoHandler(INotes notes, IFlush flush) : IOperationHandler<EditTwo, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EditTwo operation, OperationContext context, CancellationToken ct)
    {
        (await notes.FindAsync(operation.First, ct))!.Edit(Sample.Domain.NoteText.From("first, edited").Value);
        await flush.FlushAsync(ct);
        (await notes.FindAsync(operation.Second, ct))!.Edit(Sample.Domain.NoteText.From("second, edited").Value);
        await flush.FlushAsync(ct);
        return Unit.Value;
    }
}

internal sealed class AddLineHandler(IOrders orders) : IOperationHandler<AddLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLine operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(operation.Line, 1);
        return Unit.Value;
    }
}

internal sealed class MoveLineHandler(IOrders orders) : IOperationHandler<MoveLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MoveLine operation, OperationContext context, CancellationToken ct)
    {
        var from = await orders.FindAsync(operation.From, ct);
        (await orders.FindAsync(operation.To, ct)).Take(from, operation.Line);
        return Unit.Value;
    }
}

public interface IOrders : IRepository<Order>
{
    void Add(Order order);

    Task<Order> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Reads an order without tracking it.</summary>
    Task<Order> ReadAsync(Guid id, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    /// <summary>Lets go of what's loaded, as a repository that reads afresh would.</summary>
    void Forget();

    /// <summary>Saves through EF itself, around the unit of work: what LEVEE004 refuses the spelling of.</summary>
    Task SaveItselfAsync(CancellationToken ct);

    /// <summary>Has the context's own callback add a line to an order and save it, once the next save is written.</summary>
    void EchoOnSave(Guid order, Guid line);

    /// <summary>Has the context's own callback add a line to a loaded order as the next save begins.</summary>
    void ChangeAlongside(Order order);

    void Remove(Order order);

    /// <summary>Has the context's own callback open an order as the next save begins.</summary>
    void OpenAlongside(Guid id, string tenant);

    /// <summary>Has the context's own callback load and remove an order as the next save begins.</summary>
    void RemoveAlongside(Guid id);

}

[Adapter]
internal sealed class EfOrders(OrdersDb db, IFlush flush) : IOrders
{
    public void Add(Order order) => db.Add(order);

    public Task<Order> FindAsync(Guid id, CancellationToken ct) => db.Set<Order>().SingleAsync(o => o.Id == id, ct);

    public Task<Order> ReadAsync(Guid id, CancellationToken ct) => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == id, ct);

    public Task SaveAsync(CancellationToken ct) => flush.FlushAsync(ct);

    public void Forget() => db.ChangeTracker.Clear();

    public Task SaveItselfAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public void EchoOnSave(Guid order, Guid line) => db.Echo = (db.Set<Order>().Local.Single(o => o.Id == order), line);

    public void ChangeAlongside(Order order) => db.Alongside = order;

    public void Remove(Order order) => db.Remove(order);

    public void OpenAlongside(Guid id, string tenant) => db.Opening = Order.Open(id, tenant);

    public void RemoveAlongside(Guid id) => db.Removing = id;

}

/// <summary>Another transaction's write to an order, committed once a handler has loaded it at the version its caller saw.</summary>
internal static class Competing
{
    public static readonly ConcurrentDictionary<Guid, Func<Task>> Writes = new();

    public static Task WriteAsync(Guid order) => Writes.TryRemove(order, out var write) ? write() : Task.CompletedTask;
}

/// <summary>Held to a version, adds a line and saves; then, as <see cref="Again"/> says, saves again after a failed save, or reloads and adds another.</summary>
[Operation("probe.order_add_line_versioned", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineVersioned(string Tenant, Guid Order, uint Version, string Again) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineVersionedHandler(IOrders orders) : IOperationHandler<AddLineVersioned, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineVersioned operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Again == "caught at load")
        {
            try
            {
                await orders.FindAsync(operation.Order, ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Caught, and let go of: the commit must still refuse what the load refused.
                orders.Forget();
            }
            return Unit.Value;
        }
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        await Competing.WriteAsync(operation.Order);
        if (operation.Again is "after a failed save" or "reloaded after a failed save")
        {
            try
            {
                await orders.SaveAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Caught, and gone on from: the commit must still refuse what this save refused.
            }
            if (operation.Again == "reloaded after a failed save")
            {
                orders.Forget();
                await orders.FindAsync(operation.Order, ct);
                await orders.SaveAsync(ct);
            }
            return Unit.Value;
        }
        await orders.SaveAsync(ct);
        orders.Forget();
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 2);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

internal sealed class OpenOrderHandler(IOrders orders) : IOperationHandler<OpenOrder, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenOrder operation, OperationContext context, CancellationToken ct)
    {
        orders.Add(Order.Open(operation.Id, operation.Tenant));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class AddLineHeldHandler(IOrders orders) : IOperationHandler<AddLineHeld, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineHeld operation, OperationContext context, CancellationToken ct)
    {
        var order = await orders.FindAsync(operation.Order, ct);
        await Overlap.MeetAsync(operation.Order, ct);
        order.Add(context.NewId(), operation.Amount);
        return Unit.Value;
    }
}

/// <summary>An order split across a table per type: one version can't cover two rows.</summary>
internal sealed class TptOrdersDb(DbContextOptions<TptOrdersDb> options) : OrdersDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order2>().ToTable("orders2");
        modelBuilder.Entity<RushOrder>().ToTable("rush_orders");
    }
}

public sealed class RushOrder : Order2;

public class Order2 : IAggregateRoot
{
    public Guid Id { get; private set; }
}

internal sealed class DerivedRootDb(DbContextOptions<DerivedRootDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Plain>();
        modelBuilder.Entity<RootOfPlain>();
    }
}

public class Plain
{
    public Guid Id { get; private set; }
}

/// <summary>Only the derived type is a root, its base a plain entity sharing its table.</summary>
public sealed class RootOfPlain : Plain, IAggregateRoot;

/// <summary>An order whose tenant lives in a table of its own: an edit there is no write of the order's row.</summary>
internal sealed class SplitOrdersDb(DbContextOptions<SplitOrdersDb> options) : OrdersDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().SplitToTable("order_tenants", t => t.Property(o => o.Tenant));
    }
}

/// <summary>A crate's parts owned on its own row, in a JSON column and on its table: entities still, with keys of their own.</summary>
internal sealed class OwnedOnTheRowDb(DbContextOptions<OwnedOnTheRowDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.OwnsMany(c => c.Slats, s => s.ToJson());
        e.OwnsOne(c => c.Lid);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate's slats, each an entity on a table of its own.</summary>
internal sealed class ChildTableDb(DbContextOptions<ChildTableDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.HasMany(c => c.Slats).WithOne();
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate that navigates to another aggregate's root.</summary>
internal sealed class RootReferenceDb(DbContextOptions<RootReferenceDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.HasOne(c => c.Next).WithMany();
        e.Ignore(c => c.Slats);
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate's slats owned, but on a table of their own (EF's default for OwnsMany).</summary>
internal sealed class OwnedTableDb(DbContextOptions<OwnedTableDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.OwnsMany(c => c.Slats);
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate's lid on its row, but one of its properties split onto a table of its own.</summary>
internal sealed class OwnedSplitDb(DbContextOptions<OwnedSplitDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.OwnsOne(c => c.Lid, l => l.SplitToTable("lid_colors", t => t.Property(x => x.Color)));
        e.Ignore(c => c.Slats);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate that refers to the shelf it's on by its id, with EF's default for a required key: deleting the shelf deletes it.</summary>
internal class CascadingDb : DbContext
{
    public CascadingDb(DbContextOptions<CascadingDb> options)
        : base(options)
    {
    }

    protected CascadingDb(DbContextOptions options)
        : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Rack>();
        modelBuilder.Entity<Shelved>().HasOne<Rack>().WithMany().HasForeignKey(c => c.Rack);
    }
}

/// <summary>A crate on a bay that isn't an aggregate, with EF's default for a required key: deleting the bay deletes it.</summary>
internal sealed class CascadingThroughDb(DbContextOptions<CascadingThroughDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Bay>();
        modelBuilder.Entity<Shelved>().HasOne<Bay>().WithMany().HasForeignKey(c => c.Rack);
    }
}

public sealed class Bay
{
    public Guid Id { get; private set; }
}

/// <summary>The same reference, restricted: a shelf with crates on it isn't deleted.</summary>
internal sealed class RestrictedDb(DbContextOptions<RestrictedDb> options) : CascadingDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Shelved>().HasOne<Rack>().WithMany().HasForeignKey(c => c.Rack).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class Rack : IAggregateRoot
{
    public Guid Id { get; private set; }
}

public sealed class Shelved : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Rack { get; private set; }
}

/// <summary>A crate linked to tags many-to-many: the link is a row of a join table.</summary>
internal sealed class LinkedDb(DbContextOptions<LinkedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.HasMany(c => c.Tags).WithMany();
        e.Ignore(c => c.Slats);
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Next);
    });
}

public sealed class Crate : IAggregateRoot
{
    public Guid Id { get; private set; }

    public List<Slat> Slats { get; private set; } = [];

    public Lid? Lid { get; private set; }

    public Crate? Next { get; private set; }

    public List<CrateTag> Tags { get; private set; } = [];
}

public sealed class Slat
{
    public Guid Id { get; private set; }
}

public sealed class Lid
{
    public string Color { get; private set; } = "";

    public string Finish { get; private set; } = "";
}

public sealed class CrateTag
{
    public Guid Id { get; private set; }
}

/// <summary>A pallet refers to its yard by a key alone: no navigation, restricted, and still inserted after it.</summary>
internal sealed class YardsDb(DbContextOptions<YardsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Yard>(e =>
        {
            e.ToTable("yards");
            e.Property(y => y.Id).HasColumnName("id");
            e.Property(y => y.Tenant).HasColumnName("tenant");
        });
        modelBuilder.Entity<Pallet>(e =>
        {
            e.ToTable("pallets");
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Tenant).HasColumnName("tenant");
            e.Property(p => p.YardId).HasColumnName("yard_id");
            e.HasOne<Yard>().WithMany().HasForeignKey(p => p.YardId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public sealed class Yard(Guid id, string tenant) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;
}

public sealed class Pallet(Guid id, string tenant, Guid yardId) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public Guid YardId { get; private set; } = yardId;
}

/// <summary>Opens a yard with a pallet in it, the pallet added first.</summary>
[Operation("probe.yard_open", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record OpenYard(string Tenant, Guid Yard, Guid Pallet) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface IYards : IRepository<Yard>
{
    void Add(Yard yard);
}

public interface IPallets : IRepository<Pallet>
{
    void Add(Pallet pallet);
}

[Adapter]
internal sealed class EfYards(YardsDb db) : IYards
{
    public void Add(Yard yard) => db.Add(yard);
}

[Adapter]
internal sealed class EfPallets(YardsDb db) : IPallets
{
    public void Add(Pallet pallet) => db.Add(pallet);
}

internal sealed class OpenYardHandler(IYards yards, IPallets pallets) : IOperationHandler<OpenYard, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenYard operation, OperationContext context, CancellationToken ct)
    {
        pallets.Add(new Pallet(operation.Pallet, operation.Tenant, operation.Yard));
        yards.Add(new Yard(operation.Yard, operation.Tenant));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Prices a line with a vendor once it has loaded the order, then adds it.</summary>
[Operation("probe.order_price_line", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PriceLine(string Tenant, Guid Order, uint Version, bool Untracked = false) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

[Port]
public interface IPartsVendor
{
    Task<int> PriceAsync(Guid order, CancellationToken ct);
}

/// <summary>A paid call, counted per order.</summary>
[Adapter]
internal sealed class CountingVendor : IPartsVendor
{
    private static readonly ConcurrentDictionary<Guid, int> Priced = new();

    public static int Calls(Guid order) => Priced.GetValueOrDefault(order);

    public Task<int> PriceAsync(Guid order, CancellationToken ct) => Task.FromResult(Priced.AddOrUpdate(order, 1, (_, n) => n + 1));
}

internal sealed class PriceLineHandler(IOrders orders, IPartsVendor vendor) : IOperationHandler<PriceLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PriceLine operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Untracked)
        {
            // Read only, to price: what's held is the load, whatever follows it.
            await orders.ReadAsync(operation.Order, ct);
            await vendor.PriceAsync(operation.Order, ct);
            return Unit.Value;
        }
        var order = await orders.FindAsync(operation.Order, ct);
        order.Add(context.NewId(), await vendor.PriceAsync(operation.Order, ct));
        return Unit.Value;
    }
}

/// <summary>Reads one order, then adds a line to the one it names.</summary>
[Operation("probe.order_add_line_after_reading", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineAfterReading(string Tenant, Guid Read, Guid Order, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineAfterReadingHandler(IOrders orders) : IOperationHandler<AddLineAfterReading, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineAfterReading operation, OperationContext context, CancellationToken ct)
    {
        await orders.FindAsync(operation.Read, ct);
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        return Unit.Value;
    }
}

/// <summary>Held to a version, adds a line once another has loaded the same order.</summary>
[Operation("probe.order_add_line_held_at", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineHeldAt(string Tenant, Guid Order, int Amount, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineHeldAtHandler(IOrders orders) : IOperationHandler<AddLineHeldAt, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineHeldAt operation, OperationContext context, CancellationToken ct)
    {
        var order = await orders.FindAsync(operation.Order, ct);
        await Overlap.MeetAsync(operation.Order, ct);
        order.Add(context.NewId(), operation.Amount);
        return Unit.Value;
    }
}

// Not operations: what start would find of each, checked against a model alone.
public sealed record EditPlain(uint Version) : IVersionedOperation
{
    uint IVersionedOperation.ExpectedVersion => Version;
}

public sealed record EditEither(Guid Id, string Name, uint Version) : IVersionedOperation<Guid>, IVersionedOperation<string>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;

    string IVersionedOperation<string>.RootId => Name;
}

public sealed record EditRack(Guid Id, uint Version) : IVersionedOperation<Guid>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;
}

public sealed record EditByName(string Name, uint Version) : IVersionedOperation<string>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    string IVersionedOperation<string>.RootId => Name;
}

public sealed record EditPair(Guid Left, uint Version) : IVersionedOperation<Guid>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Left;
}

public sealed record EditBin(BinId Bin, uint Version) : IVersionedOperation<BinId>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    BinId IVersionedOperation<BinId>.RootId => Bin;
}

/// <summary>A root keyed by two ids together.</summary>
internal sealed class PairsDb(DbContextOptions<PairsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Pair>().HasKey(p => new { p.Left, p.Right });
}

public sealed class Pair : IAggregateRoot
{
    public Guid Left { get; private set; }

    public Guid Right { get; private set; }
}

public readonly record struct BinId(Guid Value);

public readonly record struct TrayId(Guid Value);

/// <summary>Two roots keyed by Guids, each through a typed id of its own.</summary>
internal sealed class BinsDb(DbContextOptions<BinsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Bin>(e =>
        {
            e.ToTable("bins");
            e.Property(b => b.Id).HasColumnName("id").HasConversion(id => id.Value, value => new BinId(value));
        });
        modelBuilder.Entity<Tray>(e =>
        {
            e.ToTable("trays");
            e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new TrayId(value));
        });
    }
}

public sealed class Bin : IAggregateRoot
{
    public BinId Id { get; private set; }
}

public sealed class Tray : IAggregateRoot
{
    public TrayId Id { get; private set; }
}

/// <summary>A team that keeps an admin: its members on its row, so a change to any of them is a write of the team.</summary>
public sealed class Team : IAggregateRoot
{
    private readonly List<Teammate> _members = [];

    private Team(Guid id, string tenant)
    {
        Id = id;
        Tenant = tenant;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public IReadOnlyList<Teammate> Members => _members;

    public static Team Form(Guid id, string tenant, IEnumerable<Guid> admins)
    {
        var team = new Team(id, tenant);
        team._members.AddRange(admins.Select(a => new Teammate(a, Admin: true)));
        return team;
    }

    public Result<Unit> Demote(Guid member)
    {
        if (!_members.Any(m => m.Id != member && m.Admin))
        {
            return Error.Conflict("team.admin", "A team keeps an admin.");
        }
        var at = _members.FindIndex(m => m.Id == member);
        _members[at] = _members[at] with { Admin = false };
        return Unit.Value;
    }
}

public sealed record Teammate(Guid Id, bool Admin);

internal sealed class TeamsDb(DbContextOptions<TeamsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Team>(e =>
        {
            e.ToTable("teams");
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Ignore(t => t.Members);
            e.ComplexCollection<List<Teammate>, Teammate>("_members", m => m.ToJson("members"));
        });
    }
}

public interface ITeams : IRepository<Team>
{
    void Add(Team team);

    Task<Team> FindAsync(Guid id, CancellationToken ct);
}

[Adapter]
internal sealed class EfTeams(TeamsDb db) : ITeams
{
    public void Add(Team team) => db.Add(team);

    public Task<Team> FindAsync(Guid id, CancellationToken ct) => db.Set<Team>().SingleAsync(t => t.Id == id, ct);
}

[Operation("probe.team_form", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record FormTeam(string Tenant, Guid Id, Guid[] Admins) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class FormTeamHandler(ITeams teams) : IOperationHandler<FormTeam, Unit>
{
    public Task<Result<Unit>> HandleAsync(FormTeam operation, OperationContext context, CancellationToken ct)
    {
        teams.Add(Team.Form(operation.Id, operation.Tenant, operation.Admins));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Demotes a member, held until another has read the same team.</summary>
[Operation("probe.team_demote_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["team.admin"])]
public sealed record DemoteHeld(string Tenant, Guid Team, Guid Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class DemoteHeldHandler(ITeams teams) : IOperationHandler<DemoteHeld, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DemoteHeld operation, OperationContext context, CancellationToken ct)
    {
        var team = await teams.FindAsync(operation.Team, ct);
        await Overlap.MeetAsync(operation.Team, ct);
        return team.Demote(operation.Member);
    }
}

/// <summary>A team's member as an aggregate of its own, the team named by its id.</summary>
public sealed class Seat : IAggregateRoot
{
    private Seat(Guid id, string tenant, Guid team)
    {
        Id = id;
        Tenant = tenant;
        Team = team;
        Admin = true;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Guid Team { get; private set; }

    public bool Admin { get; private set; }

    public static Seat Admit(Guid id, string tenant, Guid team) => new(id, tenant, team);

    public void Demote() => Admin = false;
}

internal sealed class SeatsDb(DbContextOptions<SeatsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Seat>(e =>
        {
            e.ToTable("seats");
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.Tenant).HasColumnName("tenant");
            e.Property(s => s.Team).HasColumnName("team");
            e.Property(s => s.Admin).HasColumnName("admin");
        });
    }
}

public interface ISeats : IRepository<Seat>
{
    void Add(Seat seat);

    Task<Seat> FindAsync(Guid id, CancellationToken ct);

    /// <summary>The rule checked in the adapter: read committed, it sees only what's committed as it asks.</summary>
    Task<bool> AnotherAdminAsync(Guid team, Guid seat, CancellationToken ct);
}

[Adapter]
internal sealed class EfSeats(SeatsDb db) : ISeats
{
    public void Add(Seat seat) => db.Add(seat);

    public Task<Seat> FindAsync(Guid id, CancellationToken ct) => db.Set<Seat>().SingleAsync(s => s.Id == id, ct);

    public Task<bool> AnotherAdminAsync(Guid team, Guid seat, CancellationToken ct) =>
        db.Set<Seat>().AnyAsync(s => s.Team == team && s.Id != seat && s.Admin, ct);
}

[Operation("probe.seat_admins", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record SeatAdmins(string Tenant, Guid Team, Guid[] Seats) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SeatAdminsHandler(ISeats seats) : IOperationHandler<SeatAdmins, Unit>
{
    public Task<Result<Unit>> HandleAsync(SeatAdmins operation, OperationContext context, CancellationToken ct)
    {
        foreach (var seat in operation.Seats)
        {
            seats.Add(Seat.Admit(seat, operation.Tenant, operation.Team));
        }
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Demotes a seat if the team has another admin, held until another has checked the same team.</summary>
[Operation("probe.seat_demote_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["team.admin"])]
public sealed record DemoteSeatHeld(string Tenant, Guid Team, Guid Seat) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class DemoteSeatHeldHandler(ISeats seats) : IOperationHandler<DemoteSeatHeld, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DemoteSeatHeld operation, OperationContext context, CancellationToken ct)
    {
        var seat = await seats.FindAsync(operation.Seat, ct);
        if (!await seats.AnotherAdminAsync(operation.Team, operation.Seat, ct))
        {
            return Error.Conflict("team.admin", "A team keeps an admin.");
        }
        await Overlap.MeetAsync(operation.Team, ct);
        seat.Demote();
        return Unit.Value;
    }
}
