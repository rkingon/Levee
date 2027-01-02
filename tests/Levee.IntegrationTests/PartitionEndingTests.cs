using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A partition ended by its own write declaring it: Levee's rows of it ended, the app's removed or kept as its migrations declare
/// them, a tombstone its key never comes back from, and every unit of work held to it from then on; refused, nothing changed,
/// where it's misused, under a parent, or leaves rows undeclared; and racing every other write of the partition, a nested one
/// included, through the dispatcher as the runtime role.
/// </summary>
public sealed partial class PartitionEndingTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";

    private sealed record Database(string Owner, string App);

    private static Logs Logged { get; } = new();

    /// <summary>The app's tables of an account, each held to its scope, as its migrations would declare them; ada owns acme, bo reads it, cy owns globex.</summary>
    private static string Tables => NotesTable + "\n" + OtherTables;

    private static string NotesTable => $"""
        create table ending_notes (id uuid primary key, account text not null, text text not null);
        {LeveeSchema.Isolation("ending_notes", "account")}
        """;

    private static string OtherTables => $"""
        create table ending_kept (id uuid primary key, account text not null);
        {LeveeSchema.Isolation("ending_kept", "account")}
        {LeveeSchema.KeepAfterEnding("ending_kept", "Invoices are kept seven years for the tax authority.", KeptFor.Days(2555))}
        create table ending_removed (id uuid primary key, account text not null);
        {LeveeSchema.PartitionIsolation("ending_removed", "account")}
        {LeveeSchema.RemoveAtEnding("ending_removed")}
        create table ending_held (id uuid primary key, account text not null, holder text);
        {LeveeSchema.Isolation("ending_held", "account")}
        {LeveeSchema.HolderIsolation("ending_held", "holder")}
        {LeveeSchema.RemoveAtEnding("ending_held")}
        create table ending_plan (account text primary key, plan text not null);
        {LeveeSchema.PartitionReadOnly("ending_plan", "account")}
        {LeveeSchema.RemoveAtEnding("ending_plan")}
        create table ending_addresses (id uuid primary key, account text not null);
        {LeveeSchema.Isolation("ending_addresses", "account")}
        create table ending_profiles (id uuid primary key, account text not null, address uuid not null references ending_addresses (id) on delete restrict);
        {LeveeSchema.Isolation("ending_profiles", "account")}
        {LeveeSchema.RemoveAtEnding("ending_addresses")}
        {LeveeSchema.RemoveAtEnding("ending_profiles")}
        create table ending_stray (id uuid primary key, account text not null);
        {LeveeSchema.Isolation("ending_stray", "account")}
        """;

    private static string Seeded => $"""
        select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true);
        insert into ending_notes values (gen_random_uuid(), '{Acme}', 'one'), (gen_random_uuid(), '{Acme}', 'two'), (gen_random_uuid(), '{Globex}', 'three');
        insert into ending_kept values (gen_random_uuid(), '{Acme}'), (gen_random_uuid(), '{Globex}');
        insert into ending_removed values (gen_random_uuid(), '{Acme}'), (gen_random_uuid(), '{Globex}');
        insert into ending_held values (gen_random_uuid(), '{Acme}', 'agent-1'), (gen_random_uuid(), '{Acme}', 'agent-2'), (gen_random_uuid(), '{Acme}', null),
          (gen_random_uuid(), '{Acme}:test', 'agent-1'), (gen_random_uuid(), '{Globex}', 'agent-1');
        insert into ending_plan values ('{Acme}', 'pro'), ('{Globex}', 'free');
        insert into ending_addresses values ('00000000-0000-0000-0000-00000000000a', '{Acme}'), ('00000000-0000-0000-0000-00000000000b', '{Globex}');
        insert into ending_profiles values (gen_random_uuid(), '{Acme}', '00000000-0000-0000-0000-00000000000a'),
          (gen_random_uuid(), '{Globex}', '00000000-0000-0000-0000-00000000000b');
        """;

    private async Task<Database> DatabaseAsync()
    {
        var name = $"ending_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, Tables + "\n" + LeveeSchema.Grants("app") + "\n" + Seeded);
        await MembersAsync(owner);
        return new(owner, app);
    }

    private static async Task MembersAsync(string owner)
    {
        foreach (var (partition, subject, role) in new[] { (Acme, "ada", "owner"), (Acme, "bo", "reader"), (Globex, "cy", "owner") })
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await LeveeOwner.GrantMembershipAsync(transaction, partition, subject, [role], Ct);
            await transaction.CommitAsync(Ct);
        }
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>What's left of a partition, as the owner reads it across every scope: its members, its tombstone, and the app's rows of it table by table.</summary>
    private static async Task<string> LeftAsync(Database db, string partition)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true)", connection, transaction))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand($"""
            select concat_ws(' ',
              'members=' || (select count(*) from levee_membership where partition = '{partition}'),
              'ended=' || (select count(*) from levee_partition_ended where partition = '{partition}'),
              'notes=' || (select count(*) from ending_notes where account = '{partition}'),
              'kept=' || (select count(*) from ending_kept where account = '{partition}'),
              'removed=' || (select count(*) from ending_removed where account = '{partition}'),
              'held=' || (select count(*) from ending_held where account = '{partition}' or account like '{partition}:%'),
              'plan=' || (select count(*) from ending_plan where account = '{partition}'),
              'profiles=' || (select count(*) from ending_profiles where account = '{partition}'),
              'addresses=' || (select count(*) from ending_addresses where account = '{partition}'))
            """, connection, transaction);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static IHost Build(Database db, ILoggerProvider? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(logs ?? Logged);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "ending.close", "ending.write", "ending.read", "ending.open")
            .Role("reader", "ending.read")));
        builder.Services.AddDbContext<EndingDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<EndingDb>();
        builder.Services.AddSingleton<IAccessPolicy, EndingAccess>();
        return builder.Build();
    }

    private static Dispatcher DispatcherOf(IHost host) => host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_partitions_own_write_ends_it_with_levees_rows_and_the_apps_as_declared()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            insert into levee_tenant_role (id, partition, name, access) values (gen_random_uuid(), '{Acme}', 'auditor', array['ending.read']), (gen_random_uuid(), '{Globex}', 'auditor', array['ending.read']);
            insert into levee_partition_claim (parent, kind, key, partition) values ('org', 'route', 'r-acme', '{Acme}'), ('org', 'route', 'r-globex', '{Globex}');
            insert into levee_oauth_grant (scope, provider, connection, consent, generation, state, access_token, refresh_token)
              values ('{Acme}', 'bank', 'public.ending_notes/a/1', 3, 3, 'connected', '\x01', '\x02'), ('{Acme}:test', 'bank', 'public.ending_notes/a/2', 1, 1, 'connected', '\x01', '\x02'),
                     ('{Globex}', 'bank', 'public.ending_notes/g/1', 1, 1, 'connected', '\x01', '\x02');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
        Assert.Equal("members=1 ended=0 notes=1 kept=1 removed=1 held=1 plan=1 profiles=1 addresses=1", await LeftAsync(db, Globex));
        Assert.Equal("ada:true", await ScalarAsync(db, $"select ended_by || ':' || finished from levee_partition_ended where partition = '{Acme}'"));
        Assert.Equal("2555 days:Invoices are kept seven years for the tax authority.", await ScalarAsync(db,
            "select kept_for::text || ':' || reason from levee_partition_disposition where name = 'public.ending_kept'"));
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(coalesce(partition, parent), ',') from levee_tenant_role"));
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(partition, ',') from levee_partition_claim"));
        // Every grant homed at the partition, a subscope's too, retired as a row's removal retires it: its tokens gone, its consent moved on.
        Assert.Equal("public.ending_notes/a/1:4:none:true,public.ending_notes/a/2:2:none:true,public.ending_notes/g/1:1:connected:false", await ScalarAsync(db, """
            select string_agg(connection || ':' || generation || ':' || state || ':' || (access_token is null and refresh_token is null), ',' order by connection) from levee_oauth_grant
            """));
        Assert.Equal(1L, await ScalarAsync(db, $"select count(*) from levee_audit where operation = 'ending.close' and scope = '{Acme}' and subject = 'ada'"));
    }

    [Fact]
    public async Task Once_ended_nothing_in_the_partition_is_read_written_founded_or_granted_again()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var client = new Integration("tool-client", Acme, new HashSet<string> { "ending.read" });
        var readBefore = await dispatcher.SendAsync(new EndingNotes(Acme), client, Ct);

        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var read = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        var readTest = await dispatcher.SendAsync(new EndingNotes($"{Acme}:test"), new Person("ada"), Ct);
        var readByClient = await dispatcher.SendAsync(new EndingNotes(Acme), client, Ct);
        var written = await dispatcher.SendAsync(new AddEndingNote(Acme, "after"), new Person("ada"), Ct);
        var founded = await dispatcher.SendAsync(new OpenEndingAccount(Acme), new Person("ada"), Ct);
        var again = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var elsewhere = await dispatcher.SendAsync(new EndingNotes(Globex), new Person("cy"), Ct);
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var seeded = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeOwner.GrantMembershipAsync(transaction, Acme, "ada", ["owner"], Ct));

        Assert.Equal(2L, readBefore.Value);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.All(new[] { read, readTest, readByClient }, r => Assert.Equal(LeveeErrors.PartitionEnded, r.Error?.Code));
        Assert.Equal(ErrorKind.Forbidden, read.Error?.Kind);
        Assert.Equal(LeveeErrors.PartitionEnded, written.Error?.Code);
        Assert.Equal(LeveeErrors.PartitionEnded, founded.Error?.Code);
        Assert.Equal(LeveeErrors.PartitionEnded, again.Error?.Code);
        Assert.Equal(1L, elsewhere.Value);
        Assert.Equal(PostgresChecks.OwnerPartitionEnded.Format(Acme), seeded.Message);
    }

    /// <summary>
    /// The fence's refusal of an ended partition is an answer, not a failed statement: no query of EF's logged as failing, for a
    /// pinned read, a write, a client's read or the ending again. A refusal the database raises elsewhere still is.
    /// </summary>
    [Fact]
    public async Task The_fences_refusal_of_an_ended_partition_logs_no_failed_query_and_a_raised_one_still_does()
    {
        var db = await DatabaseAsync();
        using var logs = new LevelledLogs();
        using var host = Build(db, logs);
        var dispatcher = DispatcherOf(host);
        var client = new Integration("tool-client", Acme, new HashSet<string> { "ending.read" });
        Assert.True((await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct)).IsSuccess);

        var read = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("bo"), Ct);
        var written = await dispatcher.SendAsync(new AddEndingNote(Acme, "after"), new Person("bo"), Ct);
        var readByClient = await dispatcher.SendAsync(new EndingNotes(Acme), client, Ct);
        var again = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var quiet = logs.Entries.Where(EfError).ToList();
        var granted = await dispatcher.SendAsync(new CloseAccount(Globex, GrantAfter: "zed"), new Person("cy"), Ct);

        Assert.All(new[] { read.Error, written.Error, readByClient.Error, again.Error, granted.Error }, e => Assert.Equal(LeveeErrors.PartitionEnded, e?.Code));
        Assert.Empty(quiet);
        Assert.Contains(logs.Entries, e => EfError(e) && e.Exception is PostgresException { SqlState: LeveeSchema.PartitionEndedState });
    }

    private static bool EfError((string Category, LogLevel Level, string Message, Exception? Exception) e) =>
        e.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) && e.Level >= LogLevel.Error;

    [Fact]
    public async Task The_write_that_ends_a_partition_grants_nothing_after_and_rolls_back_whole()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);

        var granted = await DispatcherOf(host).SendAsync(new CloseAccount(Acme, GrantAfter: "zed"), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.PartitionEnded, granted.Error?.Code);
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }

    [Fact]
    public async Task An_ending_is_refused_from_any_write_but_the_partitions_own_declaring_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var undeclared = await dispatcher.SendAsync(new CloseUndeclared(Acme), new Person("ada"), Ct);
        var subscope = await dispatcher.SendAsync(new CloseMisused($"{Acme}:test"), new Person("ada"), Ct);
        var held = await dispatcher.SendAsync(new CloseMisused(Acme), new Integration("agent-key", Acme, new HashSet<string> { "ending.close" }, "agent-1"), Ct);
        var sent = await dispatcher.SendAsync(new SendsClose(Acme), new Person("ada"), Ct);
        var sends = await dispatcher.SendAsync(new CloseSends(Acme), new Person("ada"), Ct);

        Assert.Equal(MembershipChecks.EndUndeclared.Format("ending.close_undeclared"), undeclared.Value);
        Assert.Equal(MembershipChecks.EndOutsidePartition.Format("ending.close_misused", $"{Acme}:test, a subscope of {Acme}", $", {Acme}"), subscope.Value);
        Assert.Equal(MembershipChecks.EndByHeld.Format("ending.close_misused", nameof(Integration), "holding the holder agent-1"), held.Value);
        Assert.Equal(LeveeErrors.Internal, sent.Value);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == MembershipChecks.EndSent.Format("ending.close", "ending.sends_close"));
        Assert.Equal(LeveeErrors.Internal, sends.Error?.Message);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == MembershipChecks.EndingSends.Format("ending.close_sends", "ending.note"));
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }

    [Fact]
    public async Task Rows_left_undeclared_fail_the_ending_named_in_the_log_and_never_to_the_caller()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var notesLeft = await dispatcher.SendAsync(new CloseAccount(Acme, DeleteNotes: false), new Person("ada"), Ct);
        // Another account's profile referencing this one's address: removing the address would take a row that isn't the partition's.
        await OwnerAsync(db.Owner, $"""
            select set_config('levee.platform', 'on', true);
            insert into ending_profiles values (gen_random_uuid(), '{Globex}', '00000000-0000-0000-0000-00000000000a');
            """);
        var referenced = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, notesLeft.Error?.Code);
        Assert.DoesNotContain("ending_notes", notesLeft.Error?.Message, StringComparison.Ordinal);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_notes (undeclared, and it still holds rows of the partition)"));
        Assert.Equal(LeveeErrors.Internal, referenced.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_addresses (declared removed, and rows of another table, or of another partition, still reference its rows)"));
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }

    /// <summary>
    /// A table declared removed whose rows are inherited by another, and another partition's row referencing the inheriting one's
    /// with a cascade: nothing is removed through the cascade, and the ending refuses.
    /// </summary>
    [Fact]
    public async Task A_row_another_partition_references_through_an_inheriting_table_holds_the_ending()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_base (id uuid primary key, account text not null);
            {LeveeSchema.Isolation("ending_base", "account")}
            create table ending_sub () inherits (ending_base);
            alter table ending_sub add primary key (id);
            {LeveeSchema.Isolation("ending_sub", "account")}
            create table ending_refs (id uuid primary key, account text not null, sub uuid references ending_sub (id) on delete cascade);
            {LeveeSchema.Isolation("ending_refs", "account")}
            {LeveeSchema.RemoveAtEnding("ending_base")}
            {LeveeSchema.RemoveAtEnding("ending_sub")}
            {LeveeSchema.KeepAfterEnding("ending_refs", "Another account's records.", KeptFor.Ever)}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_sub values ('00000000-0000-0000-0000-0000000000d1', '{Acme}');
            insert into ending_refs values (gen_random_uuid(), '{Globex}', '00000000-0000-0000-0000-0000000000d1');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Equal(1L, await ScalarAsync(db, "select count(*) from ending_refs"));
        Assert.Equal(1L, await ScalarAsync(db, "select count(*) from ending_sub"));
    }

    /// <summary>
    /// An aggregate's tables held by Levee's triggers (HoldAggregates), declared removed: its children go before their root,
    /// each root's version moving as its rows go, past the triggers that hold a versioned write to one aggregate.
    /// </summary>
    [Fact]
    public async Task An_aggregate_held_by_its_triggers_is_removed_children_first()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {LeveeSchema.RemoveAtEnding(Sample.Adapters.SampleDbContext.TeamsTable)}
            {LeveeSchema.RemoveAtEnding(Sample.Adapters.SampleDbContext.MembersTable)}
            select set_config('levee.platform', 'on', true);
            insert into teams values ('00000000-0000-0000-0000-0000000000e1', '{Acme}', 'core'), ('00000000-0000-0000-0000-0000000000e2', '{Globex}', 'core');
            insert into team_members (id, team_id, tenant, email, rank) values
              (gen_random_uuid(), '00000000-0000-0000-0000-0000000000e1', '{Acme}', 'ada@example.test', 'lead'),
              (gen_random_uuid(), '00000000-0000-0000-0000-0000000000e2', '{Globex}', 'cy@example.test', 'lead');
            """);
        Assert.NotEqual(0L, await ScalarAsync(db, "select count(*) from pg_trigger where tgrelid = 'team_members'::regclass and tgname like 'levee_aggregate_part_%'"));
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("globex,globex", await ScalarAsync(db, "select (select string_agg(tenant, ',') from teams) || ',' || (select string_agg(tenant, ',') from team_members)"));
    }

    [Fact]
    public async Task A_table_is_declared_only_where_a_partition_can_have_rows_and_kept_only_for_a_reason()
    {
        var db = await DatabaseAsync();

        var shared = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, $"""
            create table ending_shared (id uuid primary key);
            {LeveeSchema.Shared("ending_shared")}
            {LeveeSchema.RemoveAtEnding("ending_shared")}
            """));
        var own = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, LeveeSchema.RemoveAtEnding("levee_membership")));
        var reasonless = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner,
            "select levee_partition_disposition_declare('ending_stray', 'kept', ' ', null)"));
        Assert.Throws<ArgumentException>(() => LeveeSchema.KeepAfterEnding("ending_stray", " ", KeptFor.Ever));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeptFor.Days(0));
        // Declared again, a table's rows become what it now says: kept for ever, a period said to be none.
        await OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("ending_removed", "Statements the person asked to keep.", KeptFor.Ever));

        Assert.Contains("isn't held to a scope", shared.MessageText, StringComparison.Ordinal);
        Assert.Contains("is Levee's own", own.MessageText, StringComparison.Ordinal);
        Assert.Contains("says no reason why", reasonless.MessageText, StringComparison.Ordinal);
        Assert.Equal("kept::Statements the person asked to keep.", await ScalarAsync(db,
            "select disposition || ':' || coalesce(kept_for::text, '') || ':' || reason from levee_partition_disposition where name = 'public.ending_removed'"));
    }

    [Fact]
    public async Task A_table_renamed_since_its_declaration_is_undeclared_and_holds_the_ending()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, "alter table ending_kept rename to ending_kept_renamed");
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_kept_renamed (undeclared, and it still holds rows of the partition)"));
    }

    [Fact]
    public async Task A_partition_under_a_parent_isnt_ended_and_an_ended_one_is_never_mapped_again()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_projects (id text primary key, organization text not null);
            {LeveeSchema.Shared("ending_projects")}
            {LeveeSchema.ScopeParents("ending_projects", "id", "organization")}
            select set_config('levee.platform', 'on', true);
            insert into ending_projects values ('{Acme}', 'org-1');
            {LeveeSchema.Grants("app")}
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var held = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var heldLeft = await LeftAsync(db, Acme);
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); delete from ending_projects where id = '{Acme}'");
        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var mapped = await Assert.ThrowsAsync<PostgresException>(() => RuntimeAsync(db, $"""
            select set_config('levee.platform', 'on', true);
            insert into ending_projects values ('{Acme}', 'org-2');
            """));

        Assert.Equal(LeveeErrors.PartitionHeld, held.Error?.Code);
        Assert.Equal(ErrorKind.Conflict, held.Error?.Kind);
        Assert.Equal($"The partition {Acme} is under the parent org-1, whose partition it is, so nothing was ended. Fix: end it once it's under no parent: "
            + "the platform's write removes or moves its row (the table its declared parent column is in) first, and commits.", held.Error?.Message);
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", heldLeft);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(LeveeSchema.PartitionEndedState, mapped.SqlState);
    }

    [Fact]
    public async Task A_module_keeping_rows_refuses_the_ending_as_held_or_as_installed_before_it_ends_them()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, """
            create or replace function levee_partition_end_webhooks(p_partition text) returns void language plpgsql security definer set search_path = public, pg_temp
              as $$ begin
                delete from levee_membership where partition = p_partition;
                raise exception using errcode = 'LVP04', message = 'still has 1 credential receipt open for a client at it', hint = 'Fix: cancel it first.';
              end $$;
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var held = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var heldLeft = await LeftAsync(db, Acme);
        await OwnerAsync(db.Owner, "drop function levee_partition_end_webhooks(text)");
        var stale = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.PartitionHeld, held.Error?.Code);
        Assert.Equal($"The partition {Acme} still has 1 credential receipt open for a client at it, so nothing was ended. Fix: cancel it first.", held.Error?.Message);
        // The module's own change, and core's before it, taken back with the refusal.
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", heldLeft);
        Assert.Equal(LeveeErrors.Internal, stale.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception is PostgresException { SqlState: "0A000" } pg
            && pg.MessageText.StartsWith($"Levee's module webhooks keeps rows of the partition {Acme}", StringComparison.Ordinal)
            && pg.Hint!.StartsWith("Fix: as the schema's owner, run this release's LeveeSchema.Modules with webhooks", StringComparison.Ordinal));
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }

    /// <summary>Identity and Events keep no partition's rows: installed, with no module that does, they never hold an ending up.</summary>
    [Fact]
    public async Task A_partition_is_ended_with_identity_and_events_installed()
    {
        var modules = LeveeComposition.Modules.Where(m => m.Name is "identity" or "events").ToList();
        Assert.Equal(["events", "identity"], modules.Select(m => m.Name).Order(StringComparer.Ordinal));
        var name = $"ending_modules_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var db = new Database(owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        await OwnerAsync(owner, LeveeSchema.Sql + "\n" + OxbowSql.Sql + "\n" + LeveeSchema.Modules(modules) + "\n" + Tables + "\n" + LeveeSchema.Grants("app") + "\n" + Seeded);
        await MembersAsync(owner);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    /// <summary>As the runtime role, in a transaction of its own.</summary>
    private static async Task RuntimeAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }
}
