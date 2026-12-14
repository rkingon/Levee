using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest beyond one browser: a link it keeps brings another browser, or this one after its cookie is cleared, back to the
/// same guest, its key after a <c>#</c> that no server sees, and never past what the guest has become.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The guest's link, made on its provider page for the web registered as <c>web</c>.</summary>
    private static async Task<string> GuestLinkAsync(HttpClient http, string returnUrl = "/drafts")
    {
        using var page = await http.GetAsync($"Identity/Account/Guest?client_id=web&returnUrl={Uri.EscapeDataString(returnUrl)}", Ct);
        Assert.Contains("Make my link", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using var made = await PostAsync(http, "Identity/Account/Guest", null, ("client_id", "web"), ("ReturnUrl", returnUrl));
        Assert.Equal((true, "no-referrer"), (made.Headers.CacheControl?.NoStore, made.Headers.GetValues("Referrer-Policy").Single()));
        return Regex.Match(await made.Content.ReadAsStringAsync(Ct), "value=\"(https://[^\"]+)\"").Groups[1].Value;
    }

    /// <summary>The link opened as a browser opens it: the page without the fragment, then the key its script posts.</summary>
    private static async Task<HttpResponseMessage> ReturnAsync(HttpClient http, string link)
    {
        var (page, key) = (link.Split('#')[0], link.Split('#')[1]);
        using var opened = await http.GetAsync(new Uri(page).PathAndQuery.TrimStart('/'), Ct);
        Assert.Equal((true, "no-referrer"), (opened.Headers.CacheControl?.NoStore, opened.Headers.GetValues("Referrer-Policy").Single()));
        Assert.Contains("<script src=\"/Identity/Account/GuestReturn.js\" defer></script>", await opened.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        return await PostAsync(http, "Identity/Account/GuestReturn", null, ("Key", key));
    }

    /// <summary>The web's sign-in after a return: it asks the provider for the guest this browser came back to, never a new one.</summary>
    private static async Task<HttpResponseMessage> ResumeAsync(HttpClient http, Authorization authorization) =>
        await http.GetAsync(authorization.Url, Ct);

    [Fact]
    public async Task A_guests_link_brings_another_browser_back_to_the_same_guest_and_its_key_never_reaches_a_server_address()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        using var other = Client(app);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await GuestAsync(http)))).Body.GetProperty("subject").GetString()!;

        var link = await GuestLinkAsync(http);
        using var returned = await ReturnAsync(other, link);
        var resume = Authorization.New("&levee_guest=resume");
        var tokens = await RedeemAsync(other, resume, await ResumeAsync(other, resume));
        using var script = await other.GetAsync("Identity/Account/GuestReturn.js", Ct);

        Assert.Matches($"^https://localhost/Identity/Account/GuestReturn#{subject}\\.[A-Za-z0-9_-]{{43}}$", link);
        Assert.Equal("https://web.test/_levee/guest?returnUrl=%2Fdrafts&resume=1", returned.Headers.Location?.ToString());
        Assert.Equal("no-referrer", returned.Headers.GetValues("Referrer-Policy").Single());
        var who = await SendAsync(other, "identity.whoami", new { }, Access(tokens));
        Assert.Equal(("Visitor", subject), (who.Body.GetProperty("kind").GetString(), who.Body.GetProperty("subject").GetString()));
        var code = await script.Content.ReadAsStringAsync(Ct);
        Assert.True(code.IndexOf("history.replaceState", StringComparison.Ordinal) < code.IndexOf("form.submit()", StringComparison.Ordinal));
        Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_new_link_ends_the_last_and_a_guest_merged_or_a_person_signed_in_is_never_taken_by_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        await GuestAsync(http);
        var first = await GuestLinkAsync(http);
        var second = await GuestLinkAsync(http);

        using var stale = Client(app);
        using var refusedOld = await ReturnAsync(stale, first);
        // A browser a person is signed into stays theirs.
        using var person = Client(app);
        var theirs = Address();
        await SendCodeAsync(person, theirs);
        using (var signedIn = await VerifyAsync(person, theirs))
        {
        }
        using var refusedPerson = await ReturnAsync(person, second);
        // Merged into the person who signed in, the guest is gone: its link opens nothing.
        await CodeSignInAsync(http, Address());
        using var merged = Client(app);
        using var refusedMerged = await ReturnAsync(merged, second);

        Assert.Contains("open anything any more", await refusedOld.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("signed in on this browser", await refusedPerson.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("open anything any more", await refusedMerged.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_resuming_with_no_guest_to_take_starts_none()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);

        using var asked = await ResumeAsync(http, Authorization.New("&levee_guest=resume"));

        Assert.Equal("/Identity/Account/Login", At(asked).AbsolutePath);
        Assert.Equal(0L, await CountAsync(db, "select count(*) from identity.levee_guests"));
    }

    [Fact]
    public async Task A_guest_kept_alive_by_its_web_past_its_lifetime_still_comes_back_by_its_link_and_using_it_keeps_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await GuestAsync(http)))).Body.GetProperty("subject").GetString()!;
        var link = await GuestLinkAsync(http);
        await OwnerAsync(db, $"update identity.levee_guests set created_at = now() - interval '31 days' where subject = '{subject}'");

        using var other = Client(app);
        using var returned = await ReturnAsync(other, link);
        await OwnerAsync(db, $"""update identity."OpenIddictTokens" set "ExpirationDate" = now() - interval '1 day' where "Subject" = '{subject}'""");
        await SweepAsync(app);

        Assert.Equal(HttpStatusCode.Redirect, returned.StatusCode);
        Assert.NotNull(await FindAsync(app, subject));
    }

    [Fact]
    public async Task A_registration_one_browser_abandoned_never_touches_the_guest_another_merges_into_the_person_it_proves()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var link = await GuestLinkAsync(http);
        var (abandoned, proved) = (Address(), Address());

        // This browser registers a password and never enters its code; another comes back to the guest by its link, and
        // verifies by a code of its own.
        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", abandoned), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        var untouched = await FindAsync(app, subject);
        var still = await SendAsync(http, "identity.whoami", new { }, Access(guest));
        using var other = Client(app);
        using var returned = await ReturnAsync(other, link);
        await SendCodeAsync(other, proved);
        using var verified = await MovedAsync(other, await VerifyAsync(other, proved));

        Assert.Null(untouched!.PasswordHash);
        Assert.Equal(HttpStatusCode.OK, still.Status);
        var person = (await FindAsync(app, await AccountOfAsync(app, proved)))!;
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{person.Id}"]);
        Assert.Null(person.PasswordHash);
        Assert.Null(await FindAsync(app, subject));
    }
}
