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
}
