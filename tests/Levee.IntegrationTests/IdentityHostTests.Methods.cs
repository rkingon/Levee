using System.Net;
using Levee.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Sign-in's methods, each the app's declared choice: what's left out has no page, no handler and nothing stored.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task An_app_of_passkeys_and_email_codes_shows_no_password_and_stores_no_hash()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passkeys()));
        using var http = Client(app);
        var address = Address();

        var login = await http.GetStringAsync("Identity/Account/Login", Ct);
        var register = await http.GetStringAsync("Identity/Account/Register", Ct);
        using var password = await http.GetAsync("Identity/Account/Password", Ct);
        using var posted = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", address), ("Password", "Correct-horse-9"));
        var tokens = await CodeSignInAsync(http, address);

        Assert.DoesNotContain("type=\"password\"", login, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"password\"", register, StringComparison.Ordinal);
        Assert.True(login.IndexOf("Sign in with a passkey", StringComparison.Ordinal) < login.IndexOf("Email me a code", StringComparison.Ordinal), "a passkey first");
        Assert.Equal(HttpStatusCode.NotFound, password.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, posted.StatusCode);
        var who = await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        var user = await FindAsync(app, who.Body.GetProperty("subject").GetString()!);
        Assert.Equal((address, true, null), (user!.Email, user.EmailConfirmed, user.PasswordHash));
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => users.AddPasswordAsync(user, "Correct-horse-9"));
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_email_only_app_has_no_register_passkey_or_password_page()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var http = Client(app);

        foreach (var page in new[] { "Identity/Account/Register", "Identity/Account/Passkeys", "Identity/Account/Password", "Identity/Account/ExternalLogin" })
        {
            using var response = await http.GetAsync(page, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("Identity/Account/Login", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_code_is_single_use_and_short_lived()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var http = Client(app);
        var address = Address();

        await SendCodeAsync(http, address);
        var code = Outbox.Last(address);
        using var first = await VerifyAsync(http, address, code);
        await SendCodeAsync(http, address);
        var second = Outbox.Last(address);
        await OwnerAsync(db, $"update identity.levee_sign_in_codes set expires_at = now() - interval '1 second' where address = '{address}'");
        using var expired = await VerifyAsync(http, address, second);
        using var again = await VerifyAsync(http, address, code);

        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Contains("didn't sign you in", WebUtility.HtmlDecode(await expired.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Contains("didn't sign you in", WebUtility.HtmlDecode(await again.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_code_counts_towards_its_accounts_lockout()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var address = Address();
        using (var signUp = Client(app))
        {
            await CodeSignInAsync(signUp, address);
        }
        using var http = Client(app);
        await SendCodeAsync(http, address);
        var right = Outbox.Last(address);
        var wrong = right == "000000" ? "111111" : "000000";

        var answers = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            using var tried = await VerifyAsync(http, address, wrong);
            answers.Add(WebUtility.HtmlDecode(await tried.Content.ReadAsStringAsync(Ct)).Contains("That code isn't right.", StringComparison.Ordinal) ? "wrong" : "other");
        }
        using var locked = await VerifyAsync(http, address, right);
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

        // Answered as any address's wrong code would be, so the page says nothing of an account; the account is locked all the same.
        Assert.Equal(["wrong", "wrong", "wrong", "wrong", "wrong"], answers);
        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        Assert.Contains("didn't sign you in", WebUtility.HtmlDecode(await locked.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.True(await users.IsLockedOutAsync((await scope.ServiceProvider.GetRequiredService<Levee.Identity.Accounts>().HolderAsync(CodeChannel.Email, address, Ct))!));
    }

    [Fact]
    public async Task Every_address_is_answered_alike_and_a_few_codes_go_an_hour()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var http = Client(app);
        var known = Address();
        using (var signUp = Client(app))
        {
            await CodeSignInAsync(signUp, known);
        }
        var refusing = Address();
        Outbox.Refusing[refusing] = true;
        var capped = Address();

        using var toKnown = await SendCodeAsync(http, known);
        using var toUnknown = await SendCodeAsync(http, Address());
        using var toRefusing = await SendCodeAsync(http, refusing);
        var sent = new List<HttpStatusCode>();
        for (var i = 0; i < 7; i++)
        {
            // However it's typed, one mailbox has one hour's codes.
            using var again = await SendCodeAsync(http, i % 2 == 0 ? capped : capped.ToUpperInvariant());
            sent.Add(again.StatusCode);
        }

        Assert.All([toKnown, toUnknown, toRefusing], r => Assert.Equal("/Identity/Account/Code", At(r).AbsolutePath));
        Assert.All(sent, s => Assert.Equal(HttpStatusCode.Redirect, s));
        Assert.Equal(5, Outbox.Codes[capped].Count);
    }

    [Fact]
    public async Task A_codes_send_keeps_no_code_in_the_audit()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var http = Client(app);
        var address = Address();

        await SendCodeAsync(http, address);

        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var audit = new NpgsqlCommand("select input::text from levee_audit where operation = 'identity.send_email_code'", owner);
        var kept = (string)(await audit.ExecuteScalarAsync(Ct))!;
        Assert.DoesNotContain(Outbox.Last(address), kept, StringComparison.Ordinal);
        Assert.Contains(address, kept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_flow_another_tab_starts_after_it_leaves_it_to_be_verified_by_its_own_page()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passkeys()));
        using var http = Client(app);
        var (first, second) = (Address(), Address());

        using var sentFirst = await SendCodeAsync(http, first);
        using var sentSecond = await SendCodeAsync(http, second);
        var flow = System.Web.HttpUtility.ParseQueryString(At(sentFirst).Query)["flow"]!;
        using var verified = await PostAsync(http, "Identity/Account/Code", "Verify", ("Code", Outbox.Last(first)), ("flow", flow));

        Assert.NotEqual(flow, System.Web.HttpUtility.ParseQueryString(At(sentSecond).Query)["flow"]);
        Assert.True(verified.StatusCode == HttpStatusCode.Redirect, WebUtility.HtmlDecode(await verified.Content.ReadAsStringAsync(Ct)));
        Assert.Single(Outbox.Codes[first]);
    }

    [Fact]
    public async Task A_password_with_a_second_factor_signs_in_only_with_its_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)));
        using var http = Client(app);
        var address = Address();
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var made = new IdentityUser { UserName = "dee", Email = address, EmailConfirmed = true };
            Assert.True((await users.CreateAsync(made, "Correct-horse-5")).Succeeded);
        }
        var authorization = Authorization.New();
        using var first = await http.GetAsync(authorization.Url, Ct);
        var back = System.Web.HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;

        using var password = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", address), ("Password", "Correct-horse-5"), ("ReturnUrl", back));
        using var before = await http.GetAsync(back.TrimStart('/'), Ct);
        // A code sent to sign in can't stand for the second factor's.
        using (var other = Client(app))
        {
            await SendCodeAsync(other, address);
        }
        using var signInCode = await VerifyAsync(http, address);
        await PostAsync(http, "Identity/Account/Login", "Password", ("Name", address), ("Password", "Correct-horse-5"), ("ReturnUrl", back));
        using var secondFactor = await VerifyAsync(http, address);
        using var after = await http.GetAsync(back.TrimStart('/'), Ct);

        Assert.Equal("/Identity/Account/Code", At(password).AbsolutePath);
        Assert.Equal("/Identity/Account/Login", At(before).AbsolutePath);
        Assert.Contains("That code isn't right.", WebUtility.HtmlDecode(await signInCode.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, secondFactor.StatusCode);
        Assert.True((await RedeemAsync(http, authorization, after)).TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task A_second_factors_pending_sign_in_never_becomes_another_addresss()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)));
        using var http = Client(app);
        var (victim, attacker) = (Address(), Address());
        string id;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var made = new IdentityUser { UserName = "eve-target", Email = victim, EmailConfirmed = true };
            Assert.True((await users.CreateAsync(made, "Correct-horse-6")).Succeeded);
            id = made.Id;
        }

        await PostAsync(http, "Identity/Account/Login", "Password", ("Name", victim), ("Password", "Correct-horse-6"), ("ReturnUrl", "/"));
        await SendCodeAsync(http, attacker);
        using var verified = await VerifyAsync(http, attacker);

        // The attacker's code signs in the attacker's own address, never the account the password named.
        var target = await FindAsync(app, id);
        using var looking = app.Services.CreateScope();
        var holder = await looking.ServiceProvider.GetRequiredService<Levee.Identity.Accounts>().HolderAsync(CodeChannel.Email, attacker, Ct);
        Assert.Equal((victim, true), (target!.Email, target.EmailConfirmed));
        Assert.NotEqual(id, holder?.Id);
    }

    [Fact]
    public async Task A_sign_in_method_declared_wrong_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();
        Action<SignInMethods>[] wrong =
        [
            m => m.Passwords(secondFactor: true),
            m => m.Guests(p => new KeepGuestWork(p.Partition, p.Member)),
            m => m.Passkeys().ExternalLogins(),
            m => m.EmailCodes(code => new SendCodeOpenly(code.Address, code.Code, $"Your code is {code.Code}")),
            m => m.EmailCodes(code => new KeepGuestWork(code.Address, code.Code)).Passkeys(),
        ];

        for (var i = 0; i < wrong.Length; i++)
        {
            var refused = await Record.ExceptionAsync(() => HostAsync(db, wrong[i]));
            Assert.True(refused is InvalidOperationException { Message: var message } && message.Contains("Fix:", StringComparison.Ordinal), $"{i}: {refused}");
        }
    }

    private static async Task OwnerAsync(Database db, string sql)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, owner);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
