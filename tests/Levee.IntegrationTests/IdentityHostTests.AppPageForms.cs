using System.Net;
using System.Text.Json;
using System.Web;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Each form the app's own sign-in pages render, posted as the browser posts it: Levee's handler behind it does what it does
/// behind Levee's own page, under the antiforgery field the Host names, and a form whose token no longer holds is the app's
/// page again. A Razor Page of the app's at a page's path is its own, whatever component is named there.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Browser = "https://localhost";

    /// <summary>The app's passkeys page, saying what Levee's says: why, where the offer goes on to, or where to sign in again.</summary>
    private sealed class AppPasskeys : LeveePage<PasskeysState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => AppLayout(builder, "App passkeys", Said(State.Error)
            + Link("not-now", State.NotNow) + Link("again", State.SignInAgain), b =>
            {
                Form(b, State.Add, "add", "");
                foreach (var (passkey, i) in State.Passkeys.Select((p, i) => (p, i)))
                {
                    Form(b, passkey.Remove, $"remove{i}", "");
                }
            });

        private static string Link(string id, string? href) => href is null ? "" : $"""<a id="{id}" href="{WebUtility.HtmlEncode(href)}">{id}</a>""";
    }

    private static async Task<string> PageAsync(HttpClient http, HttpResponseMessage redirected) =>
        await http.GetStringAsync(At(redirected).PathAndQuery.TrimStart('/'), Ct);

    [Fact]
    public async Task A_code_is_sent_again_and_entered_on_the_apps_own_code_page_and_signs_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes, identity: o =>
        {
            o.Pages.Login<AppLogin>();
            o.Pages.Code<Marked<CodeState>>();
        });
        using var http = Client(app);
        var address = Address();
        var authorization = Authorization.New();
        using var first = await http.GetAsync(authorization.Url, Ct);

        using var sent = await SubmitAsync(http, RenderedForm(await PageAsync(http, first), "id", "email"), Browser, ("Address", address));
        var codePage = await PageAsync(http, sent);
        var sendAgain = RenderedForm(codePage, "id", nameof(CodeState.SendAgain));
        using var again = await SubmitAsync(http, sendAgain, Browser);
        var verify = RenderedForm(await PageAsync(http, again), "id", nameof(CodeState.Verify));
        using var verified = await SubmitAsync(http, verify, Browser, ("Code", Outbox.Last(address)));
        using var coded = await http.GetAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct);
        var tokens = await RedeemAsync(http, authorization, coded);

        Assert.Contains("<h1>App Code</h1>", codePage, StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Code", At(again).AbsolutePath);
        Assert.NotEqual(HttpUtility.ParseQueryString(At(sent).Query)["flow"], HttpUtility.ParseQueryString(At(again).Query)["flow"]);
        Assert.Equal(HttpUtility.ParseQueryString(At(sent).Query)["flow"], sendAgain.Hidden.Single(h => h.Key == "flow").Value);
        Assert.Equal(HttpUtility.ParseQueryString(At(again).Query)["flow"], verify.Hidden.Single(h => h.Key == "flow").Value);
        Assert.Equal(2, Outbox.Codes[address].Count);
        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        var who = await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal(await AccountOfAsync(app, address), who.Body.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task A_device_is_allowed_and_denied_on_the_apps_own_device_page()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db, identity: o => o.Pages.Device<Marked<DeviceState>>());
        using var device = Client(app);
        using var browser = Client(app);
        var id = await UserAsync(app, "eve@example.test", "Correct-horse-5");
        await SignInAsync(browser, "eve@example.test", "Correct-horse-5");

        async Task<HttpResponseMessage> AnswerAsync(JsonElement asked, string decision)
        {
            var page = await browser.GetStringAsync($"Identity/Account/Device?{DeviceState.CodeField}={Uri.EscapeDataString(asked.GetProperty("user_code").GetString()!)}", Ct);
            Assert.Contains("<h1>App Device</h1>", page, StringComparison.Ordinal);
            return await SubmitAsync(browser, RenderedForm(page, "id", nameof(DeviceState.Approve)), Browser, (DeviceState.DecisionField, decision));
        }
        var allowed = await DeviceAsync(device, cli);
        var denied = await DeviceAsync(device, cli);
        using var allowing = await AnswerAsync(allowed, DeviceState.Allow);
        using var denying = await AnswerAsync(denied, DeviceState.Deny);

        Assert.Equal(HttpStatusCode.Redirect, allowing.StatusCode);
        var tokens = await PollAsync(device, cli, allowed);
        var who = await SendAsync(device, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal($"Person:{id}", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}");
        Assert.Equal("access_denied", (await PollAsync(device, cli, denied)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_login_is_linked_and_confirmed_or_declined_on_the_apps_own_external_login_page()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded,
            identity: o => o.Pages.ExternalLogin<Marked<ExternalLoginState>>());
        var (address, confirmed, declined) = (Address(), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        using (var first = Client(app))
        {
            using var sent = await SendCodeAsync(first, address);
            using var signedUp = await VerifyAsync(first, address);
        }

        // Linked from the app's page, signed into the account it goes to, then that account's answer on the app's page again.
        async Task<HttpResponseMessage> AnsweredAsync(string key, string answer)
        {
            using var http = ExternalClient(app, key, "Ada");
            using var asked = await ExternalAsync(http, "/after");
            var placing = await asked.Content.ReadAsStringAsync(Ct);
            Assert.Contains("<h1>App ExternalLogin</h1>", placing, StringComparison.Ordinal);
            using var link = await SubmitAsync(http, RenderedForm(placing, "id", nameof(ExternalLoginState.Link)), Browser);
            Assert.Equal(("/Identity/Account/Login", "/after"), (At(link).AbsolutePath, HttpUtility.ParseQueryString(At(link).Query)["returnUrl"]));
            Assert.Contains("to add Test to it", await PageAsync(http, link), StringComparison.Ordinal);
            using var sent = await SendCodeAsync(http, address, "/after");
            using var signedIn = await VerifyAsync(http, address);
            var confirming = await PageAsync(http, signedIn);
            Assert.Contains("<h1>App ExternalLogin</h1>", confirming, StringComparison.Ordinal);
            return await SubmitAsync(http, RenderedForm(confirming, "id", answer), Browser);
        }
        using var added = await AnsweredAsync(confirmed, nameof(ExternalLoginState.Add));
        using var notAdded = await AnsweredAsync(declined, nameof(ExternalLoginState.Decline));

        Assert.Equal("/after", added.Headers.Location?.ToString());
        Assert.Equal(await AccountOfAsync(app, address), await HolderOfAsync(app, confirmed));
        Assert.Equal("/after", notAdded.Headers.Location?.ToString());
        Assert.Null(await HolderOfAsync(app, declined));
        Assert.Single(await LoginsAsync(app, await AccountOfAsync(app, address)));
    }

    [Fact]
    public async Task Logins_are_added_and_removed_and_a_password_set_on_the_apps_own_pages()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords().ExternalLogins()), services: TestProviderAdded, identity: o =>
        {
            o.Pages.Logins<Marked<LoginsState>>();
            o.Pages.Password<Marked<PasswordState>>();
        });
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        using var http = ExternalClient(app, key, "Ada");
        using (await SendCodeAsync(http, address))
        using (await VerifyAsync(http, address))
        {
        }
        using var elsewhere = Client(app);
        using (await SendCodeAsync(elsewhere, address))
        using (await VerifyAsync(elsewhere, address))
        {
        }

        using var adding = await SubmitAsync(http, RenderedForm(await http.GetStringAsync("Identity/Account/Logins", Ct), "id", "Add0.Form"), Browser);
        using var back = await http.GetAsync(adding.Headers.Location!.ToString().TrimStart('/'), Ct);
        var added = await HolderOfAsync(app, key);
        using var removed = await SubmitAsync(http, RenderedForm(await http.GetStringAsync("Identity/Account/Logins", Ct), "id", "Logins0.Remove"), Browser);
        using var afterwards = await http.GetAsync("Identity/Account/Logins", Ct);
        using var endedElsewhere = await elsewhere.GetAsync("Identity/Account/Logins", Ct);
        var password = await http.GetStringAsync("Identity/Account/Password", Ct);
        using var saved = await SubmitAsync(http, RenderedForm(password, "id", nameof(PasswordState.Save)), Browser, ("Password", "Correct-horse-9"));
        using var other = Client(app);
        var tokens = await SignInAsync(other, address, "Correct-horse-9");

        Assert.Equal(await AccountOfAsync(app, address), added);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Null(await HolderOfAsync(app, key));
        Assert.Equal(HttpStatusCode.OK, afterwards.StatusCode);
        Assert.DoesNotContain("Logins0.Remove", await afterwards.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Login", At(endedElsewhere).AbsolutePath);
        Assert.Contains("<h1>App Password</h1>", password, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var who = await SendAsync(other, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal(await AccountOfAsync(app, address), who.Body.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task A_passkey_offered_on_registering_by_code_through_the_apps_pages_is_added_and_goes_on_its_removal_ends_other_sign_ins_and_another_sign_in_outdates_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passkeys()), identity: o =>
        {
            o.Pages.Register<Marked<RegisterState>>();
            o.Pages.Code<Marked<CodeState>>();
            o.Pages.Passkeys<AppPasskeys>();
        });
        using var http = Client(app);
        var (ada, bea) = (Address(), Address());
        var authenticator = new SoftwareAuthenticator("localhost");

        var register = await http.GetStringAsync("Identity/Account/Register?returnUrl=%2Fafter", Ct);
        using var sent = await SubmitAsync(http, RenderedForm(register, "id", nameof(RegisterState.PasskeyByEmail)), Browser, ("Address", ada));
        using var verified = await SubmitAsync(http, RenderedForm(await PageAsync(http, sent), "id", nameof(CodeState.Verify)), Browser, ("Code", Outbox.Last(ada)));
        var offered = At(verified);
        var offer = await PageAsync(http, verified);
        var add = RenderedForm(offer, "id", "add");
        using var added = await CeremonyAsync(http, add, "create", null, options => authenticator.Create(options, Browser));
        var made = (await PasskeysOfAsync(app, await AccountOfAsync(app, ada))).Count;
        using var elsewhere = Client(app);
        using (await SendCodeAsync(elsewhere, ada))
        using (await VerifyAsync(elsewhere, ada))
        {
        }
        using var removed = await SubmitAsync(http, RenderedForm(await http.GetStringAsync("Identity/Account/Passkeys", Ct), "id", "remove0"), Browser);
        var remaining = await http.GetStringAsync("Identity/Account/Passkeys", Ct);
        using var endedElsewhere = await elsewhere.GetAsync("Identity/Account/Passkeys", Ct);
        // Another account signs in on this browser, and has a passkey of its own: the offer, opened again, is no longer this
        // person's to take up, nor a way to the account signed in now.
        using (await SendCodeAsync(http, bea))
        using (await VerifyAsync(http, bea))
        {
        }
        using var beasAdded = await CeremonyAsync(http, RenderedForm(await http.GetStringAsync("Identity/Account/Passkeys", Ct), "id", "add"), "create", null,
            options => new SoftwareAuthenticator("localhost").Create(options, Browser));
        var beas = await http.GetStringAsync("Identity/Account/Passkeys", Ct);
        var outdated = await http.GetStringAsync(offered.PathAndQuery.TrimStart('/'), Ct);

        Assert.Equal("/Identity/Account/Passkeys", offered.AbsolutePath);
        Assert.Contains("<h1>App passkeys</h1>", offer, StringComparison.Ordinal);
        Assert.Contains("""<a id="not-now" href="/after">""", offer, StringComparison.Ordinal);
        Assert.Equal("true", add.Hidden.Single(h => h.Key == "Add").Value);
        Assert.Equal(HttpUtility.ParseQueryString(offered.Query)[LoginProofs.Parameter], add.Hidden.Single(h => h.Key == LoginProofs.Parameter).Value);
        Assert.Equal("/after", added.Headers.Location?.ToString());
        Assert.Equal(1, made);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Empty(await PasskeysOfAsync(app, await AccountOfAsync(app, ada)));
        Assert.Equal("/Identity/Account/Login", At(endedElsewhere).AbsolutePath);
        Assert.Contains("<h1>App passkeys</h1>", remaining, StringComparison.Ordinal);
        Assert.DoesNotContain("remove0", remaining, StringComparison.Ordinal);
        Assert.Single(await PasskeysOfAsync(app, await AccountOfAsync(app, bea)));
        Assert.Contains("id=\"remove0\"", beas, StringComparison.Ordinal);
        Assert.Contains(Levee.Identity.Pages.Account.PasskeysModel.OutdatedText, outdated, StringComparison.Ordinal);
        Assert.Contains("""<a id="again" href="/Identity/Account/Login?returnUrl=%2Fafter">""", outdated, StringComparison.Ordinal);
        Assert.DoesNotContain("not-now", outdated, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", outdated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_apps_pages_carry_the_antiforgery_field_the_host_names_and_a_consent_answer_never_passes_it_on()
    {
        const string Field = "app-af";
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, services: s => s.Configure<AntiforgeryOptions>(o => o.FormFieldName = Field), identity: o =>
        {
            o.Pages.Login<AppLogin>();
            o.Pages.Consent<AppConsent>();
            o.Pages.Consents<Marked<ConsentsState>>();
        });
        using var http = Connector(app);
        using var stranger = Connector(app);
        var ada = await UserAsync(app, "ada@example.test", "Correct-horse-1");
        await MemberAsync(db, "acme", ada, "owner");
        var flow = Start();

        using var asked = await http.GetAsync(flow.Authorize, Ct);
        var password = RenderedForm(await PageAsync(http, asked), "id", "password");
        using var signedIn = await SubmitAsync(http, password, Origin, ("Name", "ada@example.test"), ("Password", "Correct-horse-1"));
        using var consenting = await http.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);
        var answer = RenderedForm(await PageAsync(http, consenting), "id", "answer");
        // The answer, posted where no one is signed in: sent to sign in, and back to the request as its client sent it.
        using var challenged = await SubmitAsync(stranger, answer, Origin, (ConsentState.PartitionField, "acme"), (ConsentState.DecisionField, ConsentState.Allow));
        var back = HttpUtility.ParseQueryString(At(challenged).Query)["ReturnUrl"]!;
        using var answered = await SubmitAsync(http, answer, Origin, (ConsentState.PartitionField, "acme"), (ConsentState.DecisionField, ConsentState.Allow));
        var tokens = await ExchangeAsync(http, flow, Returned(answered)["code"]!);
        var revoke = RenderedForm(await http.GetStringAsync("Identity/Account/Consents", Ct), "id", "Consents0.Revoke");
        using var revoked = await SubmitAsync(http, revoke, Origin);
        var consents = await http.GetStringAsync("Identity/Account/Consents", Ct);

        Assert.Contains(password.Hidden, h => h.Key == Field);
        Assert.Contains(answer.Hidden, h => h.Key == Field);
        Assert.DoesNotContain(password.Hidden.Concat(answer.Hidden), h => h.Key == "__RequestVerificationToken");
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal("/Identity/Account/Login", At(challenged).AbsolutePath);
        Assert.StartsWith("/connect/authorize?", back, StringComparison.Ordinal);
        var carried = HttpUtility.ParseQueryString(back[back.IndexOf('?', StringComparison.Ordinal)..]);
        Assert.Equal((ClientId, "s1"), (carried["client_id"], carried["state"]));
        Assert.Empty(carried.AllKeys.Intersect([Field, ThirdParty.ConsentField, ThirdParty.DecisionField, ThirdParty.PartitionField]));
        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        Assert.Contains(revoke.Hidden, h => h.Key == Field);
        Assert.Equal(HttpStatusCode.Redirect, revoked.StatusCode);
        Assert.Contains("<h1>App Consents</h1>", consents, StringComparison.Ordinal);
        Assert.DoesNotContain("Consents0.Revoke", consents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_outdated_form_on_the_apps_moved_registration_page_posting_to_the_code_page_is_that_page_again_and_sends_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passkeys()), pathBase: "/auth", identity: o =>
        {
            o.Paths.Pages.Register = "/join";
            o.Pages.Register<Marked<RegisterState>>();
        });
        using var http = new HttpClient(new Cookies(app.GetTestServer().CreateHandler())) { BaseAddress = new Uri(Browser + "/auth/") };
        var (other, unsent, sent) = (Address(), Address(), Address());
        var register = await http.GetStringAsync("join?returnUrl=%2Fauth%2Fafter", Ct);
        using (await SendCodeAsync(http, other, "/auth/"))
        using (await VerifyAsync(http, other))
        {
        }

        using var expired = await SubmitAsync(http, RenderedForm(register, "id", nameof(RegisterState.PasskeyByEmail)), Browser, ("Address", unsent));
        var again = At(expired);
        var page = await http.GetStringAsync(again, Ct);
        using var sending = await SubmitAsync(http, RenderedForm(page, "id", nameof(RegisterState.PasskeyByEmail)), Browser, ("Address", sent));

        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Equal("/auth/join", again.AbsolutePath);
        Assert.Equal(("/auth/after", "1"), (HttpUtility.ParseQueryString(again.Query)["returnUrl"], HttpUtility.ParseQueryString(again.Query)["expired"]));
        Assert.Contains("<h1>App Register</h1>", page, StringComparison.Ordinal);
        Assert.False(Outbox.Codes.ContainsKey(unsent));
        Assert.Equal("/auth/Identity/Account/Code", At(sending).AbsolutePath);
        Assert.Single(Outbox.Codes[sent]);
    }

    [Fact]
    public async Task A_passkeys_options_its_script_asks_with_an_outdated_token_say_to_reload_never_a_page_where_json_was_asked()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passkeys()), identity: o => o.Pages.Login<AppLogin>());
        using var http = Client(app);
        // Another tab signs someone in, from the app's sign-in page.
        async Task SignInAsync()
        {
            var address = Address();
            using var sent = await SubmitAsync(http, RenderedForm(await http.GetStringAsync("Identity/Account/Login", Ct), "id", "email"), Browser, ("Address", address));
            using var signedIn = await SubmitAsync(http, RenderedForm(await PageAsync(http, sent), "action", "/Identity/Account/Code?handler=Verify"), Browser,
                ("Code", Outbox.Last(address)));
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        }
        var login = RenderedForm(await http.GetStringAsync("Identity/Account/Login", Ct), "id", "passkey");
        await SignInAsync();
        using var signingIn = await ScriptOptionsAsync(http, login);
        // Razor Pages names a handler in any case.
        using var spelled = await ScriptOptionsAsync(http, login, a => a.Replace("PasskeyOptions", "passkeyoptions", StringComparison.Ordinal));
        var adding = RenderedForm(await http.GetStringAsync("Identity/Account/Passkeys", Ct), "data-passkey", "create");
        await SignInAsync();
        using var added = await ScriptOptionsAsync(http, adding);

        foreach (var options in new[] { signingIn, spelled, added })
        {
            Assert.Equal(HttpStatusCode.BadRequest, options.StatusCode);
            Assert.Equal("This page expired. Reload it and try again.", await options.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task A_registrations_passkey_options_its_script_asks_with_an_outdated_token_say_to_reload()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passwords().Passkeys());
        using var http = Client(app);
        var registering = RenderedForm(await http.GetStringAsync("Identity/Account/Register", Ct), "data-passkey", "create");
        await UserAsync(app, "eve@example.test", "Correct-horse-5");
        await SignInAsync(http, "eve@example.test", "Correct-horse-5");

        using var options = await ScriptOptionsAsync(http, registering);

        Assert.Equal(HttpStatusCode.BadRequest, options.StatusCode);
        Assert.Equal("This page expired. Reload it and try again.", await options.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A passkey's options asked as its script asks: the form's fields as the browser's FormData sends them, no header.</summary>
    private static async Task<HttpResponseMessage> ScriptOptionsAsync(HttpClient http, AppForm form, Func<string, string>? spelled = null)
    {
        using var body = new MultipartFormDataContent();
        foreach (var (name, value) in form.Hidden)
        {
            body.Add(new StringContent(value), name);
        }
        return await http.PostAsync((spelled ?? (a => a))(form.Attributes["data-options"]).TrimStart('/'), body, Ct);
    }

    [Fact]
    public async Task An_apps_own_razor_page_at_a_pages_path_is_its_own_whatever_component_is_named_there()
    {
        var db = await DatabaseAsync();
        // Started as the app's assembly, whose pages MVC finds before any library's, as it finds an app's.
        await using var app = await HostAsync(db, Codes, application: "Levee.Fixtures.AccountPages", identity: o =>
        {
            o.Paths.Pages.Lockout = "/locked";
            o.Pages.Lockout<Marked<LockoutState>>();
        });
        using var http = Client(app);

        var page = await http.GetStringAsync("locked", Ct);
        using var answered = await SubmitAsync(http, RenderedForm(page, "id", "own"), Browser);
        var said = await answered.Content.ReadAsStringAsync(Ct);
        // The app's own sign-in page, whose handler shares a name with Levee's passkey options: an outdated form of it is its
        // page again, as any form of the app's is, never a script's answer.
        using var outdated = await SubmitAsync(http, "/Identity/Account/Login?handler=PasskeyOptions", [KeyValuePair.Create("__RequestVerificationToken", "a-token-from-before")], Browser);

        Assert.Contains("<body data-app-razor-page>", page, StringComparison.Ordinal);
        Assert.Contains("An app-owned lockout page.", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Contains("An app-owned lockout handler.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("App Lockout", page + said, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.SeeOther, outdated.StatusCode);
        Assert.Equal(("/Identity/Account/Login", "1"), (At(outdated).AbsolutePath, HttpUtility.ParseQueryString(At(outdated).Query)["expired"]));
    }
}
