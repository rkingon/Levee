using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Inbound;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A mailbox polled under its member's consent, as the app's role: its cursor bound to the row's grant and the consent each
/// provider stood at as it was claimed, kept while where leaves the row out, never read under another consent whatever the
/// fan-out saw, and swept only once what it's bound to is gone.
/// </summary>
public sealed class InboundConsentTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Tenant = "acme";

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-consent-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, InboundPoller Poller, InboundSource Source) : IAsyncDisposable
    {
        public Task<PollEnd> PollAsync(Guid line) => Poller.PollAsync(Source, line, Ct);

        public async Task<IReadOnlyList<Guid>> FanOutAsync() => [.. (await Poller.DueAsync(Source, Ct)).Select(t => t.Key)];

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_consent_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            {MailLinesDb.Sql}
            {PostgresFixture.Held<MailLinesDb>()}
            {PostgresFixture.Grants}
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    /// <summary>As the owner, reaching every scope's and every holder's rows.</summary>
    private static async Task<object?> OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var across = new NpgsqlCommand("select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true)", connection, transaction))
        {
            await across.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    /// <summary>The Host's Worker, with no queue worked: every poll and fan-out is the test's to run.</summary>
    private async Task<Host> StartAsync(Database db)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<MailLinesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<MailLinesDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-consent-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), _ => { }).AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IAccessPolicy, MailAccess>();
        builder.Services.AddLeveeInbound<MailHooks, MailBody>("mail", o =>
        {
            o.PollFrom<MailLine>(where: l => l.Status == "connected");
            o.PolledBy<MailPoll>(TimeSpan.FromHours(1));
        });
        var app = builder.Build();
        await app.StartAsync(Ct);
        return new(app, app.Services.GetRequiredService<InboundPoller>(), app.Services.GetServices<InboundSource>().Single());
    }

    /// <summary>A mailbox of the tenant's, or one of its agents', connected, its consent at <paramref name="generation"/> (none: never consented).</summary>
    private static async Task<(Guid Line, Guid Grant)> LineAsync(Database db, string? agent = null, long generation = 1, Guid? id = null)
    {
        var (line, grant) = (id ?? Guid.CreateVersion7(), Guid.CreateVersion7());
        await OwnerAsync(db.Owner, $"insert into mail_lines values ('{line}', '{Tenant}', {(agent is null ? "null" : $"'{agent}'")}, '{grant}', 'connected')");
        if (generation > 0)
        {
            await ConsentAsync(db, line, grant, generation);
        }
        return (line, grant);
    }

    /// <summary>The grant's consent moved to <paramref name="generation"/> by the store: a consent, a disconnect, a pending one confirmed.</summary>
    private static Task<object?> ConsentAsync(Database db, Guid line, Guid grant, long generation) => OwnerAsync(db.Owner, $"""
        insert into levee_oauth_grant (scope, provider, connection, consent, generation, state)
          values ('{Tenant}', 'mail', 'public.mail_lines/{line}/{grant}', {generation}, {generation}, 'connected')
          on conflict (scope, provider, connection) do update set consent = excluded.consent, generation = excluded.generation
        """);

    private static Task<object?> StatusAsync(Database db, Guid line, string status) => OwnerAsync(db.Owner, $"update mail_lines set status = '{status}' where id = '{line}'");

    /// <summary>The line's cursor and what it's bound to, or empty where it has none.</summary>
    private static async Task<string> CursorAsync(Database db, Guid line) =>
        (string)(await OwnerAsync(db.Owner, $"select coalesce(max(coalesce(cursor, '-') || ' ' || coalesce(bound::text, 'null')), '') from levee_inbound_cursor where connection = '{line}'"))!;

    /// <summary>A cursor's binding as Postgres prints it: the row's grant, and the mail provider's consent.</summary>
    private static string Bound(Guid line, Guid grant, long generation) =>
        $$$"""{"grant": "public.mail_lines/{{{line}}}/{{{grant}}}", "consents": {"mail": {{{generation}}}}}""";

    private static (string? Cursor, PolledConsent? Consent) LastRead(Guid line) => MailPoll.Seen[line].Last();

    [Fact]
    public async Task A_mailbox_where_leaves_out_keeps_its_cursor_and_resumes_from_it_under_the_same_consent()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        await StatusAsync(db, line, "reconnecting");
        Assert.Empty(await host.FanOutAsync());
        Assert.Equal(PollEnd.Gone, await host.PollAsync(line));
        Assert.Equal("1 " + Bound(line, grant, 1), await CursorAsync(db, line));

        await StatusAsync(db, line, "connected");
        Assert.Equal([line], await host.FanOutAsync());
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("1", LastRead(line).Cursor);
        Assert.StartsWith("2 ", await CursorAsync(db, line), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mailbox_keyed_by_the_empty_uuid_keeps_its_cursor_through_where_too()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(db, id: Guid.Empty);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        await StatusAsync(db, line, "reconnecting");
        await host.FanOutAsync();

        Assert.StartsWith("1 ", await CursorAsync(db, line), StringComparison.Ordinal);
    }

    /// <param name="generation">3: disconnected and connected again; 2: a pending consent confirmed.</param>
    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    public async Task A_cursor_taken_under_one_consent_is_never_read_under_the_next_whatever_the_fan_out_saw(long generation)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        // No fan-out runs between: the Worker was down across the consent's change.
        await ConsentAsync(db, line, grant, generation);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        var (cursor, consent) = LastRead(line);
        Assert.Null(cursor);
        Assert.Equal((line, grant, generation), (Guid.Parse(consent!.Row.Split('/')[1]), consent.Grant!.Value, consent.Consents["mail"]));
        Assert.StartsWith("1 ", await CursorAsync(db, line), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_read_as_the_consent_changed_is_kept_nowhere_and_the_next_poll_reads_from_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        MailPoll.During[line] = () => ConsentAsync(db, line, grant, 3);

        Assert.Equal(PollEnd.Lost, await host.PollAsync(line));
        Assert.StartsWith("1 ", await CursorAsync(db, line), StringComparison.Ordinal);
        Assert.Equal(1L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where source = 'mail'"));

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Null(LastRead(line).Cursor);
    }

    [Fact]
    public async Task A_cursor_whose_row_is_removed_or_whose_grant_is_replaced_is_swept()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (removed, _) = await LineAsync(db);
        var (replaced, _) = await LineAsync(db);
        var (kept, _) = await LineAsync(db);
        foreach (var line in new[] { removed, replaced, kept })
        {
            Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        }
        await StatusAsync(db, kept, "reconnecting");

        await OwnerAsync(db.Owner, $"delete from mail_lines where id = '{removed}'");
        await OwnerAsync(db.Owner, $"update mail_lines set grant_id = '{Guid.CreateVersion7()}' where id = '{replaced}'");
        await host.FanOutAsync();

        Assert.Equal("", await CursorAsync(db, removed));
        Assert.Equal("", await CursorAsync(db, replaced));
        Assert.StartsWith("1 ", await CursorAsync(db, kept), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fan_out_that_listed_an_older_grant_sweeps_nothing_of_the_cursor_a_poll_under_the_newer_made_since()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        var listed = await host.Poller.ListAsync(host.Source, Ct);

        var regranted = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, $"update mail_lines set grant_id = '{regranted}' where id = '{line}'");
        await ConsentAsync(db, line, regranted, 1);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        await host.Poller.DueAsync(host.Source, listed, Ct);

        Assert.Null(LastRead(line).Cursor);
        Assert.Equal("1 " + Bound(line, regranted, 1), await CursorAsync(db, line));
    }

    [Fact]
    public async Task An_agents_mailbox_keeps_its_cursor_through_where_and_starts_afresh_under_its_next_consent()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db, agent: "agent:7");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Contains("@holder:", (string)(await OwnerAsync(db.Owner, $"select namespace from levee_inbound_cursor where connection = '{line}'"))!, StringComparison.Ordinal);

        await StatusAsync(db, line, "reconnecting");
        Assert.Empty(await host.FanOutAsync());
        await StatusAsync(db, line, "connected");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("1", LastRead(line).Cursor);

        await ConsentAsync(db, line, grant, 3);
        await host.FanOutAsync();
        Assert.Equal("", await CursorAsync(db, line));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Null(LastRead(line).Cursor);
    }

    [Fact]
    public async Task A_grant_never_consented_to_binds_its_cursor_to_none_and_its_first_consent_starts_it_afresh()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db, generation: 0);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Empty(LastRead(line).Consent!.Consents);

        await ConsentAsync(db, line, grant, 1);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Null(LastRead(line).Cursor);
        Assert.Equal(1, LastRead(line).Consent!.Consents["mail"]);
    }

    [Fact]
    public async Task A_cursor_kept_before_its_cursors_were_bound_is_read_from_nothing_under_a_grant()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        // As 0.21.0 left it: a cursor bound to nothing.
        await OwnerAsync(db.Owner, $"update levee_inbound_cursor set bound = null, cursor = 'page-from-0.21' where connection = '{line}'");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Null(LastRead(line).Cursor);
        Assert.StartsWith("1 {", await CursorAsync(db, line), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_from_before_bound_cursors_never_claims_one_bound_to_a_grant_nor_sweeps_one_bound_at_all()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        await StatusAsync(db, line, "reconnecting");
        var (ns, version) = await CursorRowAsync(db, line);

        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var setup = new NpgsqlCommand("select set_config('levee.inbound', 'levee', true), set_config('levee.platform', 'on', true)", connection, transaction);
        await setup.ExecuteNonQueryAsync(Ct);
        await using var claim = new NpgsqlCommand($"select levee_inbound_poll_claim('mail', '{ns}', '', '{line}', interval '1 minute')::text", connection, transaction);
        Assert.Equal(DBNull.Value, await claim.ExecuteScalarAsync(Ct));
        await using var due = new NpgsqlCommand($"""
            select count(*) from levee_inbound_poll_due('oxbow_job'::regclass, 'mail', 'default', array[]::text[], array[]::text[], array[]::text[], array[]::text[],
              array['{ns}'], array[''], array['{version}'], interval '1 minute')
            """, connection, transaction);
        await due.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.StartsWith("1 ", await CursorAsync(db, line), StringComparison.Ordinal);
    }

    /// <summary>
    /// A consent finished pending at <paramref name="turn"/> (staged as the owner), then confirmed as the app's role, in the
    /// tenant's scope, by the store's own confirm: continuing <paramref name="continues"/>, or nothing. What the confirm answered.
    /// </summary>
    private static async Task<string> ConfirmAsync(Database db, Guid line, Guid grant, long turn, long? continues)
    {
        await OwnerAsync(db.Owner, $"""
            update levee_oauth_grant set consent = {turn}, staged = {turn}, staged_until = now() + interval '1 hour'
              where connection = 'public.mail_lines/{line}/{grant}'
            """);
        return (string)(await AppAsync(db, $"""
            select levee_oauth_consent_confirm('{Tenant}', 'mail', 'public', 'mail_lines', '{line}', '{grant}', {turn}, {(continues is { } c ? c : "null")})
            """))!;
    }

    /// <summary>The grant disconnected as the app's role, by the store's own disconnect: its consent moved on, with none under it.</summary>
    private static Task<object?> DisconnectAsync(Database db, Guid line, Guid grant) =>
        AppAsync(db, $"select levee_oauth_disconnect('{Tenant}', 'mail', 'public', 'mail_lines', '{line}', '{grant}')::text");

    /// <summary>As the app's role, in the tenant's scope, committed.</summary>
    private static async Task<object?> AppAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{Tenant}', true)", connection, transaction))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    private static Task<object?> SpentAsync(Database db, Guid line, Guid grant) =>
        OwnerAsync(db.Owner, $"update levee_oauth_grant set state = 'spent' where connection = 'public.mail_lines/{line}/{grant}'");

    /// <param name="continues">Confirmed as continuing the consent it replaced (the app read the same account), or not.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mailbox_reconnected_to_the_same_account_keeps_its_cursor_only_where_the_confirm_continues_its_consent(bool continues)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        // Its refresh refused (the app asks the person to reconnect), then the same account consents again.
        await SpentAsync(db, line, grant);
        Assert.Equal("confirmed", await ConfirmAsync(db, line, grant, 2, continues ? 1 : null));
        await host.FanOutAsync();
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        var (cursor, consent) = LastRead(line);
        Assert.Equal(2, consent!.Consents["mail"]);
        if (continues)
        {
            Assert.Equal("2", cursor);
            Assert.Equal("3 " + $$$"""{"grant": "public.mail_lines/{{{line}}}/{{{grant}}}", "lines": {"mail": 1}, "consents": {"mail": 2}}""", await CursorAsync(db, line));
        }
        else
        {
            Assert.Null(cursor);
            Assert.Equal("1 " + Bound(line, grant, 2), await CursorAsync(db, line));
        }
    }

    [Fact]
    public async Task A_confirm_continuing_a_consent_across_a_disconnect_is_refused_and_changes_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        await DisconnectAsync(db, line, grant);

        // Begun after the disconnect: neither the consent before it nor the disconnect is one to continue.
        Assert.Equal("discontinued", await ConfirmAsync(db, line, grant, 3, 1));
        Assert.Equal("discontinued", await ConfirmAsync(db, line, grant, 3, 2));
        Assert.Equal("confirmed", await ConfirmAsync(db, line, grant, 3, null));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Null(LastRead(line).Cursor);
        Assert.Equal(3, LastRead(line).Consent!.Consents["mail"]);
    }

    [Fact]
    public async Task A_confirm_continuing_a_consent_staged_before_a_disconnect_is_superseded()
    {
        var db = await DatabaseAsync();
        var (line, grant) = await LineAsync(db);
        await OwnerAsync(db.Owner, $"""
            update levee_oauth_grant set consent = 2, staged = 2, staged_until = now() + interval '1 hour' where connection = 'public.mail_lines/{line}/{grant}'
            """);
        await DisconnectAsync(db, line, grant);

        Assert.Equal("superseded", await AppAsync(db, $"""
            select levee_oauth_consent_confirm('{Tenant}', 'mail', 'public', 'mail_lines', '{line}', '{grant}', 2, 1)
            """));
    }

    [Fact]
    public async Task A_schema_whose_release_migration_hasnt_run_polls_as_before()
    {
        var db = await DatabaseAsync();
        // As 0.21's schema is, the modules installed by this release's Tool beside it.
        await OwnerAsync(db.Owner, "alter table levee_oauth_grant drop column line, drop column line_of");
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        await host.FanOutAsync();
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("2 " + Bound(line, grant, 1), await CursorAsync(db, line));
    }

    /// <summary>No poll runs between the consents: the Worker was down across them all.</summary>
    [Fact]
    public async Task With_the_Worker_down_a_cursor_carries_through_continuations_alone()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (twice, twiceGrant) = await LineAsync(db);
        var (cut, cutGrant) = await LineAsync(db);
        var (late, lateGrant) = await LineAsync(db);
        foreach (var line in new[] { twice, cut, late })
        {
            Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        }

        // Continued twice: still the same account's line.
        Assert.Equal("confirmed", await ConfirmAsync(db, twice, twiceGrant, 2, 1));
        Assert.Equal("confirmed", await ConfirmAsync(db, twice, twiceGrant, 3, 2));
        // Continued, then disconnected and connected again without: a line of its own.
        Assert.Equal("confirmed", await ConfirmAsync(db, cut, cutGrant, 2, 1));
        await DisconnectAsync(db, cut, cutGrant);
        Assert.Equal("confirmed", await ConfirmAsync(db, cut, cutGrant, 4, null));
        // Confirmed without, then continued: the cursor read before the first is of another line.
        Assert.Equal("confirmed", await ConfirmAsync(db, late, lateGrant, 2, null));
        Assert.Equal("confirmed", await ConfirmAsync(db, late, lateGrant, 3, 2));
        await host.FanOutAsync();

        Assert.StartsWith("1 ", await CursorAsync(db, twice), StringComparison.Ordinal);
        Assert.Equal("", await CursorAsync(db, cut));
        Assert.Equal("", await CursorAsync(db, late));
        foreach (var line in new[] { twice, cut, late })
        {
            Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        }
        Assert.Equal("1", LastRead(twice).Cursor);
        Assert.Equal(3, LastRead(twice).Consent!.Consents["mail"]);
        Assert.Null(LastRead(cut).Cursor);
        Assert.Null(LastRead(late).Cursor);
    }

    /// <param name="refused">The read refused for good, rather than answering a page.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_under_a_consent_continued_meanwhile_keeps_nothing_and_the_next_reads_again_from_its_cursor(bool refused)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, grant) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        MailPoll.During[line] = async () => Assert.Equal("confirmed", await ConfirmAsync(db, line, grant, 2, 1));
        if (refused)
        {
            MailPoll.Refusing[line] = true;
        }

        Assert.Equal(PollEnd.Lost, await host.PollAsync(line));
        Assert.Equal(1L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where source = 'mail'"));
        // Nothing backed off, and its claim released.
        Assert.Equal("0 - -", await OwnerAsync(db.Owner,
            $"select failures || ' ' || coalesce(next_at::text, '-') || ' ' || coalesce(claim::text, '-') from levee_inbound_cursor where connection = '{line}'"));

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal(("1", 2L), (LastRead(line).Cursor, LastRead(line).Consent!.Consents["mail"]));
    }

    /// <param name="refused">The read refused for good, rather than answering a page.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_whose_root_left_where_meanwhile_releases_its_claim_so_the_next_poll_isnt_held(bool refused)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(db);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        MailPoll.During[line] = () => StatusAsync(db, line, "reconnecting");
        if (refused)
        {
            MailPoll.Refusing[line] = true;
        }

        Assert.Equal(PollEnd.Lost, await host.PollAsync(line));
        await StatusAsync(db, line, "connected");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("1", LastRead(line).Cursor);
    }

    private static async Task<(string Namespace, string Version)> CursorRowAsync(Database db, Guid line)
    {
        var row = (string)(await OwnerAsync(db.Owner, $"select namespace || '|' || xmin::text from levee_inbound_cursor where connection = '{line}'"))!;
        return (row.Split('|')[0], row.Split('|')[1]);
    }
}
