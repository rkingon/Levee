using System.Net;
using System.Text.Json;
using Levee.Identity;
using Levee.Identity.Pages.Account;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest signing up, by a password, a passkey or a code: the account is made apart from the guest, which merges into it
/// only once the app admits the person to the client; refused, the guest is as it was, and nothing was attached to it.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void KeptGuests(SignInMethods m) => m.Guests(p => new KeepGuestWork(p.Partition, p.Member));

    private static async Task<string> AccountNamedAsync(WebApplication app, string name)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByNameAsync(name))!.Id;
    }

    [Fact]
    public async Task A_guests_password_sign_up_a_client_refuses_keeps_the_guest_and_its_next_sign_in_merges_it()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            KeptGuests(m.Passwords().Passkeys());
            Decided(m);
        });
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        var (name, password) = ($"ada{Guid.NewGuid():N}", "Correct-horse-41");

        using var refused = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", name), ("Password", password), ("ReturnUrl", For("members")));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountNamedAsync(app, name);
        Staffing.FailingClients["members"] = true;
        using var unanswered = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", name), ("Password", password), ("ReturnUrl", For("members")));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var admitted = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", name), ("Password", password), ("ReturnUrl", For("web")));

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.NotEqual(subject, account);
        Assert.Contains("couldn't be kept just now", await TextAsync(unanswered), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.Null(await FindAsync(app, subject));
    }

    [Fact]
    public async Task A_guests_password_sign_up_by_a_code_touches_the_guest_before_its_code_and_after_a_refusal_not_at_all()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.Passwords());
            Decided(m);
        });
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        var address = Address();

        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-41"),
            ("ReturnUrl", For("members")));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var refused = await VerifyAsync(http, address);
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountOfAsync(app, address);
        using var sent = await SendCodeAsync(http, address, For("web"));
        using var admitted = await VerifyAsync(http, address);

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.NotEqual(subject, account);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.NotNull((await FindAsync(app, account))!.PasswordHash);
    }

    [Fact]
    public async Task A_guests_passkey_sign_up_a_client_refuses_keeps_the_guest_and_its_next_sign_in_merges_it()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            KeptGuests(m.Passkeys());
            Decided(m);
        });
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        var authenticator = new SoftwareAuthenticator("localhost");
        var name = $"bo{Guid.NewGuid():N}";

        var refused = await PasskeyAsync(http, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", name),
            options => authenticator.Create(options, "https://localhost"), For("members"));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountNamedAsync(app, name);
        var admitted = await PasskeyAsync(http, "Identity/Account/Login", "PasskeyOptions", "Passkey", null,
            options => authenticator.Get(options, "https://localhost"), For("web"));

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.NotEqual(subject, account);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    [Fact]
    public async Task A_guests_code_to_a_new_address_a_client_refuses_or_cant_answer_keeps_the_guest_and_its_next_sign_in_merges_it()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            Guests(m);
            Decided(m);
        });
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        var address = Address();

        Staffing.FailingClients["members"] = true;
        using (var sent = await SendCodeAsync(http, address, For("members")))
        {
        }
        using var unanswered = await VerifyAsync(http, address);
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountOfAsync(app, address);
        using (var sent = await SendCodeAsync(http, address, For("members")))
        {
        }
        using var refused = await VerifyAsync(http, address);
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        using var admitted = await VerifyAsync(http, address);

        Assert.Contains("couldn't be kept just now", await TextAsync(unanswered), StringComparison.Ordinal);
        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.NotEqual(subject, account);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.Null(await FindAsync(app, subject));
    }

    [Fact]
    public async Task A_guests_passkey_sign_up_by_a_code_is_decided_for_the_client_past_the_passkeys_page_and_the_passkey_is_the_accounts()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.Passkeys());
            Decided(m);
        });
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        var address = Address();
        static string Adding(string back) => "/Identity/Account/Passkeys?add=1&returnUrl=" + Uri.EscapeDataString(back);

        using (var sent = await SendCodeAsync(http, address, Adding(For("members"))))
        {
        }
        using var refused = await VerifyAsync(http, address);
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using (var sent = await SendCodeAsync(http, address, Adding(For("web"))))
        {
        }
        using var admitted = await VerifyAsync(http, address);
        var authenticator = new SoftwareAuthenticator("localhost");
        var added = await PasskeyAsync(http, "Identity/Account/Passkeys", "Options", "Add", null, options => authenticator.Create(options, "https://localhost"));
        var account = await AccountOfAsync(app, address);

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Passkeys?add=1", admitted.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.Single(await users.GetPasskeysAsync((await users.FindByIdAsync(account))!));
    }

    /// <summary>
    /// What an earlier release's password registration left: the password on the guest itself, and the code's flow naming the
    /// guest, sealed as that release sealed it. Answers the code.
    /// </summary>
    private static void EarlierRegistration(WebApplication app) => app.MapPost("/Identity/earlier-registration", async (HttpContext http) =>
    {
        var form = await http.Request.ReadFormAsync();
        var (guest, address, back) = (form["guest"].ToString(), form["address"].ToString(), form["returnUrl"].ToString());
        var users = http.RequestServices.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True((await users.AddPasswordAsync((await users.FindByIdAsync(guest))!, "Correct-horse-41")).Succeeded);
        var issued = (await http.RequestServices.GetRequiredService<SignInCodeStore>().IssueAsync(CodeChannel.Email, address, CodePurpose.SignIn, null, 10, 10, Ct))!;
        var flow = new CodeFlow(CodeChannel.Email, address, CodePurpose.SignIn, issued.Challenge, back, guest);
        var sealedFlow = http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.CodeFlow").ToTimeLimitedDataProtector()
            .Protect(JsonSerializer.Serialize(flow), TimeSpan.FromMinutes(15));
        http.Response.Cookies.Append(".Levee.Identity.Code", sealedFlow, new CookieOptions { HttpOnly = true, Secure = true, Path = "/Identity" });
        return issued.Code.Code;
    }).AllowAnonymous();

    private static async Task<string> EarlierRegistrationAsync(HttpClient http, string guest, string address, string returnUrl)
    {
        using var made = await http.PostAsync("Identity/earlier-registration", new FormUrlEncodedContent(
            [KeyValuePair.Create("guest", guest), KeyValuePair.Create("address", address), KeyValuePair.Create("returnUrl", returnUrl)]), Ct);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        return await made.Content.ReadAsStringAsync(Ct);
    }

    [Fact]
    public async Task An_earlier_releases_password_registration_on_the_guest_merges_it_once_admitted_and_a_refusal_leaves_the_browser_the_guests()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.Passwords());
            Decided(m);
        }, map: EarlierRegistration);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        var held = Address();
        string holder;
        using (var before = Client(app))
        {
            holder = await SubjectOfAsync(before, await CodeSignInAsync(before, held));
        }

        // Its code verified for a client that refuses a first-time person: the browser is the guest's again.
        var code = await EarlierRegistrationAsync(http, subject, address, For("members"));
        using var refused = await VerifyAsync(http, address, code);
        var resumed = await SubjectOfAsync(http, await GuestAsync(http));
        var account = await AccountOfAsync(app, address);
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        using var admitted = await VerifyAsync(http, address);
        // Another guest's, whose code is to an address an account holds: merged into that account.
        using var other = Client(app);
        var second = await SubjectOfAsync(other, await GuestAsync(other));
        var heldCode = await EarlierRegistrationAsync(other, second, held, For("web"));
        using var into = await VerifyAsync(other, held, heldCode);

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(subject, resumed);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.Equal(HttpStatusCode.Redirect, into.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{second}->{holder}"]);
    }

    [Fact]
    public async Task An_earlier_releases_password_registration_merges_its_guest_with_a_person_signed_in_on_the_browser_meanwhile()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), map: EarlierRegistration);
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var person = await UserAsync(app, email, password);
        await ConfirmedAsync(app, person, email);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();

        var code = await EarlierRegistrationAsync(http, subject, address, "/");
        using (var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", "/")))
        {
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        }
        using var verified = await VerifyAsync(http, address, code);
        var account = await AccountOfAsync(app, address);

        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        Assert.Equal(account, await SubjectOfAsync(http, await AuthorizedAsync(http)));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.EndsWith("->" + person, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_credential_an_earlier_release_left_on_a_guest_signs_no_one_in_and_counts_no_failure_on_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => KeptGuests(m.Passwords().Passkeys()));
        using var http = Client(app);
        var (live, merged) = (await SubjectOfAsync(http, await GuestAsync(http)), await SubjectOfAsync(http, await GuestAsync(Client(app))));
        var names = (Live: $"live{Guid.NewGuid():N}", Merged: $"merged{Guid.NewGuid():N}");
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            foreach (var (subject, name) in new[] { (live, names.Live), (merged, names.Merged) })
            {
                var guest = (await users.FindByIdAsync(subject))!;
                guest.UserName = name;
                Assert.True((await users.UpdateAsync(guest)).Succeeded);
                Assert.True((await users.AddPasswordAsync(guest, "Correct-horse-41")).Succeeded);
            }
        }
        // Merged away, its account not yet deleted.
        await OwnerAsync(db, $"update identity.levee_guests set member = '{live}', proof = 'web:x:y', decided_at = now(), promoted_at = now(), deleted_at = now() where subject = '{merged}'");

        using var right = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", names.Live), ("Password", "Correct-horse-41"), ("ReturnUrl", "/"));
        using var wrong = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", names.Live), ("Password", "Wrong-horse-41"), ("ReturnUrl", "/"));
        using var gone = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", names.Merged), ("Password", "Correct-horse-41"), ("ReturnUrl", "/"));

        foreach (var page in new[] { right, wrong, gone })
        {
            Assert.Contains("That username or password isn't right.", await TextAsync(page), StringComparison.Ordinal);
        }
        Assert.Equal(0, (await FindAsync(app, live))!.AccessFailedCount);
    }

    [Fact]
    public async Task An_earlier_releases_promotion_in_place_finished_twice_ends_the_guests_sessions_once_never_the_persons()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        await OwnerAsync(db, $"""
            update identity.levee_guests set member = subject, proof = '{Accounts.Proof(CodeChannel.Email, address)}', decided_at = now() - interval '10 minutes'
            where subject = '{subject}'
            """);
        GuestRow stale;
        using (var scope = app.Services.CreateScope())
        {
            stale = (await scope.ServiceProvider.GetRequiredService<GuestStore>().FindAsync(subject, Ct))!;
        }

        await SweepAsync(app);
        using var person = Client(app);
        var tokens = await CodeSignInAsync(person, address);
        Finished again;
        using (var scope = app.Services.CreateScope())
        {
            again = await scope.ServiceProvider.GetRequiredService<Accounts>().ResumeAsync(stale, (await FindAsync(app, subject))!, Ct);
        }

        Assert.Equal(Finished.Done, again);
        Assert.Equal(subject, await SubjectOfAsync(person, tokens));
        Assert.True((await RefreshedAsync(person, tokens, "web")).TryGetProperty("access_token", out _));
        Assert.Equal(subject, await SubjectOfAsync(person, await AuthorizedAsync(person)));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{subject}"]);
    }

    [Fact]
    public async Task A_sign_in_whose_guest_another_merged_while_it_waited_signs_in_without_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address))
        {
        }

        HttpResponseMessage verified;
        await using (var row = new NpgsqlConnection(db.Owner))
        {
            await row.OpenAsync(Ct);
            await using var held = await row.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand($"select 1 from identity.levee_guests where subject = '{subject}' for update", row, held))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            var verifying = VerifyAsync(http, address);
            await BlockedOnAsync(db, row);
            // Another browser's sign-in, by the guest's link, merged it meanwhile.
            await using (var merge = new NpgsqlCommand($"""
                update identity.levee_guests set member = 'another', proof = 'email:another@example.test', decided_at = now(), promoted_at = now(), deleted_at = now()
                where subject = '{subject}'
                """, row, held))
            {
                await merge.ExecuteNonQueryAsync(Ct);
            }
            await held.CommitAsync(Ct);
            verified = await verifying;
        }

        using (verified)
        {
            var account = await AccountOfAsync(app, address);
            Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
            Assert.Equal(account, await SubjectOfAsync(http, await AuthorizedAsync(http)));
            Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
        }
    }
}
