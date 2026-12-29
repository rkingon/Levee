using System.Collections;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Levee.IntegrationTests;

/// <summary>
/// The sign-in pages an app renders itself, each its own component in its own layout, Levee's handlers behind them: a
/// person signs in and consents through them as through Levee's, every form posted as the app rendered it.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The app's layout, with what a page of it renders inside.</summary>
    private static void AppLayout(RenderTreeBuilder builder, string title, string body, RenderFragment? forms = null)
    {
        builder.AddMarkupContent(0, $"""<!DOCTYPE html><html lang="en"><head><title>{title}</title></head><body data-app-layout><h1>{title}</h1>{body}""");
        builder.AddContent(1, forms);
        builder.AddMarkupContent(2, "</body></html>");
    }

    private static void Form(RenderTreeBuilder b, PostTarget? target, string id, string fields)
    {
        if (target is null)
        {
            return;
        }
        b.OpenComponent<PostForm>(0);
        b.AddComponentParameter(1, nameof(PostForm.To), target);
        b.AddAttribute(2, "id", id);
        b.AddComponentParameter(3, nameof(PostForm.ChildContent), (RenderFragment)(c => c.AddMarkupContent(0, fields + """<button type="submit">Go</button>""")));
        b.CloseComponent();
    }

    private static string Said(string? error) => error is null ? "" : $"""<p role="alert">{WebUtility.HtmlEncode(error)}</p>""";

    private sealed class AppLogin : LeveePage<LoginState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => AppLayout(builder, "App sign-in", Said(State.Error), b =>
        {
            Form(b, State.Password, "password", """<input name="Name" /><input name="Password" type="password" />""");
            Form(b, State.Email, "email", $"""<input name="Address" value="{WebUtility.HtmlEncode(State.EmailHint)}" />""");
            Form(b, State.Passkey, "passkey", "");
            if (State.Passkey is not null)
            {
                b.OpenComponent<PasskeyScript>(4);
                b.CloseComponent();
            }
        });
    }

    private sealed class AppRegister : LeveePage<RegisterState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => AppLayout(builder, "App new account", Said(State.Error), b =>
        {
            Form(b, State.Passkey, "passkey", """<input name="Name" />""");
            b.OpenComponent<PasskeyScript>(4);
            b.CloseComponent();
        });
    }

    private sealed class AppConsent : LeveePage<ConsentState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            AppLayout(builder, "App consent", Said(State.Refused) + $"<p>{WebUtility.HtmlEncode(State.ClientName)} on {WebUtility.HtmlEncode(State.ResourceName)}: "
                + string.Join(", ", State.Words.Select(w => w.Word)) + "</p>"
                + (State.Staff ? $"""<p data-selected>{string.Join(' ', State.Words.Where(w => w.Selected).Select(w => w.Word))}</p>""" : ""), b =>
                {
                    Form(b, State.Answer, "answer",
                        string.Concat(State.Partitions.Select(p => $"""<input type="radio" name="{ConsentState.PartitionField}" value="{WebUtility.HtmlEncode(p.Key)}" /> {WebUtility.HtmlEncode(p.Name)}"""))
                        + $"""<button name="{ConsentState.DecisionField}" value="{ConsentState.Deny}">No</button>""");
                    Form(b, State.Select, "select", "");
                });
    }

    /// <summary>A page of the app's that says which it is and renders every form its state holds, each marked by where it is.</summary>
    private sealed class Marked<TState> : LeveePage<TState> where TState : class
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            AppLayout(builder, "App " + typeof(TState).Name[..^"State".Length], "", b =>
            {
                foreach (var (name, target) in Targets(State, ""))
                {
                    Form(b, target, name, "");
                }
            });

        private static IEnumerable<(string Name, PostTarget Target)> Targets(object state, string at)
        {
            foreach (var property in state.GetType().GetProperties())
            {
                switch (property.GetValue(state))
                {
                    case PostTarget target:
                        yield return (at + property.Name, target);
                        break;
                    case IEnumerable items and not string:
                        var i = 0;
                        foreach (var item in items)
                        {
                            foreach (var inner in Targets(item, $"{at}{property.Name}{i++}."))
                            {
                                yield return inner;
                            }
                        }
                        break;
                }
            }
        }
    }

    private static void EveryPageMarked(LeveeIdentityOptions o)
    {
        o.Pages.Code<Marked<CodeState>>();
        o.Pages.Register<Marked<RegisterState>>();
        o.Pages.Passkeys<Marked<PasskeysState>>();
        o.Pages.Password<Marked<PasswordState>>();
        o.Pages.ExternalLogin<Marked<ExternalLoginState>>();
        o.Pages.Logins<Marked<LoginsState>>();
        o.Pages.Logout<Marked<LogoutState>>();
        o.Pages.Lockout<Marked<LockoutState>>();
        o.Pages.AccessDenied<Marked<AccessDeniedState>>();
        o.Pages.SignedOut<Marked<SignedOutState>>();
        o.Pages.Consent<Marked<ConsentState>>();
        o.Pages.Consents<Marked<ConsentsState>>();
        o.Pages.Device<Marked<DeviceState>>();
        o.Pages.ProviderError<Marked<ProviderErrorState>>();
    }

    /// <summary>A form as the page rendered it: where it posts, its other attributes, and what it carries.</summary>
    private sealed record AppForm(string Action, IReadOnlyDictionary<string, string> Attributes, IReadOnlyList<KeyValuePair<string, string>> Hidden);

    /// <summary>The form of <paramref name="html"/> whose <paramref name="attribute"/> is <paramref name="value"/>, its attributes read in any order.</summary>
    private static AppForm RenderedForm(string html, string attribute, string value)
    {
        foreach (Match form in FormElement().Matches(html))
        {
            var attributes = Attributes(form.Groups["attributes"].Value);
            if (attributes.GetValueOrDefault(attribute) == value)
            {
                var hidden = InputElement().Matches(form.Groups["body"].Value).Select(i => Attributes(i.Groups["attributes"].Value))
                    .Where(i => i.GetValueOrDefault("type") == "hidden").Select(i => KeyValuePair.Create(i["name"], i.GetValueOrDefault("value") ?? "")).ToList();
                return new(attributes["action"], attributes, hidden);
            }
        }
        throw new Xunit.Sdk.XunitException($"No form with {attribute}=\"{value}\" in:\n{html}");
    }

    private static Dictionary<string, string> Attributes(string text) =>
        AttributePair().Matches(text).ToDictionary(a => a.Groups["name"].Value, a => WebUtility.HtmlDecode(a.Groups["value"].Value), StringComparer.Ordinal);

    [GeneratedRegex("<form\\b(?<attributes>[^>]*)>(?<body>.*?)</form>", RegexOptions.Singleline)]
    private static partial Regex FormElement();

    [GeneratedRegex("<input\\b(?<attributes>[^>]*)>")]
    private static partial Regex InputElement();

    [GeneratedRegex("(?<name>[\\w:-]+)=\"(?<value>[^\"]*)\"")]
    private static partial Regex AttributePair();

    /// <summary><paramref name="form"/> submitted as a browser submits it, with the fields the person filled in, from <paramref name="origin"/>.</summary>
    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient http, AppForm form, string origin, params (string Name, string Value)[] filled) =>
        await SubmitAsync(http, form.Action, [.. form.Hidden, .. filled.Select(f => KeyValuePair.Create(f.Name, f.Value))], origin);

    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient http, string action, IEnumerable<KeyValuePair<string, string>> fields, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Origin", origin);
        return await http.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_member_signs_in_and_consents_through_the_apps_own_pages_under_a_mount_and_the_client_redeems_its_code()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, issuer: Site + "/auth/", front: BehindTheProxy,
            clients: t => t.Subscopes("live").PartitionNames(partition => new NamePartition(partition)), identity: o =>
        {
            o.Paths.Authorize = "/oauth/authorize";
            o.Paths.Pages.Login = "/sign-in";
            o.Paths.Pages.Consent = "/allow";
            o.Pages.Login<AppLogin>();
            o.Pages.Consent<AppConsent>();
        });
        using var http = new HttpClient(new Cookies(new Proxy(app))) { BaseAddress = new Uri(Site + "/") };
        var ada = await UserAsync(app, "ada@example.test", "Correct-horse-1");
        await MemberAsync(db, "acme", ada, "owner");
        var resource = Site + "/auth/mcp";
        var flow = Start(resource: resource);

        using var asked = await http.GetAsync("/auth/oauth/authorize" + flow.Authorize[flow.Authorize.IndexOf('?', StringComparison.Ordinal)..], Ct);
        var login = new Uri(new Uri(Site), asked.Headers.Location!).PathAndQuery;
        Assert.StartsWith("/auth/sign-in?", login, StringComparison.Ordinal);
        using var loginPage = await http.GetAsync(login, Ct);
        var loginHtml = await loginPage.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<body data-app-layout><h1>App sign-in</h1>", loginHtml, StringComparison.Ordinal);
        Assert.Equal("no-referrer", loginPage.Headers.GetValues("Referrer-Policy").Single());
        var password = RenderedForm(loginHtml, "id", "password");
        Assert.Equal("/auth/sign-in?handler=Password", password.Action);
        var back = password.Hidden.Single(h => h.Key == "ReturnUrl").Value;
        Assert.StartsWith("/auth/oauth/authorize?", back, StringComparison.Ordinal);

        // Levee's handler holds the form to its token, as it holds its own page's: a post without one signs no one in, and is
        // the app's page again, marked expired.
        using var forged = await SubmitAsync(http, password.Action, [.. password.Hidden.Where(h => h.Key != "__RequestVerificationToken"),
            KeyValuePair.Create("Name", "ada@example.test"), KeyValuePair.Create("Password", "Correct-horse-1")], Site);
        Assert.Equal(HttpStatusCode.SeeOther, forged.StatusCode);
        var again = new Uri(new Uri("https://localhost"), forged.Headers.Location!);
        Assert.Equal(("/auth/sign-in", "1"), (again.AbsolutePath, HttpUtility.ParseQueryString(again.Query)["expired"]));
        using var signedIn = await SubmitAsync(http, password, Site, ("Name", "ada@example.test"), ("Password", "Correct-horse-1"));
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.StartsWith(back, signedIn.Headers.Location!.ToString(), StringComparison.Ordinal);

        using var consenting = await http.GetAsync(signedIn.Headers.Location, Ct);
        var consent = new Uri(new Uri(Site), consenting.Headers.Location!).PathAndQuery;
        Assert.StartsWith("/auth/allow?id=", consent, StringComparison.Ordinal);
        using var consentPage = await http.GetAsync(consent, Ct);
        var consentHtml = await consentPage.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<h1>App consent</h1><p>Example connector on Example tenant: integration</p>", consentHtml, StringComparison.Ordinal);
        Assert.Equal("DENY", consentPage.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("frame-ancestors 'none'", consentPage.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", consentPage.Headers.GetValues("Referrer-Policy").Single());
        var answer = RenderedForm(consentHtml, "id", "answer");
        Assert.Equal("/auth/oauth/authorize", answer.Action);
        Assert.Contains($"name=\"{ConsentState.PartitionField}\" value=\"acme\" /> Acme Corporation", consentHtml, StringComparison.Ordinal);
        Assert.Contains($"name=\"{ConsentState.PartitionField}\" value=\"acme:live\" /> Acme Corporation (live)", consentHtml, StringComparison.Ordinal);

        // The exact key the app's page posts is the one the delegate acts at.
        using var answered = await SubmitAsync(http, answer, Site, (ConsentState.PartitionField, "acme:live"), (ConsentState.DecisionField, ConsentState.Allow));
        var returned = Returned(answered);
        Assert.Equal("s1", returned["state"]);
        using var exchanged = await http.PostAsync("/auth/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = returned["code"]!, ["redirect_uri"] = Callback, ["client_id"] = ClientId,
            ["code_verifier"] = flow.Verifier, ["resource"] = resource,
        }), Ct);
        var tokens = JsonDocument.Parse(await exchanged.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        var live = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme:live" }), tokens.GetProperty("access_token").GetString(), path: "auth/mcp");
        Assert.False(live.Body.GetProperty("result").TryGetProperty("isError", out var failed) && failed.GetBoolean(), live.Body.ToString());
    }

    [Fact]
    public async Task The_apps_own_sign_in_page_sends_a_code_that_levees_own_code_page_signs_in_with()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes, identity: o => o.Pages.Login<AppLogin>());
        using var http = Client(app);
        var address = Address();
        var authorization = Authorization.New();

        using var first = await http.GetAsync(authorization.Url, Ct);
        var loginHtml = await http.GetStringAsync(At(first).PathAndQuery.TrimStart('/'), Ct);
        var email = RenderedForm(loginHtml, "id", "email");
        Assert.Equal("/Identity/Account/Code?handler=Send", email.Action);
        using var sent = await SubmitAsync(http, email, "https://localhost", ("Address", address));
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var codeHtml = await http.GetStringAsync(sent.Headers.Location!.ToString().TrimStart('/'), Ct);
        var verify = RenderedForm(codeHtml, "action", "/Identity/Account/Code?handler=Verify");
        using var verified = await SubmitAsync(http, verify, "https://localhost", ("Code", Outbox.Last(address)));
        using var coded = await http.GetAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct);
        var tokens = await RedeemAsync(http, authorization, coded);

        var who = await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal("Person", who.Body.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_passkey_is_made_and_signs_in_through_the_apps_own_pages_forms()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passkeys(), identity: o =>
        {
            o.Pages.Login<AppLogin>();
            o.Pages.Register<AppRegister>();
        });
        using var http = Client(app);
        using var other = Client(app);
        var authenticator = new SoftwareAuthenticator("localhost");

        var register = await http.GetStringAsync("Identity/Account/Register", Ct);
        Assert.Contains("<script>", register, StringComparison.Ordinal);
        using var created = await CeremonyAsync(http, RenderedForm(register, "id", "passkey"), "create", ("Name", "ada"),
            options => authenticator.Create(options, "https://localhost"));
        using var signedIn = await CeremonyAsync(other, RenderedForm(await other.GetStringAsync("Identity/Account/Login", Ct), "id", "passkey"), "get", null,
            options => authenticator.Get(options, "https://localhost"));
        var tokens = await AuthorizedAsync(other);

        Assert.Equal("/", created.Headers.Location?.ToString());
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        var who = await SendAsync(other, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal("ada", (await FindAsync(app, who.Body.GetProperty("subject").GetString()!))!.UserName);
    }

    /// <summary>A passkey's form as <see cref="PasskeyScript"/> runs it: the form's own fields posted for its options, the credential written into its field, the form posted.</summary>
    private static async Task<HttpResponseMessage> CeremonyAsync(HttpClient http, AppForm form, string mode, (string, string)? typed, Func<JsonElement, string> authenticate)
    {
        Assert.Equal(mode, form.Attributes["data-passkey"]);
        Assert.Contains(form.Hidden, h => h.Key == "Credential");
        List<KeyValuePair<string, string>> fields = [.. form.Hidden, .. typed is { } t ? [KeyValuePair.Create(t.Item1, t.Item2)] : Array.Empty<KeyValuePair<string, string>>()];
        using var options = await SubmitAsync(http, form.Attributes["data-options"], fields, "https://localhost");
        Assert.True(options.IsSuccessStatusCode, await options.Content.ReadAsStringAsync(Ct));
        var credential = authenticate(JsonDocument.Parse(await options.Content.ReadAsStringAsync(Ct)).RootElement);
        return await SubmitAsync(http, form.Action, fields.Select(f => f.Key == "Credential" ? KeyValuePair.Create(f.Key, credential) : f), "https://localhost");
    }

    [Fact]
    public async Task Every_page_the_app_names_is_its_own_wherever_levee_renders_it()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Codes(m.Passwords().Passkeys().ExternalLogins()), services: TestProviderAdded,
            identity: EveryPageMarked);
        using var http = Client(app);
        await CodeSignInAsync(http, Address());

        foreach (var (path, page) in new[]
        {
            ("Code", "Code"), ("Register", "Register"), ("Passkeys", "Passkeys"), ("Password", "Password"), ("Logins", "Logins"), ("Logout", "Logout"),
            ("Lockout", "Lockout"), ("AccessDenied", "AccessDenied"), ("SignedOut", "SignedOut"), ("Consents", "Consents"), ("Device", "Device"),
            ($"Consent?id={Guid.NewGuid()}", "Consent"),
        })
        {
            using var shown = await http.GetAsync("Identity/Account/" + path, Ct);
            Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
            Assert.Contains($"<h1>App {page}</h1>", await shown.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.Equal("no-store", shown.Headers.CacheControl!.ToString());
        }
        var register = await http.GetStringAsync("Identity/Account/Register", Ct);
        Assert.Equal("/Identity/Account/Code?handler=Send", RenderedForm(register, "id", "PasskeyByEmail").Action);
        Assert.Equal("/Identity/Account/Register?handler=Password", RenderedForm(register, "id", "Password").Action);
        using var signedOut = await SubmitAsync(http, RenderedForm(await http.GetStringAsync("Identity/Account/Logout", Ct), "id", "SignOut"), "https://localhost");
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);

        // A login no account holds, asked where it goes on the app's page, and made an account of its own from its form.
        using var external = ExternalClient(app, Guid.NewGuid().ToString("N"), "Ada");
        using var placing = await ExternalAsync(external);
        var placingHtml = await placing.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<h1>App ExternalLogin</h1>", placingHtml, StringComparison.Ordinal);
        _ = RenderedForm(placingHtml, "id", "Link");
        using var made = await SubmitAsync(external, RenderedForm(placingHtml, "id", "New"), "https://localhost");
        Assert.Equal("/", made.Headers.Location?.ToString());

        // An error with no client to return to, on the app's page where the browser takes one, with OpenIddict's status.
        var unknownClient = Authorize.Replace("client_id=web", "client_id=nobody", StringComparison.Ordinal);
        using var error = await BrowseAsync(http, unknownClient);
        using var declined = await BrowseAsync(http, unknownClient, accept: "text/html;q=0, text/plain");
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Contains("<h1>App ProviderError</h1>", await error.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("no-referrer", error.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("text/plain", declined.Content.Headers.ContentType!.MediaType);
    }
}
