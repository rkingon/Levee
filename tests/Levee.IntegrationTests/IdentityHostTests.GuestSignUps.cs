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
/// A guest signing up, by a password, a passkey or a code: the account is made apart from the guest, which moves into it at
/// the sign-in's last step, only once the app admits the person to the client there; refused, the guest is as it was, and
/// nothing was attached to it.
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

        using var refused = await MovedAsync(http,
            await PostAsync(http, "Identity/Account/Register", "Password", ("Name", name), ("Password", password), ("ReturnUrl", For("members"))));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountNamedAsync(app, name);
        Staffing.FailingClients["members"] = true;
        using var unanswered = await MovedAsync(http,
            await PostAsync(http, "Identity/Account/Login", "Password", ("Name", name), ("Password", password), ("ReturnUrl", For("members"))));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var admitted = await MovedAsync(http,
            await PostAsync(http, "Identity/Account/Login", "Password", ("Name", name), ("Password", password), ("ReturnUrl", For("web"))));

        Assert.Equal("access_denied", ClientError(refused));
        Assert.NotEqual(subject, account);
        Assert.Contains("couldn't be finished just now", await TextAsync(unanswered), StringComparison.Ordinal);
        Assert.Null(ClientError(admitted));
        Assert.StartsWith(Web, admitted.Headers.Location!.ToString(), StringComparison.Ordinal);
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
        using var refused = await MovedAsync(http, await VerifyAsync(http, address));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountOfAsync(app, address);
        using var sent = await SendCodeAsync(http, address, For("web"));
        using var admitted = await MovedAsync(http, await VerifyAsync(http, address));

        Assert.Equal("access_denied", ClientError(refused));
        Assert.NotEqual(subject, account);
        Assert.Null(ClientError(admitted));
        Assert.StartsWith(Web, admitted.Headers.Location!.ToString(), StringComparison.Ordinal);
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

        using var refused = await MovedAsync(http, await PasskeyAsync(http, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", name),
            options => authenticator.Create(options, "https://localhost"), For("members")));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountNamedAsync(app, name);
        using var admitted = await MovedAsync(http, await PasskeyAsync(http, "Identity/Account/Login", "PasskeyOptions", "Passkey", null,
            options => authenticator.Get(options, "https://localhost"), For("web")));

        Assert.Equal("access_denied", ClientError(refused));
        Assert.NotEqual(subject, account);
        Assert.Null(ClientError(admitted));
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
        using var unanswered = await MovedAsync(http, await VerifyAsync(http, address));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        var account = await AccountOfAsync(app, address);
        using (var sent = await SendCodeAsync(http, address, For("members")))
        {
        }
        using var refused = await MovedAsync(http, await VerifyAsync(http, address));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        using var admitted = await MovedAsync(http, await VerifyAsync(http, address));

        Assert.Contains("couldn't be finished just now", await TextAsync(unanswered), StringComparison.Ordinal);
        Assert.Equal("access_denied", ClientError(refused));
        Assert.NotEqual(subject, account);
        Assert.Null(ClientError(admitted));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.Null(await FindAsync(app, subject));
    }

    [Fact]
    public async Task A_guests_passkey_sign_up_by_a_code_adds_the_passkey_to_its_account_past_the_passkeys_page_and_moves_the_guest_at_the_authorization()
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
        // The passkeys page past the code (its add skipped), then the authorization, which refuses: nothing moved.
        using var refusedAdding = await VerifyAsync(http, address);
        using var skipped = await http.GetAsync(System.Web.HttpUtility.ParseQueryString(At(refusedAdding).Query)["returnUrl"]!.TrimStart('/'), Ct);
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using (var sent = await SendCodeAsync(http, address, Adding(For("web"))))
        {
        }
        using var admitted = await VerifyAsync(http, address);
        var authenticator = new SoftwareAuthenticator("localhost");
        using var added = await EnrolledAsync(http, At(admitted), authenticator);
        using var moved = await MovedAsync(http, added);
        var account = await AccountOfAsync(app, address);

        Assert.StartsWith("/Identity/Account/Passkeys?add=1", refusedAdding.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("access_denied", ClientError(skipped));
        Assert.StartsWith("/Identity/Account/Passkeys?add=1", admitted.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Null(ClientError(moved));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.Single(await users.GetPasskeysAsync((await users.FindByIdAsync(account))!));
    }

    /// <summary>
    /// A passkey added on the Passkeys page a sign-in carrying a guest goes on through (its move named there), to the person it
    /// proved: the page's own options and add, as its form posts them.
    /// </summary>
    private static async Task<HttpResponseMessage> EnrolledAsync(HttpClient http, Uri page, SoftwareAuthenticator authenticator)
    {
        var query = System.Web.HttpUtility.ParseQueryString(page.Query);
        (string, string)[] carried = [("Add", "true"), ("ReturnUrl", query["returnUrl"]!), (GuestMoveFlow.Parameter, query[GuestMoveFlow.Parameter]!)];
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        using var request = new HttpRequestMessage(HttpMethod.Post, "Identity/Account/Passkeys?handler=Options")
        {
            Content = new FormUrlEncodedContent(carried.Select(c => KeyValuePair.Create(c.Item1, c.Item2))),
        };
        request.Headers.Add("RequestVerificationToken", token);
        using var options = await http.SendAsync(request, Ct);
        Assert.True(options.IsSuccessStatusCode, await options.Content.ReadAsStringAsync(Ct));
        var credential = authenticator.Create(JsonDocument.Parse(await options.Content.ReadAsStringAsync(Ct)).RootElement, "https://localhost");
        return await PostAsync(http, "Identity/Account/Passkeys", "Add", [.. carried, ("Credential", credential)]);
    }

    [Fact]
    public async Task A_password_naming_a_guest_by_its_user_name_signs_no_one_in_and_counts_no_failure_on_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => KeptGuests(m.Passwords().Passkeys()));
        using var http = Client(app);
        var (live, merged) = (await SubjectOfAsync(http, await GuestAsync(http)), await SubjectOfAsync(http, await GuestAsync(Client(app))));
        // Merged away, its account not yet deleted.
        await OwnerAsync(db, $"update identity.levee_guests set member = '{live}', proof = 'web:x:y', decided_at = now(), promoted_at = now(), deleted_at = now() where subject = '{merged}'");

        // A guest's user name is its id.
        using var named = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", live), ("Password", "Correct-horse-41"), ("ReturnUrl", "/"));
        using var gone = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", merged), ("Password", "Correct-horse-41"), ("ReturnUrl", "/"));

        foreach (var page in new[] { named, gone })
        {
            Assert.Contains("That username or password isn't right.", await TextAsync(page), StringComparison.Ordinal);
        }
        Assert.Equal(0, (await FindAsync(app, live))!.AccessFailedCount);
    }

    [Fact]
    public async Task A_sign_in_whose_guest_another_moved_before_its_last_step_signs_in_without_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address))
        {
        }

        using var verified = await VerifyAsync(http, address);
        // Another browser's sign-in, by the guest's link, moved it meanwhile.
        await OwnerAsync(db, $"update identity.levee_guests set promoted_at = now(), deleted_at = now() where subject = '{subject}'");
        using var finished = await MovedAsync(http, verified);

        var account = await AccountOfAsync(app, address);
        Assert.StartsWith(SignInPages.Finish, verified.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("/", finished.Headers.Location?.ToString());
        Assert.Equal(account, await SubjectOfAsync(http, await AuthorizedAsync(http)));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
        Assert.Equal(["cancelled"], await MovesAsync(app, subject));
    }
}
