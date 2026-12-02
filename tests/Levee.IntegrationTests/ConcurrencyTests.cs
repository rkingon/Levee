using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed partial class ConcurrencyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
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
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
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
        Assert.IsAssignableFrom<DbUpdateConcurrencyException>(await LoadAsync(version - 1));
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
}
