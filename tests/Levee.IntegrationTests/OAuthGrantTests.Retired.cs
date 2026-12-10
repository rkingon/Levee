using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A grant its row no longer names, retired by the trigger the owner's HoldAggregates installs, in the transaction that
/// removed or regranted the row: whatever made the change, a handle loaded before it commits consents to nothing and sends nothing.
/// </summary>
public sealed partial class OAuthGrantTests
{
    private const string Retiring = "oauth_retiring";

    private const string RetiringChild = "oauth_retiring_child";

    private const string RetiringParts = "oauth_retiring_parts";

    private async Task RetiringTablesAsync()
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{Retiring}'") > 0)
        {
            return;
        }
        // A before trigger that gives the row another grant on an update of another column: the retirement still sees it.
        await postgres.ExecuteAsync($"""
            create table {Retiring} (id uuid primary key, tenant text not null, grant_id uuid, note text);
            {LeveeSchema.Isolation(Retiring, "tenant")}
            create table {RetiringChild} (id uuid primary key, parent uuid not null references {Retiring} on delete cascade, tenant text not null, grant_id uuid);
            {LeveeSchema.Isolation(RetiringChild, "tenant")}
            grant select, insert, update, delete on {Retiring}, {RetiringChild} to app;
            create function oauth_retiring_regrant() returns trigger language plpgsql as $$
              begin
                if new.note = 'regrant' then
                  new.grant_id := gen_random_uuid();
                end if;
                return new;
              end $$;
            create trigger oauth_retiring_regrant before update on {Retiring} for each row execute function oauth_retiring_regrant();
            {new AggregateHold($"\"{Retiring}\"", LeveeSchema.GrantRetireTrigger, ["id", "grant_id"]).Sql("public")}
            {new AggregateHold($"\"{RetiringChild}\"", LeveeSchema.GrantRetireTrigger, ["id", "grant_id"]).Sql("public")}
            create table {RetiringParts} (id uuid primary key, tenant text not null, grant_id uuid) partition by hash (id);
            create table {RetiringParts}_0 partition of {RetiringParts} for values with (modulus 2, remainder 0);
            create table {RetiringParts}_1 partition of {RetiringParts} for values with (modulus 2, remainder 1);
            {LeveeSchema.Isolation(RetiringParts, "tenant")}
            grant select, insert, update, delete on {RetiringParts} to app;
            {new AggregateHold($"\"{RetiringParts}\"", LeveeSchema.GrantRetireTrigger, ["id", "grant_id"]).Sql("public")}
            """);
    }

    private static string Begin(string scope, string table, Guid id, Guid grant, string code) =>
        $"select coalesce(c.turn::text, 'none') || '/' || coalesce(c.home, 'none') from levee_oauth_consent_begin('{scope}', 'acme_files', 'public', '{table}', "
        + $"'{id}', '{grant}', sha256(convert_to('{code}', 'UTF8'))) c";

    private static string End(string scope, string table, Guid id, Guid grant, long turn) =>
        $"select levee_oauth_consent_end('{scope}', 'acme_files', 'public', '{table}', '{id}', '{grant}', {turn}, 'access'::bytea, interval '1 hour', 'refresh'::bytea)";

    private static string Ask(string scope, string table, Guid id, Guid grant, long? generation = null) =>
        $"select d.verdict::text from levee_oauth_grant_decide('{scope}', 'acme_files', 'public', '{table}', '{id}', '{grant}', 'send', "
        + $"{(generation is { } g ? g.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")}, null, null, null, null, null, null, interval '1 minute', interval '1 minute') d";

    private static string Disconnect(string scope, string table, Guid id, Guid grant) =>
        $"select levee_oauth_disconnect('{scope}', 'acme_files', 'public', '{table}', '{id}', '{grant}')::text";

    /// <summary>A row of <paramref name="table"/> made in a tenant of its own and consented to: what's sent with it, and its consent's generation.</summary>
    private async Task<(string Tenant, Guid Id, Guid Grant, long Generation)> ConsentedRowAsync(string table = Retiring, Guid? parent = null, string? tenant = null)
    {
        tenant ??= $"t{Guid.CreateVersion7():N}";
        var (id, grant) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, table == RetiringChild
            ? $"insert into {RetiringChild} (id, parent, tenant, grant_id) values ('{id}', '{parent}', '{tenant}', '{grant}')"
            : $"insert into {table} (id, tenant, grant_id) values ('{id}', '{tenant}', '{grant}')");
        var begun = (string)(await AsAppAsync(Begin(tenant, table, id, grant, $"code-{Guid.CreateVersion7():N}"), tenant)).Answer!;
        var turn = long.Parse(begun.Split('/')[0], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(true, (await AsAppAsync(End(tenant, table, id, grant, turn), tenant)).Answer);
        Assert.Equal("send", (await AsAppAsync(Ask(tenant, table, id, grant), tenant)).Answer);
        return (tenant, id, grant, turn);
    }

    private async Task AppAsync(string scope, string sql)
    {
        var (_, refused) = await AsAppAsync(sql, scope);
        Assert.Null(refused);
    }

    /// <summary>What a stale handle of the row's grant finds once the change committed: nothing to consent to, nothing to send.</summary>
    private async Task AssertRetiredAsync(string tenant, string table, Guid id, Guid grant, long generation)
    {
        Assert.Equal("required", (await AsAppAsync(Ask(tenant, table, id, grant), tenant)).Answer);
        Assert.Equal("superseded", (await AsAppAsync(Ask(tenant, table, id, grant, generation), tenant)).Answer);
        var code = $"code-{Guid.CreateVersion7():N}";
        Assert.Equal("none/none", (await AsAppAsync(Begin(tenant, table, id, grant, code), tenant)).Answer);
        // Spent all the same: the same code takes no turn on a grant still live.
        var (other, otherId, otherGrant, _) = await ConsentedRowAsync();
        Assert.StartsWith("none/", (string)(await AsAppAsync(Begin(other, Retiring, otherId, otherGrant, code), other)).Answer!, StringComparison.Ordinal);
        Assert.NotEqual("none/none", (await AsAppAsync(Begin(other, Retiring, otherId, otherGrant, $"code-{Guid.CreateVersion7():N}"), other)).Answer);
        // A consent begun before the change keeps nothing after it, and a delayed disconnect doesn't make it consentable again.
        Assert.Equal(false, (await AsAppAsync(End(tenant, table, id, grant, generation + 1), tenant)).Answer);
        Assert.Null((await AsAppAsync(Disconnect(tenant, table, id, grant), tenant)).Refused);
        Assert.Equal("none/none", (await AsAppAsync(Begin(tenant, table, id, grant, $"code-{Guid.CreateVersion7():N}"), tenant)).Answer);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_oauth_grant where connection like $1 and (access_token is not null or refresh_token is not null)",
            $"public.{table}/{id}/{grant}"));
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("regrant")]
    [InlineData("regrant by a before trigger")]
    [InlineData("rekey")]
    public async Task A_grant_its_row_no_longer_names_is_retired_whatever_changed_the_row(string change)
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, id, grant, generation) = await ConsentedRowAsync();

        await AppAsync(tenant, change switch
        {
            "delete" => $"delete from {Retiring} where id = '{id}'",
            "regrant" => $"update {Retiring} set grant_id = gen_random_uuid() where id = '{id}'",
            "regrant by a before trigger" => $"update {Retiring} set note = 'regrant' where id = '{id}'",
            _ => $"update {Retiring} set id = gen_random_uuid() where id = '{id}'",
        });

        await AssertRetiredAsync(tenant, Retiring, id, grant, generation);
    }

    [Fact]
    public async Task A_grant_on_a_child_row_removed_by_its_parents_cascade_is_retired()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, parent, _, _) = await ConsentedRowAsync();
        var (_, child, grant, generation) = await ConsentedRowAsync(RetiringChild, parent, tenant);

        await AppAsync(tenant, $"delete from {Retiring} where id = '{parent}'");

        await AssertRetiredAsync(tenant, RetiringChild, child, grant, generation);
    }

    [Fact]
    public async Task A_grant_on_a_partitioned_table_is_retired_by_the_table_the_model_maps_not_its_partition()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, id, grant, generation) = await ConsentedRowAsync(RetiringParts);

        await AppAsync(tenant, $"delete from {RetiringParts} where id = '{id}'");

        await AssertRetiredAsync(tenant, RetiringParts, id, grant, generation);
    }

    [Fact]
    public async Task A_writer_asked_from_a_snapshot_taken_before_a_retirement_is_refused()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, id, grant, _) = await ConsentedRowAsync();
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        await using var command = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true); {Ask(tenant, Retiring, id, grant)}", app, tx);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(Ct));

        Assert.Equal(LeveeSchema.GrantSnapshotState, refused.SqlState);
    }

    [Fact]
    public async Task A_consent_begun_while_its_rows_removal_is_in_flight_keeps_nothing_once_the_removal_commits()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var (id, grant) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, $"insert into {Retiring} (id, tenant, grant_id) values ('{id}', '{tenant}', '{grant}')");
        await using var remover = new NpgsqlConnection(postgres.App);
        await remover.OpenAsync(Ct);
        await using var removal = await remover.BeginTransactionAsync(Ct);
        await using (var removing = new NpgsqlCommand(
            $"select set_config('levee.scope', '{tenant}', true); delete from {Retiring} where id = '{id}'", remover, removal))
        {
            await removing.ExecuteNonQueryAsync(Ct);
        }

        // Never consented to, so no ledger row for the removal to hold: the consent's begin runs before the removal commits.
        var begun = (string)(await AsAppAsync(Begin(tenant, Retiring, id, grant, $"code-{Guid.CreateVersion7():N}"), tenant)).Answer!;
        await removal.CommitAsync(Ct);

        Assert.NotEqual("none/none", begun);
        var turn = long.Parse(begun.Split('/')[0], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(false, (await AsAppAsync(End(tenant, Retiring, id, grant, turn), tenant)).Answer);
        Assert.Equal("superseded", (await AsAppAsync(Ask(tenant, Retiring, id, grant, turn), tenant)).Answer);
        Assert.Equal("required", (await AsAppAsync(Ask(tenant, Retiring, id, grant), tenant)).Answer);
    }

    [Fact]
    public async Task A_removal_rolled_back_retires_nothing()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, id, grant, _) = await ConsentedRowAsync();
        await using var remover = new NpgsqlConnection(postgres.App);
        await remover.OpenAsync(Ct);
        await using (var removal = await remover.BeginTransactionAsync(Ct))
        {
            await using var removing = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true); delete from {Retiring} where id = '{id}'", remover, removal);
            await removing.ExecuteNonQueryAsync(Ct);
            await removal.RollbackAsync(Ct);
        }

        Assert.Equal("send", (await AsAppAsync(Ask(tenant, Retiring, id, grant), tenant)).Answer);
    }

    [Fact]
    public async Task A_grant_never_consented_to_is_retired_with_its_row_and_its_stale_handle_takes_no_turn()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var (id, grant) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, $"insert into {Retiring} (id, tenant, grant_id) values ('{id}', '{tenant}', '{grant}')");

        await AppAsync(tenant, $"delete from {Retiring} where id = '{id}'");

        Assert.Equal("none/none", (await AsAppAsync(Begin(tenant, Retiring, id, grant, $"code-{Guid.CreateVersion7():N}"), tenant)).Answer);
        Assert.Equal("required", (await AsAppAsync(Ask(tenant, Retiring, id, grant), tenant)).Answer);
    }

    [Fact]
    public async Task A_change_that_leaves_the_rows_grant_retires_nothing()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, id, grant, _) = await ConsentedRowAsync();

        await AppAsync(tenant, $"update {Retiring} set note = 'renamed' where id = '{id}'");
        Assert.Null((await AsAppAsync(Disconnect(tenant, Retiring, id, grant), tenant)).Refused);
        var begun = (string)(await AsAppAsync(Begin(tenant, Retiring, id, grant, $"code-{Guid.CreateVersion7():N}"), tenant)).Answer!;
        Assert.True((bool)(await AsAppAsync(End(tenant, Retiring, id, grant, long.Parse(begun.Split('/')[0], System.Globalization.CultureInfo.InvariantCulture)), tenant)).Answer!);

        Assert.Equal("send", (await AsAppAsync(Ask(tenant, Retiring, id, grant), tenant)).Answer);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_oauth_grant_retired where connection like $1", $"public.{Retiring}/{id}/%"));
    }

    [Fact]
    public async Task A_send_waiting_on_the_grant_as_its_row_is_removed_sends_nothing_once_the_removal_commits()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        var (tenant, id, grant, generation) = await ConsentedRowAsync();
        await using var remover = new NpgsqlConnection(postgres.App);
        await remover.OpenAsync(Ct);
        await using var removal = await remover.BeginTransactionAsync(Ct);
        await using (var removing = new NpgsqlCommand(
            $"select set_config('levee.scope', '{tenant}', true); delete from {Retiring} where id = '{id}'", remover, removal))
        {
            await removing.ExecuteNonQueryAsync(Ct);
        }

        // The removal holds the grant's ledger row: the send waits on it, then answers as of its commit.
        var waiting = AsAppAsync(Ask(tenant, Retiring, id, grant, generation), tenant);
        await StepHosts.EventuallyAsync(async () => await postgres.CountAsync(
            "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and query like '%levee_oauth_grant_decide%' and query like $1", $"%{id}%") == 1);
        await removal.CommitAsync(Ct);

        Assert.Equal("superseded", (await waiting).Answer);
    }

    [Fact]
    public async Task A_host_whose_grant_table_lacks_the_retiring_trigger_doesnt_start()
    {
        await TablesAsync();
        await RetiringTablesAsync();
        await postgres.ExecuteAsync($"drop trigger {LeveeSchema.GrantRetireTrigger} on {Retiring}");
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<RetiringDb>(o => o.UseNpgsql(postgres.App));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<RetiringDb>();
            builder.Services.AddLeveeOxbow(postgres.JobsSource);
            using var host = builder.Build();
            await using var scope = host.Services.CreateAsyncScope();

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct));

            Assert.Contains($"{Retiring} ({LeveeSchema.GrantRetireTrigger})", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync(new AggregateHold($"\"{Retiring}\"", LeveeSchema.GrantRetireTrigger, ["id", "grant_id"]).Sql("public"));
        }
    }
}

/// <summary>A connection kept on <c>oauth_retiring</c>, its grant a column of its own.</summary>
public sealed class RetiringLink : IAggregateRoot
{
    private RetiringLink(Guid id, string tenant, OAuthGrant grant)
    {
        Id = id;
        Tenant = tenant;
        Grant = grant;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public string? Note { get; private set; }
}

internal sealed class RetiringDb(DbContextOptions<RetiringDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RetiringLink>(e =>
        {
            e.ToTable("oauth_retiring");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Grant).HasColumnName("grant_id");
            e.Property(c => c.Note).HasColumnName("note");
        });
    }
}
