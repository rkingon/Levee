using System.Net;
using System.Web;

namespace Levee.IntegrationTests;

/// <summary>
/// An authorization asking for a fresh login goes on for the sign-in made on the provider's pages for it, never for whichever
/// cookie the browser presents by the time it comes back (another tab's sign-in, made meanwhile).
/// </summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task An_authorization_asking_for_a_fresh_login_is_answered_for_its_own_sign_in_never_another_tabs_made_meanwhile()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var browser = Client(host);
        var (ada, bea) = (Address(), Address());
        var authorization = Authorization.New("&prompt=login", client: "funnel");

        using var first = await browser.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
        using var sent = await SendCodeAsync(browser, ada, back);
        // Ada signed in for it; its way back waits while another tab signs Bea in at the provider.
        using var proved = await VerifyAsync(browser, ada);
        using (await SendCodeAsync(browser, bea))
        using (await VerifyAsync(browser, bea))
        {
        }
        using var returned = await browser.GetAsync(proved.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Equal("/Identity/Account/Login", At(returned).AbsolutePath);
        // Asked again: Ada signs in for it once more, and the code is hers, proved for this authorization.
        var again = HttpUtility.ParseQueryString(At(returned).Query)["ReturnUrl"]!;
        using var resent = await SendCodeAsync(browser, ada, again);
        using var reproved = await VerifyAsync(browser, ada);
        using var coded = await browser.GetAsync(reproved.Headers.Location!.ToString().TrimStart('/'), Ct);
        var person = Access(await RedeemAsync(browser, authorization, coded));
        var adaSubject = await AccountOfAsync(host, ada);
        Assert.Equal(adaSubject, await SubjectAsync(host, person));
        var (guest, guestToken) = await WebGuestTokenAsync(Client(host), host);
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(Client(host), person, guestToken, guest, NewTransfer(), Now()));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{adaSubject}"]);
    }

    [Fact]
    public async Task A_persons_token_whose_authorization_proved_no_sign_in_for_it_merges_no_guest()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var browser = Client(host);
        var since = Now();
        await CodeSignInAsync(browser, Address(), client: "funnel");
        // Signed in already: the next authorization is answered from the cookie, no sign-in made for it.
        var authorization = Authorization.New(client: "funnel");
        using var answered = await browser.GetAsync(authorization.Url, Ct);
        var person = Access(await RedeemAsync(browser, authorization, answered));
        var (guest, guestToken) = await WebGuestTokenAsync(Client(host), host);

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(Client(host), person, guestToken, guest, NewTransfer(), since));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest + "->", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_external_sign_ins_callback_signs_in_for_its_own_return_never_another_tabs_answer_arrived_since()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        using var http = Client(app);
        async Task<HttpResponseMessage> StartAsync(string who, string returnUrl)
        {
            http.DefaultRequestHeaders.Remove("X-Test-Login");
            http.DefaultRequestHeaders.Add("X-Test-Login", $"{Guid.NewGuid():N}|{who}");
            return await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", returnUrl));
        }

        // Ada's tab is sent back to its callback; before it follows, Bea's tab's answer is the browser's external cookie.
        using var ada = await StartAsync("Ada", "/for-ada");
        using var bea = await StartAsync("Bea", "/for-bea");
        using var adas = await http.GetAsync(ada.Headers.Location!.ToString().TrimStart('/'), Ct);
        var adasPage = await adas.Content.ReadAsStringAsync(Ct);

        Assert.Contains("The sign-in with that provider didn", adasPage, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Nonce\"", adasPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_external_sign_ins_for_the_same_return_are_each_their_own_challenges()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        using var http = Client(app);
        async Task<HttpResponseMessage> StartAsync(string who)
        {
            http.DefaultRequestHeaders.Remove("X-Test-Login");
            http.DefaultRequestHeaders.Add("X-Test-Login", $"{Guid.NewGuid():N}|{who}");
            return await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", "/"));
        }

        using var ada = await StartAsync("Ada");
        using var bea = await StartAsync("Bea");
        using var adas = await http.GetAsync(ada.Headers.Location!.ToString().TrimStart('/'), Ct);
        var adasPage = await adas.Content.ReadAsStringAsync(Ct);

        Assert.Contains("The sign-in with that provider didn", adasPage, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Nonce\"", adasPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_authorization_whose_way_back_brings_one_sign_ins_proof_is_never_answered_for_another_tabs_cookie()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var browser = Client(host);
        var (ada, bea) = (Address(), Address());
        var authorization = Authorization.New(client: "funnel");

        using var first = await browser.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
        using var sent = await SendCodeAsync(browser, ada, back);
        using var proved = await VerifyAsync(browser, ada);
        using (await SendCodeAsync(browser, bea))
        using (await VerifyAsync(browser, bea))
        {
        }
        using var returned = await browser.GetAsync(proved.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Equal("/Identity/Account/Login", At(returned).AbsolutePath);
    }
}
