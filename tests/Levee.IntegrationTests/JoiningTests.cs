using Levee.EntityFrameworkCore;
using Levee.Generated;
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
public sealed class JoiningTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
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
        await LeveeOwner.GrantMembershipAsync(transaction, Acme, "ada", "owner", Ct);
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
        (string)(await OwnerScalarAsync(db, $"select coalesce(string_agg(subject || ':' || role, ',' order by subject), '') from levee_membership where partition = '{partition}'"))!;

    private static async Task<long> NotesAsync(Database db, string workspace) =>
        (long)(await OwnerScalarAsync(db, $"select count(*) from member_notes where workspace = '{workspace}'"))!;

    internal static Logs Logged { get; } = new();

    private static IHost Build(Database db)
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
            Person or Integration => null,
            SystemPrincipal when !request.Scope.Platform => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}
