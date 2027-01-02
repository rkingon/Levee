using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A person's account ended in the app's own transaction: refused at every entry point of the provider from that commit, its
/// finisher stopped or not; the rest erased by the finisher, run again after its user has gone and by the sweep; and a sign-up
/// at its address, which finishes it first, a new account with nothing of the old one's.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<(HttpStatusCode Status, JsonElement Body)> EndMyAccountAsync(HttpClient http, JsonElement tokens) =>
        await SendAsync(http, "identity.end_my_account", new { }, tokens.GetProperty("access_token").GetString());

    private static async Task FinishAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AccountEndings>().FinishAsync(subject, Ct);
    }

    private static async Task<long> OwnerCountAsync(Database db, string sql) => (long)(await OwnerScalarAsync(db, sql))!;

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> RuntimeAsync(Database db)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await connection.OpenAsync(Ct);
        return (connection, await connection.BeginTransactionAsync(Ct));
    }

    private static async Task<object?> LastAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params object[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
        {
            command.Parameters.Add(new() { Value = value });
        }
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return reader.IsDBNull(reader.FieldCount - 1) ? null : reader.GetValue(reader.FieldCount - 1);
    }

    private static async Task EndAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string subject, Guid proof) =>
        await LastAsync(connection, transaction, "select set_config('levee.subject', $1, true), levee_identity_account_end($1, $2)", subject, proof);

    private static Task<object?> MatchAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string subject, string address) =>
        LastAsync(connection, transaction, "select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), "
            + "set_config('levee.subject', $1, true), levee_staff_match($2, $3)", StaffText.Matcher, subject, new[] { address });

    /// <summary>
    /// Until <paramref name="taking"/>, on <paramref name="taker"/>, has the subject's turn (it's done), queues for it (an advisory
    /// lock not granted), or polls for it (the ending's sleep, the finisher's try).
    /// </summary>
    private static async Task TurnWaitedAsync(Database db, NpgsqlConnection taker, Task taking)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        while (!taking.IsCompleted && (long)(await OwnerScalarAsync(db, $"""
            select count(*) from pg_stat_activity a where a.pid = {taker.ProcessID} and (a.wait_event = 'PgSleep'
              or a.query like 'select pg_try_advisory_xact_lock%'
              or exists (select from pg_locks l where l.pid = a.pid and l.locktype = 'advisory' and not l.granted))
            """))! == 0)
        {
            await Task.Delay(25, patience.Token);
        }
    }

    [Fact]
    public async Task An_account_ended_is_refused_at_every_entry_point_from_its_commit_with_its_finisher_stopped()
    {
        var db = await DatabaseAsync();
        var resource = await ResourceServerAsync(db);
        await using var app = await HostAsync(db);
        var ada = await UserAsync(app, "ada.ends@example.test", "Correct-horse-81");
        using var browser = Client(app);
        var signedIn = await SignInAsync(browser, "ada.ends@example.test", "Correct-horse-81");
        // The web's refresh, answered once for its session and recorded: what a lost answer is sent again from.
        var session = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(SHA256.HashData("ada's browser"u8));
        var presented = signedIn.GetProperty("refresh_token").GetString()!;
        var tokens = await TokenAsync(browser, ("grant_type", "refresh_token"), ("refresh_token", presented), ("client_id", "web"),
            ("client_secret", "web-secret"), ("levee_session", session));
        var client = (await TokenAsync(browser, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString();

        (HttpStatusCode Status, JsonElement Body) ended = default;
        var streamed = await StreamedAsync(app, browser, tokens, async () => ended = await EndMyAccountAsync(browser, tokens));

        Assert.Equal(HttpStatusCode.OK, ended.Status);
        EndedUnauthenticated(streamed);
        Assert.Equal(HttpStatusCode.Unauthorized, await WhoStatusAsync(browser, tokens));
        Inactive(await IntrospectAsync(browser, resource, "rs-secret", tokens.GetProperty("access_token").GetString()!));
        // Its recorded answer isn't sent again, and its refresh token redeems nothing.
        var replayed = await TokenAsync(browser, ("grant_type", "refresh_token"), ("refresh_token", presented), ("client_id", "web"),
            ("client_secret", "web-secret"), ("levee_session", session));
        Assert.Equal(("invalid_grant", "The account this token was issued to has ended."), (Error(replayed), replayed.GetProperty("error_description").GetString()));
        Assert.Equal("invalid_grant", Error(await RefreshAsync(browser, tokens)));
        // Its cookie signs no one in, and opens none of its account's pages.
        using (var again = await browser.GetAsync(Authorize, Ct))
        {
            Assert.Equal("/Identity/Account/Login", At(again).AbsolutePath);
        }
        using (var page = await browser.GetAsync("Identity/Account/Password", Ct))
        {
            Assert.Equal("/Identity/Account/Login", At(page).AbsolutePath);
        }
        // A person's token carrying no sign-in of its own is held to the account too.
        using (var scope = app.Services.CreateScope())
        {
            var bare = new HeldToken(ada, Guest: false, Registered: null, Session: null, Staff: false, Grant: null, Delegate: false, Connection: null,
                Issued: null, Expires: null) { Account = true };
            Assert.True(bare.Held);
            Assert.Equal("The account this token was issued to has ended.", await scope.ServiceProvider.GetRequiredService<TokenHolds>().RefusedAsync(bare, Ct));
        }
        // A client's own token is no account's.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(browser, "identity.whoami", new { }, client)).Status);
        // Nothing erased yet: the finisher hasn't run.
        Assert.NotNull(await FindAsync(app, ada));
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from identity.levee_account_endings where subject = '{ada}' and finished_at is null"));
    }

    [Fact]
    public async Task The_finisher_erases_the_rest_of_an_ended_account_once_and_again_after_its_user_has_gone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var bea = await UserAsync(app, "bea.ends@example.test", "Correct-horse-82");
        await ConfirmedAsync(app, bea, "bea.ends@example.test");
        using var browser = Client(app);
        var tokens = await SignInAsync(browser, "bea.ends@example.test", "Correct-horse-82");
        using var http = Client(app);
        var client = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString();
        // A code sent to the address before the ending, never entered.
        await OwnerAsync(db, """
            insert into identity.levee_sign_in_codes (id, address, purpose, key, hash, created_at, expires_at)
              values (gen_random_uuid(), 'bea.ends@example.test', 'email:sign-in', '\x00', '\x01', now(), now() + interval '10 minutes');
            """);
        Assert.Equal(HttpStatusCode.OK, (await EndMyAccountAsync(browser, tokens)).Status);

        await FinishAsync(app, bea);
        await FinishAsync(app, bea);

        Assert.Null(await FindAsync(app, bea));
        Assert.Equal(0, await OwnerCountAsync(db, $"""select count(*) from identity."OpenIddictTokens" where "Subject" = '{bea}'"""));
        Assert.Equal(0, await OwnerCountAsync(db, $"""select count(*) from identity."OpenIddictAuthorizations" where "Subject" = '{bea}'"""));
        Assert.Equal(0, await OwnerCountAsync(db, "select count(*) from identity.levee_sign_in_codes where address = 'bea.ends@example.test'"));
        Assert.Equal(1, await OwnerCountAsync(db,
            $"select count(*) from identity.levee_account_endings where subject = '{bea}' and finished_at is not null and addresses is null"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WhoStatusAsync(browser, tokens));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, client)).Status);

        // Another's ending, whose user an operator removed before its finisher ran: finished from the ending alone.
        var cal = await UserAsync(app, "cal.ends@example.test", "Correct-horse-83");
        using var other = Client(app);
        var theirs = await SignInAsync(other, "cal.ends@example.test", "Correct-horse-83");
        Assert.Equal(HttpStatusCode.OK, (await EndMyAccountAsync(other, theirs)).Status);
        await OwnerAsync(db, $"""delete from identity."AspNetUsers" where "Id" = '{cal}'""");

        await FinishAsync(app, cal);

        Assert.Equal(0, await OwnerCountAsync(db, $"""select count(*) from identity."OpenIddictAuthorizations" where "Subject" = '{cal}'"""));
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from identity.levee_account_endings where subject = '{cal}' and finished_at is not null"));
    }

    [Fact]
    public async Task The_sweep_finishes_an_ending_its_finisher_never_ran_and_erases_what_was_kept_behind_one_that_did()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, services: s =>
            s.Remove(s.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType == typeof(IdentitySweep))));
        var dee = await UserAsync(app, "dee.ends@example.test", "Correct-horse-84");
        using var browser = Client(app);
        var tokens = await SignInAsync(browser, "dee.ends@example.test", "Correct-horse-84");
        Assert.Equal(HttpStatusCode.OK, (await EndMyAccountAsync(browser, tokens)).Status);
        var sweep = ActivatorUtilities.CreateInstance<IdentitySweep>(app.Services);

        // Within its settling, the finisher that runs after the commit is left to.
        Assert.True(await sweep.SweepAsync(Ct));
        Assert.NotNull(await FindAsync(app, dee));
        await OwnerAsync(db, $"update identity.levee_account_endings set ended_at = ended_at - interval '10 minutes' where subject = '{dee}'");
        Assert.True(await sweep.SweepAsync(Ct));
        Assert.Null(await FindAsync(app, dee));

        // A consent kept behind its finisher, as one already past its check as it ran would be.
        await OwnerAsync(db, $"""
            insert into identity."OpenIddictAuthorizations" ("Id", "ConcurrencyToken", "CreationDate", "Status", "Subject", "Type")
              values ('late-{dee}', 'x', now(), 'valid', '{dee}', 'permanent');
            """);
        // And a token issued with no authorization, as an access token alone is.
        await OwnerAsync(db, $"""
            insert into identity."OpenIddictTokens" ("Id", "ConcurrencyToken", "CreationDate", "Status", "Subject", "Type")
              values ('late-{dee}', 'x', now(), 'valid', '{dee}', 'access_token');
            """);
        Assert.True(await sweep.SweepAsync(Ct));
        Assert.Equal(0, await OwnerCountAsync(db, $"""select count(*) from identity."OpenIddictAuthorizations" where "Subject" = '{dee}'"""));
        Assert.Equal(0, await OwnerCountAsync(db, $"""select count(*) from identity."OpenIddictTokens" where "Subject" = '{dee}'"""));
    }

    [Fact]
    public async Task A_sign_up_at_an_ended_accounts_address_finishes_it_first_and_is_a_new_account_without_its_staff_grant()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            Codes(m);
            Decided(m);
        }, staff: true);
        var address = Address();
        var grant = await StaffGrantAsync(app, address);
        using var first = Client(app);
        var person = await CodeSignInAsync(first, address);
        var was = (await WhoAsync(first, person)).Subject;
        var staff = await AuthorizedAsync(first, "admin");
        Assert.Equal("StaffMember", (await WhoAsync(first, staff)).Kind);

        Assert.Equal(HttpStatusCode.OK, (await EndMyAccountAsync(first, person)).Status);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(first, "identity.whoami", new { }, staff.GetProperty("access_token").GetString())).Status);
        // Revoked, not unbound: the address's next account never claims it.
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from levee_staff where id = '{grant.Id}' and revoked_at is not null and subject = '{was}'"));
        using var second = Client(app);
        var anew = await CodeSignInAsync(second, address);
        var now = await WhoAsync(second, anew);
        Assert.Equal("Person", now.Kind);
        Assert.NotEqual(was, now.Subject);
        Assert.Null(await FindAsync(app, was));
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from identity.levee_account_endings where subject = '{was}' and finished_at is not null"));
        Assert.Equal("access_denied", Error(await AuthorizedAsync(second, "admin")));
        Assert.Equal(HttpStatusCode.Unauthorized, await WhoStatusAsync(first, person));
    }

    [Fact]
    public async Task An_account_ended_loses_its_link_to_a_domains_grant_and_the_grant_stays_for_everyone_else()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            Codes(m);
            Decided(m);
        }, staff: true);
        var domain = $"d{Guid.NewGuid():N}.example.test";
        var grant = await StaffGrantAsync(app, "staff.grant_domain", new { domain });
        using var first = Client(app);
        var person = await CodeSignInAsync(first, $"eve@{domain}");
        var eve = (await WhoAsync(first, person)).Subject;
        Assert.Equal("StaffMember", (await WhoAsync(first, await AuthorizedAsync(first, "admin"))).Kind);

        Assert.Equal(HttpStatusCode.OK, (await EndMyAccountAsync(first, person)).Status);

        Assert.Equal(0, await OwnerCountAsync(db, $"select count(*) from levee_staff_link where subject = '{eve}'"));
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from levee_staff where id = '{grant.Id}' and revoked_at is null"));
        using var colleague = Client(app);
        await CodeSignInAsync(colleague, $"fay@{domain}");
        Assert.Equal("StaffMember", (await WhoAsync(colleague, await AuthorizedAsync(colleague, "admin"))).Kind);
    }

    [Fact]
    public async Task Levees_function_ends_only_the_callers_own_account_and_refuses_changing_nothing_without_the_providers_proof()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var gus = await UserAsync(app, "gus.ends@example.test", "Correct-horse-85");
        var proofs = app.Services.GetRequiredService<AccountEndings>();
        var runtime = new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString;

        async Task<string?> EndAsAsync(string caller, string subject, Guid proof, bool readOnly = false, bool commit = true, string? setting = null)
        {
            await using var connection = new NpgsqlConnection(runtime);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using var command = new NpgsqlCommand(
                $"{(readOnly ? "set transaction read only; " : "")}select set_config('levee.subject', @caller, true); "
                + $"{(setting is null ? "" : $"select set_config('{setting}', 'on', true); ")}select levee_identity_account_end(@subject, @proof)",
                connection, transaction);
            command.Parameters.AddWithValue("caller", caller);
            command.Parameters.AddWithValue("subject", subject);
            command.Parameters.AddWithValue("proof", proof);
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
            if (commit)
            {
                await transaction.CommitAsync(Ct);
            }
            return null;
        }

        Assert.Equal("42501", await EndAsAsync("someone-else", gus, await proofs.ProveAsync(gus, Ct)));
        Assert.Equal("25006", await EndAsAsync(gus, gus, await proofs.ProveAsync(gus, Ct), readOnly: true));
        // A guest, the system, or a caller bound to a scope or a holder is never the person ending their own account.
        foreach (var setting in new[] { "levee.guest", "levee.system", "levee.caller_scope", "levee.caller_holder" })
        {
            Assert.Equal("42501", await EndAsAsync(gus, gus, await proofs.ProveAsync(gus, Ct), setting: setting));
        }
        Assert.Equal(IdentityModuleSchema.EndRefused, await EndAsAsync(gus, gus, Guid.NewGuid()));
        Assert.Equal(IdentityModuleSchema.EndRefused, await EndAsAsync(gus, gus, await proofs.ProveAsync("someone-else", Ct)));
        var stale = await proofs.ProveAsync(gus, Ct);
        await OwnerAsync(db, $"update identity.levee_store_proofs set made_at = now() - interval '1 hour' where nonce = '{stale}'");
        Assert.Equal(IdentityModuleSchema.EndRefused, await EndAsAsync(gus, gus, stale));
        Assert.Equal(IdentityModuleSchema.EndRefused, await EndAsAsync("nobody", "nobody", await proofs.ProveAsync("nobody", Ct)));
        Assert.Null(await EndAsAsync(gus, gus, await proofs.ProveAsync(gus, Ct), commit: false));
        Assert.Equal(0, await OwnerCountAsync(db, "select count(*) from identity.levee_account_endings"));

        Assert.Null(await EndAsAsync(gus, gus, await proofs.ProveAsync(gus, Ct)));
        // Once more, ended already: nothing more.
        Assert.Null(await EndAsAsync(gus, gus, await proofs.ProveAsync(gus, Ct)));
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from identity.levee_account_endings where subject = '{gus}'"));
        // The app's role and the jobs role reach neither table but through Levee's function.
        foreach (var table in new[] { "levee_account_endings", "levee_store_proofs" })
        {
            Assert.False((bool)(await OwnerScalarAsync(db, $"select has_table_privilege('app', 'identity.{table}', 'select')"))!);
        }
    }

    [Fact]
    public async Task An_ending_where_the_provider_reaches_a_copy_of_the_store_is_refused_and_changes_neither()
    {
        var db = await DatabaseAsync();
        await using (var setup = await HostAsync(db))
        {
            await UserAsync(setup, "hal.ends@example.test", "Correct-horse-86");
        }
        NpgsqlConnection.ClearAllPools();
        var copy = $"{db.Name}_copy";
        await postgres.ExecuteAsync($"create database {copy} template {db.Name}");
        var elsewhere = new NpgsqlConnectionStringBuilder(db.Owner) { Database = copy, Username = "identity", Password = "identity" }.ConnectionString;
        await using var app = await HostAsync(db, services: s => s.AddKeyedSingleton(IdentitySchema.Login, (_, _) => NpgsqlDataSource.Create(elsewhere)));
        using var browser = Client(app);
        var tokens = await SignInAsync(browser, "hal.ends@example.test", "Correct-horse-86");

        var refused = await EndMyAccountAsync(browser, tokens);

        Assert.NotEqual(HttpStatusCode.OK, refused.Status);
        Assert.Equal(0, await OwnerCountAsync(db, "select count(*) from identity.levee_account_endings"));
        await using var copied = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Owner) { Database = copy }.ConnectionString);
        await using var count = copied.CreateCommand("select count(*) from identity.levee_account_endings");
        Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, await WhoStatusAsync(browser, tokens));
    }

    /// <summary>
    /// As the runtime role: staff's match and a call spending under a domain's grant each come wholly before an ending or wholly
    /// after it, in either order. A match waiting on an ending binds and links nothing; one the ending waits on is undone by it;
    /// a spend the ending waits on commits first; one waiting on the ending finds no standing.
    /// </summary>
    [Fact]
    public async Task Staffs_match_and_a_spend_under_a_domains_grant_come_wholly_before_an_ending_or_after_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, staff: true);
        var proofs = app.Services.GetRequiredService<AccountEndings>();
        var staff = app.Services.GetRequiredService<StaffUnit>();
        var domain = $"d{Guid.NewGuid():N}.example.test";
        await StaffGrantAsync(app, "staff.grant_domain", new { domain });

        async Task<(string Subject, string Address, Guid Grant)> StaffAsync(string name, int n)
        {
            var address = $"{name}@{domain}";
            var subject = await UserAsync(app, address, $"Correct-horse-9{n}");
            await ConfirmedAsync(app, subject, address);
            return (subject, address.ToUpperInvariant(), (await StaffGrantAsync(app, address)).Id);
        }

        Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> OpenAsync() => RuntimeAsync(db);

        async Task<bool> SpendAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string subject) =>
            (bool)(await LastAsync(connection, transaction, "select set_config('levee.subject', $1, true), "
                + "levee_staff_approval_spend($1, null::text, null::text, null::uuid, 'ops.forget', 'platform', 'h', '{}'::jsonb)", subject))!;

        async Task ApprovedAsync(string subject) => await OwnerAsync(db, $$"""
            insert into levee_staff_approval (id, subject, operation, scope, hash, input, approved_at)
              values ('{{Guid.CreateVersion7()}}', '{{subject}}', 'ops.forget', 'platform', 'h', '{}', now())
            """);

        Task<long> LinksAsync(string subject) => OwnerCountAsync(db, $"select count(*) from levee_staff_link where subject = '{subject}'");

        // The ending first: the match waits on its turn, then binds and links nothing.
        var ava = await StaffAsync("ava", 1);
        var (ending, endingIn) = await OpenAsync();
        await EndAsync(ending, endingIn, ava.Subject, await proofs.ProveAsync(ava.Subject, Ct));
        var (matching, matchingIn) = await OpenAsync();
        var matched = MatchAsync(matching, matchingIn, ava.Subject, ava.Address);
        await BlockedOnAsync(db, ending);
        await endingIn.CommitAsync(Ct);
        Assert.Null(await matched);
        await matchingIn.CommitAsync(Ct);
        Assert.Equal(0, await LinksAsync(ava.Subject));
        // Never theirs, so still the address's next account's to claim.
        Assert.Equal(1, await OwnerCountAsync(db, $"select count(*) from levee_staff where id = '{ava.Grant}' and subject is null and revoked_at is null"));

        // The match first: the ending waits on it, then revokes what it bound and removes what it linked.
        var bea = await StaffAsync("bea", 2);
        (matching, matchingIn) = await OpenAsync();
        Assert.NotNull(await MatchAsync(matching, matchingIn, bea.Subject, bea.Address));
        (ending, endingIn) = await OpenAsync();
        var ended = EndAsync(ending, endingIn, bea.Subject, await proofs.ProveAsync(bea.Subject, Ct));
        await TurnWaitedAsync(db, ending, ended);
        await matchingIn.CommitAsync(Ct);
        await ended;
        await endingIn.CommitAsync(Ct);
        Assert.Equal(0, await LinksAsync(bea.Subject));
        Assert.Equal(1, await OwnerCountAsync(db,
            $"select count(*) from levee_staff where id = '{bea.Grant}' and subject = '{bea.Subject}' and revoked_at is not null"));

        // A spend under the domain's grant first: the ending waits for its commit.
        var cy = await StaffAsync("cy", 3);
        await staff.MatchAsync(cy.Subject, [cy.Address], Ct);
        await ApprovedAsync(cy.Subject);
        var (spending, spendingIn) = await OpenAsync();
        var spentFirst = await SpendAsync(spending, spendingIn, cy.Subject);
        (ending, endingIn) = await OpenAsync();
        ended = EndAsync(ending, endingIn, cy.Subject, await proofs.ProveAsync(cy.Subject, Ct));
        await BlockedOnAsync(db, spending);
        await spendingIn.CommitAsync(Ct);
        await ended;
        await endingIn.CommitAsync(Ct);
        Assert.True(spentFirst);
        Assert.Equal(0, await LinksAsync(cy.Subject));

        // The ending first: a spend under the domain's grant waits for it, then finds no standing.
        var dee = await StaffAsync("dee", 4);
        await staff.MatchAsync(dee.Subject, [dee.Address], Ct);
        await ApprovedAsync(dee.Subject);
        (ending, endingIn) = await OpenAsync();
        await EndAsync(ending, endingIn, dee.Subject, await proofs.ProveAsync(dee.Subject, Ct));
        (spending, spendingIn) = await OpenAsync();
        var spend = SpendAsync(spending, spendingIn, dee.Subject);
        await BlockedOnAsync(db, ending);
        await endingIn.CommitAsync(Ct);
        Assert.False(await spend);
        await spendingIn.CommitAsync(Ct);

        foreach (var connection in new[] { ending, matching, spending })
        {
            await connection.DisposeAsync();
        }
    }

    /// <summary>
    /// A subject's turn held shared, as a membership's write holds it, holds up no other shared taker behind its match, its ending
    /// or its finisher: the match takes it shared too, and the ending and the finisher poll for it, never queued. A finisher kept
    /// from it past its wait leaves the ending to the sweep.
    /// </summary>
    [Fact]
    public async Task No_shared_taker_of_a_subjects_turn_waits_behind_its_match_its_ending_or_its_finisher()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, staff: true);
        var endings = app.Services.GetRequiredService<AccountEndings>();
        var address = Address();
        var subject = await UserAsync(app, address, "Correct-horse-95");
        await ConfirmedAsync(app, subject, address);
        var grant = await StaffGrantAsync(app, address);
        const string Shared = "pg_advisory_xact_lock_shared(hashtextextended('levee_account:' || $1, 0))";

        async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldAsync()
        {
            var held = await RuntimeAsync(db);
            await LastAsync(held.Connection, held.Transaction, "select " + Shared, subject);
            return held;
        }

        async Task GrantedAtOnceAsync()
        {
            var (asking, askingIn) = await RuntimeAsync(db);
            await using (asking)
            {
                await LastAsync(asking, askingIn, "select set_config('lock_timeout', '1s', true), " + Shared, subject);
                await askingIn.RollbackAsync(Ct);
            }
        }

        Task<long> FinishedAsync() =>
            OwnerCountAsync(db, $"select count(*) from identity.levee_account_endings where subject = '{subject}' and finished_at is not null");

        var (holding, holdingIn) = await HoldAsync();
        await using (holding)
        {
            var (matching, matchingIn) = await RuntimeAsync(db);
            await using (matching)
            {
                var matched = MatchAsync(matching, matchingIn, subject, address.ToUpperInvariant());
                await TurnWaitedAsync(db, matching, matched);
                await GrantedAtOnceAsync();
                Assert.Equal<object?>(grant.Id, await matched);
                await matchingIn.CommitAsync(Ct);
            }

            var (ending, endingIn) = await RuntimeAsync(db);
            await using (ending)
            {
                var ended = EndAsync(ending, endingIn, subject, await endings.ProveAsync(subject, Ct));
                await TurnWaitedAsync(db, ending, ended);
                await GrantedAtOnceAsync();
                await holdingIn.CommitAsync(Ct);
                await ended;
                await endingIn.CommitAsync(Ct);
            }
        }

        (holding, holdingIn) = await HoldAsync();
        await using (holding)
        {
            await using var finishing = await app.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login).OpenConnectionAsync(Ct);
            var finished = AccountFinisher.FinishAsync(finishing, subject, Ct);
            await TurnWaitedAsync(db, finishing, finished);
            await GrantedAtOnceAsync();
            // Still polling, not given up at its first try: its wait is seconds, a shared taker's grant a moment.
            Assert.False(finished.IsCompleted);
            await finished;
            Assert.Equal(0, await FinishedAsync());
            Assert.NotNull(await FindAsync(app, subject));
            await holdingIn.CommitAsync(Ct);
            await AccountFinisher.FinishAsync(finishing, subject, Ct);
            Assert.Equal(1, await FinishedAsync());
            Assert.Null(await FindAsync(app, subject));
        }
    }

    /// <summary>
    /// A code and a device's approval the provider issued before the ending redeem nothing after it, and a device's refresh token
    /// nothing either: every grant names its sign-in's session, which the ending leaves as it was, so the account is what refuses it.
    /// </summary>
    [Fact]
    public async Task A_code_and_a_devices_grant_issued_before_an_ending_redeem_nothing_after_it()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db);
        var ivy = await UserAsync(app, "ivy.ends@example.test", "Correct-horse-87");
        using var browser = Client(app);
        using var device = Client(app);
        using var polled = Client(app);
        var tokens = await SignInAsync(browser, "ivy.ends@example.test", "Correct-horse-87");
        // A device approved and its tokens taken, and another approved and not yet polled.
        var first = await DeviceAsync(polled, cli);
        using (var approved = await AnswerAsync(browser, first.GetProperty("user_code").GetString()!, allow: true))
        {
            Assert.True(approved.IsSuccessStatusCode || approved.StatusCode == HttpStatusCode.Redirect, approved.StatusCode.ToString());
        }
        var devices = await PollAsync(polled, cli, first);
        Assert.True(devices.TryGetProperty("refresh_token", out _), devices.ToString());
        var second = await DeviceAsync(device, cli);
        using (var approved = await AnswerAsync(browser, second.GetProperty("user_code").GetString()!, allow: true))
        {
            Assert.True(approved.IsSuccessStatusCode || approved.StatusCode == HttpStatusCode.Redirect, approved.StatusCode.ToString());
        }
        // A code issued for the web and not yet redeemed.
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var authorized = await browser.GetAsync($"connect/authorize?client_id=web&response_type=code&scope=openid%20offline_access"
            + $"&redirect_uri={Uri.EscapeDataString(Web)}&code_challenge={challenge}&code_challenge_method=S256&state=s", Ct);
        var code = System.Web.HttpUtility.ParseQueryString(authorized.Headers.Location!.Query)["code"]!;

        Assert.Equal(HttpStatusCode.OK, (await EndMyAccountAsync(browser, tokens)).Status);

        var redeemed = await TokenAsync(browser, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Web), ("client_id", "web"),
            ("client_secret", "web-secret"), ("code_verifier", verifier));
        Assert.Equal("invalid_grant", Error(redeemed));
        Assert.Equal("invalid_grant", Error(await PollAsync(device, cli, second)));
        Assert.Equal("invalid_grant", Error(await TokenAsync(polled, ("grant_type", "refresh_token"),
            ("refresh_token", devices.GetProperty("refresh_token").GetString()!), ("client_id", cli))));
        Assert.Equal(0, await OwnerCountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{ivy}'"));
    }
}
