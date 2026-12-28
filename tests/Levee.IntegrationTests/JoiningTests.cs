using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Invitations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A person joining a partition as their write's unit of work opens: founding one no one holds, or accepting an invitation to
/// one of their verified addresses; and the invitations themselves. As the runtime role, never the owner.
/// </summary>
public sealed partial class JoiningTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";

    private sealed record Database(string Owner, string App);

    /// <summary>Workspaces' notes held to each workspace's partition; ada owns acme, where there are two notes.</summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"joining_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table member_notes (id uuid primary key, workspace text not null, text text not null);
            {LeveeSchema.PartitionIsolation("member_notes", "workspace")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into member_notes values (gen_random_uuid(), '{Acme}', 'one'), (gen_random_uuid(), '{Acme}', 'two');
            """);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, Acme, "ada", ["owner"], Ct);
        await transaction.CommitAsync(Ct);
        return new(owner, app);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> OwnerScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<string> MembersAsync(Database db, string partition) =>
        (string)(await OwnerScalarAsync(db, $"select coalesce(string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject), '') from levee_membership where partition = '{partition}'"))!;

    private static async Task<long> NotesAsync(Database db, string workspace) =>
        (long)(await OwnerScalarAsync(db, $"select count(*) from member_notes where workspace = '{workspace}'"))!;

    internal static Logs Logged { get; } = new();

    private static IHost Build(Database db, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(Logged);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "member.read", "member.write", "member.admin")
            .Role("writer", "member.read", "member.write")
            .Role("inviter", "member.read", "member.admin")
            .Role("reader", "member.read")));
        builder.Services.AddDbContext<MembershipDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<MembershipDb>();
        builder.Services.AddSingleton<IAccessPolicy, JoiningAccess>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}";

    [Fact]
    public async Task A_person_founds_a_partition_as_its_owner_in_the_same_transaction_as_its_first_write()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (initech, ada) = (Unique("initech"), new Person(Unique("ada")));

        var failed = await dispatcher.SendAsync(new FoundWorkspace(initech, "first", Fail: true), ada, Ct);
        var afterFailure = (await MembersAsync(db, initech), await NotesAsync(db, initech));
        var founded = await dispatcher.SendAsync(new FoundWorkspace(initech, "first"), ada, Ct);
        var writes = await dispatcher.SendAsync(new AddMemberNote(initech, "second"), ada, Ct);

        Assert.Equal("probe.failed", failed.Error?.Code);
        Assert.Equal(("", 0L), afterFailure);
        Assert.Equal(new MemberSeen(1, "owner"), founded.Value);
        Assert.True(writes.IsSuccess, writes.Error?.Message);
        Assert.Equal($"{ada.Subject}:owner", await MembersAsync(db, initech));
        Assert.Equal(2L, await NotesAsync(db, initech));
    }

    [Fact]
    public async Task A_partition_with_a_member_or_a_write_is_taken()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var seeded = Unique("seeded");
        // Written in by the platform, with no member yet: what's there isn't a founder's to take.
        Assert.True((await dispatcher.SendAsync(new AddMemberNote(seeded, "seed"), new SystemPrincipal("seeding"), Ct)).IsSuccess);

        var byStranger = await dispatcher.SendAsync(new FoundWorkspace(Acme, "mine now"), new Person("zed"), Ct);
        var byOwner = await dispatcher.SendAsync(new FoundWorkspace(Acme, "again"), new Person("ada"), Ct);
        var written = await dispatcher.SendAsync(new FoundWorkspace(seeded, "mine now"), new Person("zed"), Ct);

        Assert.Equal([LeveeErrors.Taken, LeveeErrors.Taken, LeveeErrors.Taken], new[] { byStranger.Error, byOwner.Error, written.Error }.Select(e => e?.Code));
        Assert.Equal("ada:owner", await MembersAsync(db, Acme));
        Assert.Equal("", await MembersAsync(db, seeded));
        Assert.Equal(2L, await NotesAsync(db, Acme));
    }

    [Fact]
    public async Task A_partition_anything_was_ever_written_in_is_taken()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (platform, before, moded, varying, billed, marked, typed) = (Unique("platform"), Unique("before"), Unique("moded"), Unique("varying"), Unique("billed"), Unique("marked"),
            Unique("typed"));
        await OwnerAsync(db.Owner, $"""
            create table mode_notes (id uuid primary key, scope text not null);
            {LeveeSchema.Isolation("mode_notes", "scope")}
            create table varying_notes (id uuid primary key, scope varchar(200) not null);
            {LeveeSchema.Isolation("varying_notes", "scope")}
            create table typed_notes (id uuid primary key, tenant uuid not null);
            {LeveeSchema.Isolation("typed_notes", "tenant")}
            """);
        // The platform's write across every workspace: audited with no scope, so it counts no generation of the workspace.
        Assert.True((await dispatcher.SendAsync(new SeedAcross(platform, "seeded"), new SystemPrincipal("seeding"), Ct)).IsSuccess);
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_audit where operation = 'joining.seed_across' and scope is null"));
        // An audited write from before generations were counted.
        await OwnerAsync(db.Owner, $"""
            insert into levee_audit (id, at, scope, subject, operation, input) values (gen_random_uuid(), now(), '{before}:live', 'ada', 'notes.add', jsonb_build_object());
            delete from levee_read_generation where partition = '{before}';
            """);
        // A row of one of the workspace's modes, in a table isolated by the whole scope.
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', false); insert into mode_notes values (gen_random_uuid(), '{moded}:live'); insert into varying_notes values (gen_random_uuid(), '{varying}:test');");
        // A billed send, recorded beside a founding that then failed, as the ledger records it, in a transaction of its own.
        await using (var app = new NpgsqlConnection(db.App))
        {
            await app.OpenAsync(Ct);
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using var send = new NpgsqlCommand($"""
                select set_config('levee.scope', '{billed}', true), set_config('levee.platform', 'off', true);
                select levee_billed_send_begin(gen_random_uuid(), '{billed}', 'zed', 'joining.found', 'meter', 'read', null, null);
                """, app, tx);
            await send.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }
        // A once marker, claimed beside a founding that then failed, as the ledger claims it.
        await using (var app = new NpgsqlConnection(db.App))
        {
            await app.OpenAsync(Ct);
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using var claim = new NpgsqlCommand($"""
                select set_config('levee.scope', '{marked}:live', true), set_config('levee.platform', 'off', true);
                select levee_once_claim('{marked}:live', 'post letters.send', 'k', null, null, interval '1 minute', null, null);
                """, app, tx);
            await claim.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }
        Assert.Equal(0L, await OwnerScalarAsync(db, $"""
            select count(*) from levee_read_generation where partition in ('{platform}', '{before}', '{moded}')
            """));

        var founded = new List<string?>();
        foreach (var workspace in new[] { platform, before, moded, varying, billed, marked })
        {
            founded.Add((await dispatcher.SendAsync(new FoundWorkspace(workspace, "mine now"), new Person("zed"), Ct)).Error?.Code);
        }
        // A key no uuid column could hold: the typed table names none of its rows, and the founding goes on.
        var clean = await dispatcher.SendAsync(new FoundWorkspace(typed, "first"), new Person("zed"), Ct);

        Assert.Equal([LeveeErrors.Taken, LeveeErrors.Taken, LeveeErrors.Taken, LeveeErrors.Taken, LeveeErrors.Taken, LeveeErrors.Taken], founded);
        Assert.True(clean.IsSuccess, clean.Error?.Message);
        Assert.Equal("zed:owner", await MembersAsync(db, typed));
    }

    /// <summary>
    /// A partition is founded by its key as it's spelled, as every policy compares it: rows of workspace 1 and the parent above
    /// workspace 2 take those two, never 01 or 02, which Postgres reads as the same integers and the policies don't.
    /// </summary>
    [Fact]
    public async Task A_partition_is_taken_by_its_key_as_spelled_not_by_another_spelling_of_one_value()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table numbered_notes (id uuid primary key, workspace integer not null);
            {LeveeSchema.PartitionIsolation("numbered_notes", "workspace")}
            create table numbered_workspaces (id integer primary key, org text not null);
            {LeveeSchema.Shared("numbered_workspaces")}
            {LeveeSchema.ScopeParents("numbered_workspaces", "id", "org")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into numbered_notes values (gen_random_uuid(), 1);
            insert into numbered_workspaces values (2, 'initech');
            """);
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var founded = new List<string?>();
        foreach (var workspace in new[] { "1", "2", "01", "02" })
        {
            founded.Add((await dispatcher.SendAsync(new FoundWorkspace(workspace, "mine now"), new Person("zed"), Ct)).Error?.Code);
        }

        Assert.Equal([LeveeErrors.Taken, LeveeErrors.Taken, null, null], founded);
        Assert.Equal("zed:owner", await MembersAsync(db, "01"));
        Assert.Equal("zed:owner", await MembersAsync(db, "02"));
        Assert.Equal("", await MembersAsync(db, "1"));
    }

    [Fact]
    public async Task A_row_of_a_table_only_the_platform_reaches_takes_no_partition_whatever_it_holds()
    {
        var db = await DatabaseAsync();
        var lookalike = $"w{Guid.CreateVersion7():N}";
        // Its column holds the partition's key, but the table is the platform's, not a partition's: nothing written in it.
        await OwnerAsync(db.Owner, $"""
            create table staff_reasons (id uuid primary key, workspace text not null, reason text not null);
            {LeveeSchema.PlatformOnly("staff_reasons")}
            select set_config('levee.platform', 'on', true);
            insert into staff_reasons values (gen_random_uuid(), '{lookalike}', 'looked into it');
            """);
        using var host = Build(db);

        var founded = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new FoundWorkspace(lookalike, "first"), new Person("zed"), Ct);

        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Assert.Equal("zed:owner", await MembersAsync(db, lookalike));
    }

    [Fact]
    public async Task A_row_the_platform_keeps_for_a_partition_takes_it_and_an_empty_one_can_still_be_founded()
    {
        var db = await DatabaseAsync();
        var (kept, empty) = ($"w{Guid.CreateVersion7():N}", $"w{Guid.CreateVersion7():N}");
        // The partition's own row, written by the platform alone: nothing audited in the partition, no member, no parent.
        await OwnerAsync(db.Owner, $"""
            create table workspace_plans (id uuid primary key, workspace text not null, seats integer not null);
            {LeveeSchema.PartitionReadOnly("workspace_plans", "workspace")}
            select set_config('levee.platform', 'on', true);
            insert into workspace_plans values (gen_random_uuid(), '{kept}', 5);
            """);
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var taken = await dispatcher.SendAsync(new FoundWorkspace(WorkScope.Partitioned(kept, "live"), "mine now"), new Person("zed"), Ct);
        var founded = await dispatcher.SendAsync(new FoundWorkspace(empty, "first"), new Person("zed"), Ct);

        Assert.Equal(LeveeErrors.Taken, taken.Error?.Code);
        Assert.Equal("", await MembersAsync(db, kept));
        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Assert.Equal("zed:owner", await MembersAsync(db, empty));
    }

    [Fact]
    public async Task A_schema_from_before_a_partitions_read_only_rows_refuses_to_make_one()
    {
        var db = await DatabaseAsync();
        // As 0.11.0 left it: its probe reads the policies by levee_scope alone, and its upgrade's own function isn't there.
        var probe = (string)(await OwnerScalarAsync(db, "select pg_get_functiondef('levee_partition_written(text)'::regprocedure)"))!;
        await OwnerAsync(db.Owner, probe.Replace("p.polname in ('levee_scope', 'levee_partition_read')", "p.polname = 'levee_scope'", StringComparison.Ordinal)
            + ";\ndrop function levee_quota_take_across(text, text, integer, integer);");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, $"""
            create table workspace_plans (id uuid primary key, workspace text not null);
            {LeveeSchema.PartitionReadOnly("workspace_plans", "workspace")}
            """));

        Assert.Contains("predates a partition's read-only rows", refused.MessageText, StringComparison.Ordinal);
        await OwnerAsync(db.Owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(db.Owner, $"""
            create table workspace_plans (id uuid primary key, workspace text not null);
            {LeveeSchema.PartitionReadOnly("workspace_plans", "workspace")}
            """);
    }

    [Fact]
    public async Task The_probe_reads_as_the_platform_for_itself_alone_whether_it_answers_or_fails()
    {
        var db = await DatabaseAsync();
        // Defined by a role row-level security holds, as an installation's owner often is: what the probe sees, it sees as the platform.
        await OwnerAsync(db.Owner, """
            do $$ begin
              if not exists (select from pg_roles where rolname = 'probe_definer') then
                create role probe_definer nosuperuser nobypassrls nocreaterole nocreatedb;
              end if;
            end $$;
            grant usage on schema public to probe_definer;
            grant select on all tables in schema public to probe_definer;
            grant execute on function levee_scope(), levee_platform() to probe_definer;
            alter function levee_partition_written(text) owner to probe_definer;
            select set_config('levee.platform', 'on', false);
            insert into member_notes values (gen_random_uuid(), 'seen-as-platform', 'seeded');
            create function probe_refuses() returns boolean language plpgsql as $$ begin raise exception 'probe refused'; end $$;
            create table refusing_notes (id uuid primary key, workspace text not null);
            """ + LeveeSchema.PartitionIsolation("refusing_notes", "workspace") + """
            grant select on refusing_notes to probe_definer;
            insert into refusing_notes values (gen_random_uuid(), 'refused');
            create policy refuses on refusing_notes as restrictive using (probe_refuses());
            """);
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task<string> SettingsAsync()
        {
            await using var read = new NpgsqlCommand("select current_setting('levee.membered', true) || '/' || current_setting('levee.platform', true)", connection, tx);
            return (string)(await read.ExecuteScalarAsync(Ct))!;
        }
        await using (var set = new NpgsqlCommand("select set_config('levee.membered', 'on', true), set_config('levee.platform', 'off', true)", connection, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await tx.SaveAsync("probe", Ct);
        await using var probe = new NpgsqlCommand("select levee_partition_written('refused')", connection, tx);
        var failed = await Assert.ThrowsAsync<PostgresException>(() => probe.ExecuteScalarAsync(Ct));
        await tx.RollbackAsync("probe", Ct);
        var afterFailure = await SettingsAsync();
        await using (var drop = new NpgsqlCommand("drop policy refuses on refusing_notes", connection, tx))
        {
            await drop.ExecuteNonQueryAsync(Ct);
        }
        await using var seen = new NpgsqlCommand("select levee_partition_written('seen-as-platform'), levee_partition_written('nobody')", connection, tx);
        await using var read = await seen.ExecuteReaderAsync(Ct);
        await read.ReadAsync(Ct);
        var (found, answered) = (read.GetBoolean(0), read.GetBoolean(1));
        await read.CloseAsync();

        Assert.Contains("probe refused", failed.MessageText, StringComparison.Ordinal);
        Assert.Equal("on/off", afterFailure);
        Assert.Equal((false, true), (answered, found));
        Assert.Equal("on/off", await SettingsAsync());
    }

    [Fact]
    public async Task A_founders_retry_under_its_key_is_answered_as_it_was_and_a_new_key_is_taken()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (initech, ada) = (Unique("initech"), new Person(Unique("ada")));

        var first = await dispatcher.SendAsync(new FoundWorkspace(initech, "first"), ada, "found-1", Ct);
        var retried = await dispatcher.SendAsync(new FoundWorkspace(initech, "first"), ada, "found-1", Ct);
        var changed = await dispatcher.SendAsync(new FoundWorkspace(initech, "other"), ada, "found-1", Ct);
        var fresh = await dispatcher.SendAsync(new FoundWorkspace(initech, "first"), ada, "found-2", Ct);

        Assert.Equal(new MemberSeen(1, "owner"), first.Value);
        Assert.Equal(first.Value, retried.Value);
        Assert.Equal(LeveeErrors.IdempotencyMismatch, changed.Error?.Code);
        Assert.Equal(LeveeErrors.Taken, fresh.Error?.Code);
        Assert.Equal(1L, await NotesAsync(db, initech));
    }

    [Fact]
    public async Task Two_founders_of_one_partition_take_turns_and_one_is_taken()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var initech = Unique("initech");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            dispatcher.SendAsync(new FoundWorkspace(initech, $"by {i}"), new Person($"p{i}"), Ct)));

        Assert.Single(outcomes, o => o.IsSuccess);
        Assert.All(outcomes.Where(o => !o.IsSuccess), o => Assert.Equal(LeveeErrors.Taken, o.Error?.Code));
        Assert.Equal(1L, await NotesAsync(db, initech));
        Assert.Matches("^p[0-3]:owner$", await MembersAsync(db, initech));
    }

    [Fact]
    public async Task Only_a_person_joins_and_the_founding_write_stays_in_the_partition_founded()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var initech = Unique("initech");

        var bySystem = await dispatcher.SendAsync(new FoundWorkspace(initech, "x"), new SystemPrincipal("provisioning"), Ct);
        var byClient = await dispatcher.SendAsync(new FoundWorkspace(initech, "x"), new Integration("hook", initech, new HashSet<string> { "member.found" }), Ct);
        var byNoOne = await dispatcher.SendAsync(new FoundWorkspace(initech, "x"), new AnonymousPrincipal(), Ct);
        var astray = await dispatcher.SendAsync(new FoundWritingElsewhere(initech, Acme), new Person("zed"), Ct);

        Assert.Equal([LeveeErrors.NotAMember, LeveeErrors.NotAMember, LeveeErrors.Unauthenticated, LeveeErrors.ScopeViolation],
            new[] { bySystem.Error, byClient.Error, byNoOne.Error, astray.Error }.Select(e => e?.Code));
        Assert.Equal("", await MembersAsync(db, initech));
        Assert.Equal(2L, await NotesAsync(db, Acme));
    }

    [Fact]
    public async Task An_invitation_to_an_address_is_accepted_by_the_person_who_verified_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (bo, address) = (new Person(Unique("bo")), $"{Unique("bo")}@Example.test");
        ProbeAddresses.Confirmed[bo.Subject] = [address.ToLowerInvariant()];

        var invited = await dispatcher.SendAsync(new InviteByAddress(Acme, address, "writer"), new Person("ada"), Ct);
        var mine = await dispatcher.SendAsync(new MyInvitations(), bo, Ct);
        Assert.True(mine.IsSuccess, string.Join("\n", Logged.Entries.Select(e => e.Exception?.ToString())));
        var accepted = await dispatcher.SendAsync(new AcceptInvitation(Acme), bo, Ct);
        var again = await dispatcher.SendAsync(new AcceptInvitation(Acme), bo, Ct);
        var listed = await dispatcher.SendAsync(new ListInvitations(Acme), new Person("ada"), Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal((address, "writer", InviteState.Pending), (invited.Value.Address, invited.Value.Role, invited.Value.State));
        Assert.Equal([(invited.Value.Id, Acme, "writer")], mine.Value.Select(m => (m.Id, m.Workspace, m.Role)));
        Assert.Equal(new MemberSeen(2, "writer"), accepted.Value);
        Assert.Equal(new MemberSeen(2, "writer"), again.Value);
        Assert.Equal($"ada:owner,{bo.Subject}:writer", await MembersAsync(db, Acme));
        var invitation = Assert.Single(listed.Value);
        Assert.Equal((InviteState.Accepted, "ada"), (invitation.State, invitation.InvitedBy));
        Assert.Empty((await dispatcher.SendAsync(new MyInvitations(), bo, Ct)).Value);
    }

    [Fact]
    public async Task A_pipeline_test_accepts_an_invitation_by_the_address_its_book_verifies()
    {
        var db = await DatabaseAsync();
        Levee.Testing.VerifiedAddressBook? book = null;
        using var host = Build(db, services => book = Levee.Testing.VerifiedAddressBookServiceCollectionExtensions.AddLeveeVerifiedAddressBook(services));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (cy, other, address) = (new Person(Unique("cy")), new Person(Unique("dee")), $"{Unique("cy")}@example.test");
        book!.Verify(cy.Subject, address);

        Assert.True((await dispatcher.SendAsync(new InviteByAddress(Acme, address, "reader"), new Person("ada"), Ct)).IsSuccess);
        var unverified = await dispatcher.SendAsync(new AcceptInvitation(Acme), other, Ct);
        var accepted = await dispatcher.SendAsync(new AcceptInvitation(Acme), cy, Ct);

        Assert.Equal(LeveeErrors.Uninvited, unverified.Error?.Code);
        Assert.Equal(new MemberSeen(2, "reader"), accepted.Value);
    }

    [Fact]
    public async Task An_accept_naming_an_invitation_to_another_address_says_whose_it_is_masked_and_joins_no_one()
    {
        var db = await DatabaseAsync();
        Levee.Testing.VerifiedAddressBook? book = null;
        using var host = Build(db, services => book = Levee.Testing.VerifiedAddressBookServiceCollectionExtensions.AddLeveeVerifiedAddressBook(services));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (rod, other) = (new Person(Unique("rod")), new Person(Unique("rod")));
        var (invitedTo, otherAddress) = ($"{rod.Subject}@d2.test", $"{other.Subject}@d1.test");
        book!.Verify(rod.Subject, invitedTo);
        book.Verify(other.Subject, otherAddress);

        var invited = await dispatcher.SendAsync(new InviteByAddress(Acme, invitedTo, "reader"), new Person("ada"), Ct);
        var wrongAccount = await dispatcher.SendAsync(new AcceptNamedInvitation(Acme, invited.Value.Id), other, Ct);
        var unnamed = await dispatcher.SendAsync(new AcceptNamedInvitation(Acme, null), other, Ct);
        var unknown = await dispatcher.SendAsync(new AcceptNamedInvitation(Acme, Guid.NewGuid()), other, Ct);
        var accepted = await dispatcher.SendAsync(new AcceptNamedInvitation(Acme, invited.Value.Id), rod, Ct);
        var spent = await dispatcher.SendAsync(new AcceptNamedInvitation(Acme, invited.Value.Id), other, Ct);

        Assert.Equal(LeveeErrors.InvitationAnotherAddress, wrongAccount.Error?.Code);
        Assert.Contains($"{invitedTo[0]}***@d2.test", wrongAccount.Error!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(invitedTo, wrongAccount.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(LeveeErrors.Uninvited, unnamed.Error?.Code);
        Assert.Equal(LeveeErrors.Uninvited, unknown.Error?.Code);
        Assert.Equal(new MemberSeen(2, "reader"), accepted.Value);
        // Accepted, it's no longer pending to anyone: a link followed again names nothing.
        Assert.Equal(LeveeErrors.Uninvited, spent.Error?.Code);
        Assert.Equal($"ada:owner,{rod.Subject}:reader", await MembersAsync(db, Acme));
    }

    [Fact]
    public async Task A_pipeline_tests_book_answers_the_callers_addresses_typed_confirmed_or_vouched()
    {
        var db = await DatabaseAsync();
        Levee.Testing.VerifiedAddressBook? book = null;
        using var host = Build(db, services => book = Levee.Testing.VerifiedAddressBookServiceCollectionExtensions.AddLeveeVerifiedAddressBook(services));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (hal, ivy) = (new Person(Unique("hal")), new Person(Unique("ivy")));
        var (own, shared) = ($"{Unique("hal")}@example.test", $"{Unique("shared")}@example.test");
        book!.Verify(hal.Subject, own, "+1 555 010 0100").Vouch(hal.Subject, shared, own.ToUpperInvariant()).Vouch(ivy.Subject, shared);

        var hals = await dispatcher.SendAsync(new MyAddresses(), hal, Ct);
        var ivys = await dispatcher.SendAsync(new MyAddresses(), ivy, Ct);

        Assert.Equal([new(own, AddressKind.Email, AddressVerification.Confirmed), new("+15550100100", AddressKind.Phone, AddressVerification.Confirmed),
            new(shared, AddressKind.Email, AddressVerification.Vouched)], hals.Value);
        Assert.Equal([new HeldAddress(shared, AddressKind.Email, AddressVerification.Vouched)], ivys.Value);
    }

    [Fact]
    public async Task Another_providers_addresses_are_its_word_read_from_the_caller()
    {
        var db = await DatabaseAsync();
        using var host = Build(db, services => services.AddLeveeVerifiedAddresses<ProvidedPerson>(p => [p.VerifiedEmail, "not an address"]));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = $"{Unique("jo")}@Example.test";

        var read = await dispatcher.SendAsync(new MyAddresses(), new ProvidedPerson(Unique("jo"), address), Ct);
        var none = await dispatcher.SendAsync(new MyAddresses(), new ProvidedPerson(Unique("kim"), null), Ct);

        Assert.Equal([new HeldAddress(address.ToLowerInvariant(), AddressKind.Email, AddressVerification.Vouched)], read.Value);
        Assert.Empty(none.Value);
    }

    [Fact]
    public async Task Another_providers_verified_address_is_read_from_the_caller_the_host_made_and_no_other_record()
    {
        var db = await DatabaseAsync();
        using var host = Build(db, services => services.AddLeveeVerifiedAddresses<ProvidedPerson>(p => [p.VerifiedEmail]));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = $"{Unique("eve")}@example.test";
        var (verified, unverified, other) = (new ProvidedPerson(Unique("eve"), address.ToUpperInvariant()), new ProvidedPerson(Unique("fay"), null), new Person(Unique("gus")));
        ProbeAddresses.Confirmed[other.Subject] = [address];

        Assert.True((await dispatcher.SendAsync(new InviteByAddress(Acme, address, "reader"), new Person("ada"), Ct)).IsSuccess);
        var mine = await dispatcher.SendAsync(new MyInvitations(), verified, Ct);
        var refused = await dispatcher.SendAsync(new AcceptInvitation(Acme), unverified, Ct);
        var elsewhere = await dispatcher.SendAsync(new AcceptInvitation(Acme), other, Ct);
        var accepted = await dispatcher.SendAsync(new AcceptInvitation(Acme), verified, Ct);

        Assert.Equal([(Acme, "reader")], mine.Value.Select(m => (m.Workspace, m.Role)));
        Assert.Equal(LeveeErrors.Uninvited, refused.Error?.Code);
        // The registration replaced the probe's: a record of another type has no addresses, whatever the probe holds.
        Assert.Equal(LeveeErrors.Uninvited, elsewhere.Error?.Code);
        Assert.Equal(new MemberSeen(2, "reader"), accepted.Value);
    }

    [Fact]
    public async Task An_invitation_is_made_and_declined_by_a_declared_write_never_by_an_operation_declaring_only_a_vendors_effect()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = new Person("ada");
        var dee = new Person(Unique("dee"));
        ProbeAddresses.Confirmed[dee.Subject] = [$"{dee.Subject}@example.test"];

        var inviteOutside = await dispatcher.SendAsync(new InviteOutside(Acme, $"{dee.Subject}@example.test"), ada, Ct);
        var invited = await dispatcher.SendAsync(new InviteByAddress(Acme, $"{dee.Subject}@example.test", "reader"), ada, Ct);
        var declineOutside = await dispatcher.SendAsync(new DeclineOutside(invited.Value.Id), dee, Ct);
        var pending = (await dispatcher.SendAsync(new ListInvitations(Acme), ada, Ct)).Value;
        var declined = await dispatcher.SendAsync(new DeclineInvitation(invited.Value.Id), dee, Ct);

        Assert.Equal(InvitationChecks.InvitationOutsidePartition.Format("joining.invite_outside", "invite", "without declaring a write",
            "invite and revoke in a partition's write (IScopedOperation, Effects.Write), or an organization's in a member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"),
            inviteOutside.Value);
        Assert.Equal(InvitationChecks.InvitationNotThePersons.Format("joining.decline_outside", "decline an invitation", nameof(Person), "",
            ", Effects = Effects.Write, Idempotency = Idempotency.Idempotent"), declineOutside.Value);
        Assert.Equal([(invited.Value.Id, InviteState.Pending)], pending.Select(i => (i.Id, i.State)));
        Assert.True(declined.Value);
    }

    /// <summary>
    /// What's pending to a person, a partition's and a parent's, is read through the invitations' one function: an install from
    /// before it (version 1) keeps its rows as the owner upgrades it, reached by the runtime role once its grants rerun; a
    /// parent's arm only where the role may read the parent memberships it stands beside.
    /// </summary>
    [Fact]
    public async Task What_is_pending_to_a_person_is_read_through_one_function_upgraded_over_its_rows()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (eve, organization) = (Unique("eve"), Unique("org"));
        var address = $"{eve}@example.test";
        Assert.True((await dispatcher.SendAsync(new InviteByAddress(Acme, address, "reader"), new Person("ada"), Ct)).IsSuccess);
        await OwnerAsync(db.Owner, $"""
            insert into levee_parent_invitation (id, parent, address, canonical, declared_roles, invited_by, expires_at)
              values (gen_random_uuid(), '{organization}', '{address}', '{Addresses.Canonical(address)}', array['reader'], 'ada', now() + interval '7 days');
            drop function levee_invitation_standing(text[]);
            update levee_module set version = 1 where name = 'invitations';
            """);
        async Task<string[]> PendingAsync() =>
            [.. (await dispatcher.MemberStandingAsync(eve, [Addresses.Canonical(address)!], Ct)).Invitations
                .Select(i => $"{i.Level}:{i.Partition}").Order(StringComparer.Ordinal)];
        async Task<string> AtStartAsync()
        {
            using var scope = host.Services.CreateScope();
            var problems = await ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<MembershipDb>>(scope.ServiceProvider).ProblemsAtStartAsync(Ct);
            return string.Join(" ", problems.Where(p => p.Contains("module invitations", StringComparison.Ordinal)));
        }

        var older = await AtStartAsync();
        await OwnerAsync(db.Owner, PostgresFixture.Modules);
        await OwnerAsync(db.Owner, PostgresFixture.Modules);
        var ungranted = await AtStartAsync();
        await OwnerAsync(db.Owner, LeveeSchema.Grants("app"));
        var started = await AtStartAsync();
        var both = await PendingAsync();
        await OwnerAsync(db.Owner, "revoke execute on function levee_parent_membership_mine() from app");
        var partitions = await PendingAsync();

        Assert.Equal(Levee.Invitations.InvitationsSchema.Version, await OwnerScalarAsync(db, "select version from levee_module where name = 'invitations'"));
        Assert.StartsWith($"Levee's module invitations in public's schema is version 1, and the package the app runs is version {Levee.Invitations.InvitationsSchema.Version}", older, StringComparison.Ordinal);
        Assert.StartsWith("The runtime role isn't granted public.levee_invitation_standing(text[]) of Levee's module invitations", ungranted, StringComparison.Ordinal);
        Assert.Empty(started);
        Assert.Equal([$"{ScopeLevel.Parent}:{organization}", $"{ScopeLevel.Partition}:{Acme}"], both);
        Assert.Equal([$"{ScopeLevel.Partition}:{Acme}"], partitions);
    }

    [Fact]
    public async Task No_pending_invitation_naming_a_verified_address_is_uninvited()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = new Person("ada");
        var (expired, revoked, declined, unverified) = (new Person(Unique("ex")), new Person(Unique("rv")), new Person(Unique("dc")), new Person(Unique("un")));
        foreach (var person in new[] { expired, revoked, declined })
        {
            ProbeAddresses.Confirmed[person.Subject] = [$"{person.Subject}@example.test"];
        }
        var toExpire = await dispatcher.SendAsync(new InviteByAddress(Acme, $"{expired.Subject}@example.test", "reader"), ada, Ct);
        await OwnerAsync(db.Owner, $"update levee_invitation set expires_at = now() - interval '1 minute' where id = '{toExpire.Value.Id}'");
        var toRevoke = await dispatcher.SendAsync(new InviteByAddress(Acme, $"{revoked.Subject}@example.test", "reader"), ada, Ct);
        Assert.True((await dispatcher.SendAsync(new RevokeInvitation(Acme, toRevoke.Value.Id), ada, Ct)).Value);
        var toDecline = await dispatcher.SendAsync(new InviteByAddress(Acme, $"{declined.Subject}@example.test", "reader"), ada, Ct);
        var declinedByAnother = await dispatcher.SendAsync(new DeclineInvitation(toDecline.Value.Id), revoked, Ct);
        Assert.True((await dispatcher.SendAsync(new DeclineInvitation(toDecline.Value.Id), declined, Ct)).Value);
        // Invited by an address the person never verified.
        await dispatcher.SendAsync(new InviteByAddress(Acme, $"{unverified.Subject}@example.test", "reader"), ada, Ct);

        var outcomes = await Task.WhenAll(new[] { expired, revoked, declined, unverified }.Select(p => dispatcher.SendAsync(new AcceptInvitation(Acme), p, Ct)));
        var states = (await dispatcher.SendAsync(new ListInvitations(Acme), ada, Ct)).Value.ToDictionary(i => i.Id, i => i.State);

        Assert.False(declinedByAnother.Value);
        Assert.All(outcomes, o => Assert.Equal(LeveeErrors.Uninvited, o.Error?.Code));
        Assert.Equal("ada:owner", await MembersAsync(db, Acme));
        Assert.Equal([InviteState.Expired, InviteState.Revoked, InviteState.Declined],
            new[] { toExpire, toRevoke, toDecline }.Select(i => states[i.Value.Id]));
    }

    [Fact]
    public async Task An_invitation_grants_no_more_than_its_inviter_holds()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var inviter = new Person(Unique("ivy"));
        Assert.True((await dispatcher.SendAsync(new GrantMember(Acme, inviter.Subject, "inviter"), new Person("ada"), Ct)).IsSuccess);
        var limited = new HashSet<string> { "member.read", "member.admin" };

        var asOwner = await dispatcher.SendAsync(new InviteByAddress(Acme, "a@example.test", "owner"), inviter, Ct);
        var asReader = await dispatcher.SendAsync(new InviteByAddress(Acme, "b@example.test", "reader"), inviter, Ct);
        var keyAsWriter = await dispatcher.SendAsync(new InviteByAddress(Acme, "c@example.test", "writer"), new Integration("hook", Acme, limited), Ct);
        var keyAsReader = await dispatcher.SendAsync(new InviteByAddress(Acme, "d@example.test", "reader"), new Integration("hook", Acme, limited), Ct);
        var modeKey = await dispatcher.SendAsync(new InviteByAddress($"{Acme}:test", "e@example.test", "reader"), new Integration("hook", $"{Acme}:test", limited), Ct);
        var personInMode = await dispatcher.SendAsync(new InviteByAddress($"{Acme}:test", "f@example.test", "reader"), new Person("ada"), Ct);
        var malformed = await Task.WhenAll(new[] { "a@", "not an address", "+12" }.Select(a =>
            dispatcher.SendAsync(new InviteByAddress(Acme, a, "reader"), new Person("ada"), Ct)));

        // A key bound to the partition's bare key is bound all the same: it reaches none of the partition's modes.
        Assert.Equal([LeveeErrors.AccessBeyondIssuer, null, LeveeErrors.AccessBeyondIssuer, LeveeErrors.AccessBeyondIssuer, LeveeErrors.AccessBeyondIssuer, null],
            new[] { asOwner, asReader, keyAsWriter, keyAsReader, modeKey, personInMode }.Select(r => r.Error?.Code));
        Assert.All(malformed, r => Assert.Equal(LeveeErrors.InvalidInput, r.Error?.Code));
        Assert.Equal(2L, await OwnerScalarAsync(db, "select count(*) from levee_invitation"));
    }

    [Fact]
    public async Task Inviting_an_address_again_refreshes_its_invitation_and_a_phone_matches_however_its_spelled()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, cy) = (new Person("ada"), new Person(Unique("cy")));
        ProbeAddresses.Confirmed[cy.Subject] = ["+15550100199"];

        var first = await dispatcher.SendAsync(new InviteByAddress(Acme, "+1 (555) 010-0199", "reader"), ada, Ct);
        var refreshed = await dispatcher.SendAsync(new InviteByAddress(Acme, "+1 555.010.0199", "writer", Days: 14), ada, Ct);
        var accepted = await dispatcher.SendAsync(new AcceptInvitation(Acme), cy, Ct);

        Assert.Equal(first.Value.Id, refreshed.Value.Id);
        Assert.True(refreshed.Value.ExpiresAt > first.Value.ExpiresAt);
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_invitation"));
        Assert.Equal("writer", accepted.Value.Role);
    }

    [Fact]
    public async Task Accepting_into_a_partition_with_no_owner_leaves_it_ownerless_and_is_refused()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (fresh, dee) = (Unique("fresh"), new Person(Unique("dee")));
        ProbeAddresses.Confirmed[dee.Subject] = ["dee@example.test"];

        var invited = await dispatcher.SendAsync(new InviteByAddress(fresh, "dee@example.test", "reader"), new SystemPrincipal("provisioning"), Ct);
        var accepted = await dispatcher.SendAsync(new AcceptInvitation(fresh), dee, Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(LeveeErrors.LastOwner, accepted.Error?.Code);
        Assert.Equal("", await MembersAsync(db, fresh));
    }

    [Fact]
    public async Task The_database_keeps_each_partitions_invitations_to_itself()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (initech, ada, zed) = (Unique("initech"), new Person("ada"), new Person(Unique("zed")));
        Assert.True((await dispatcher.SendAsync(new FoundWorkspace(initech, "first"), zed, Ct)).IsSuccess);
        await dispatcher.SendAsync(new InviteByAddress(Acme, "one@example.test", "reader"), ada, Ct);
        await dispatcher.SendAsync(new InviteByAddress(initech, "two@example.test", "reader"), zed, Ct);
        ProbeAddresses.Confirmed[zed.Subject] = ["one@example.test"];

        var acmes = await dispatcher.SendAsync(new ListInvitations(Acme), ada, Ct);
        var initechs = await dispatcher.SendAsync(new ListInvitations(initech), zed, Ct);
        var zeds = await dispatcher.SendAsync(new MyInvitations(), zed, Ct);

        Assert.Equal(["one@example.test"], acmes.Value.Select(i => i.Address));
        Assert.Equal(["two@example.test"], initechs.Value.Select(i => i.Address));
        Assert.Equal([Acme], zeds.Value.Select(i => i.Workspace));
        // The runtime role reaches the table through Levee's functions alone, and an accept it calls outside a joining write is refused.
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true), set_config('levee.subject', '{zed.Subject}', true),
              set_config('levee.membered', 'on', true)
            """, connection, transaction))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var read = new NpgsqlCommand("select count(*) from levee_invitation", connection, transaction);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct))).SqlState);
        await transaction.RollbackAsync(Ct);
        await using var again = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true), set_config('levee.subject', '{zed.Subject}', true),
              set_config('levee.membered', 'on', true)
            """, connection, again))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var accept = new NpgsqlCommand("select * from levee_invitation_accept(array['ONE@EXAMPLE.TEST'], array['owner', 'reader'], 'owner')", connection, again);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => accept.ExecuteScalarAsync(Ct))).SqlState);
    }
}

/// <summary>Every person, the platform in a partition, and a credential by its own access words: the database holds the rest.</summary>
[Refuses("access.denied")]
internal sealed class JoiningAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal switch
        {
            Person or ProvidedPerson or Integration => null,
            SystemPrincipal when !request.Scope.Platform => null,
            SystemPrincipal { Subject: "seeding" } when request.Input is SeedAcross => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>A person as a Host on another provider makes them: the email its token verified, null where it didn't.</summary>
public sealed record ProvidedPerson(string Subject, [property: Personal] string? VerifiedEmail) : Principal(Subject), IMemberPrincipal;
