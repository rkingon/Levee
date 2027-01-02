using System.Net;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Levee.Web;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// The web's funnel against the client the Tool registers for it: its form starts a guest on the web's own server, the form sent
/// again after its answer was lost is that guest writing its note once, and the person who signs in on that browser reads it as
/// a member of the guest's partition.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed partial class FunnelTests(PipelineFixture pipeline) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("examples-web-keys");

    private WebApplicationFactory<Examples.Web.Components.App>? _web;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
        _keys.Delete(recursive: true);
    }

    [GeneratedRegex("""<form method="post" action="try">(.*?)</form>""", RegexOptions.Singleline)]
    private static partial Regex TryForm();

    [GeneratedRegex("""<input type="hidden" name="([^"]+)" value="([^"]*)" />""")]
    private static partial Regex Hidden();

    [GeneratedRegex(@"Your code is (\d+)")]
    private static partial Regex Code();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex PageToken();

    [Fact]
    public async Task The_funnels_form_starts_a_guest_under_the_tools_registration_sent_again_writes_its_note_once_and_its_person_reads_it_as_a_member()
    {
        using var browser = Web(pipeline.PortalSecret).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://web.test/"), AllowAutoRedirect = false, HandleCookies = false,
        });

        // The page a visitor no one signed in reads, its form and the antiforgery cookie it's tied to.
        using var page = await browser.GetAsync("/acme/write", Ct);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.True(page.IsSuccessStatusCode, html);
        var fields = Hidden().Matches(TryForm().Match(html).Groups[1].Value).ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value));
        var antiforgery = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        // Its answer lost: the browser keeps nothing of it, and sends the form again as it was.
        using var first = await TryAsync(browser, fields, antiforgery);
        using var again = await TryAsync(browser, fields, antiforgery);

        Assert.Contains(GuestKey.Field, fields.Keys);
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (first.StatusCode, again.StatusCode));
        Assert.Equal(first.Headers.Location, again.Headers.Location);
        var guest = first.Headers.Location!.OriginalString.Split('/')[1];
        Assert.Equal(1L, await NotesInAsync(guest));

        // The browser has the second answer: its guest's session, then a real sign-in by an emailed code, which moves the note.
        var jar = new Dictionary<string, string>(StringComparer.Ordinal);
        Keep(jar, antiforgery);
        Keep(jar, again);
        using var provider = pipeline.Host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:5443/"), AllowAutoRedirect = false, HandleCookies = false,
        });
        var providerJar = new Dictionary<string, string>(StringComparer.Ordinal);
        var address = $"funnel{Guid.NewGuid():N}@example.test";
        using var challenged = await GetAsync(browser, jar, $"/sign-in?returnUrl=/{guest}/notes");
        using var authorize = await GetAsync(provider, providerJar, challenged.Headers.Location!.PathAndQuery);
        using var login = await GetAsync(provider, providerJar, authorize.Headers.Location!.PathAndQuery);
        var returnUrl = System.Web.HttpUtility.ParseQueryString(authorize.Headers.Location!.Query)["ReturnUrl"]!;
        var token = PageToken().Match(await login.Content.ReadAsStringAsync(Ct)).Groups[1].Value;
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        using var sent = await PostAsync(provider, providerJar, "/Identity/Account/Code?handler=Send",
            [new("Via", "email"), new("Address", address), new("ReturnUrl", returnUrl), new("__RequestVerificationToken", token)]);
        var code = Code().Match(pipeline.Mail.Sent.Last(s => s.Body.Contains(address, StringComparison.Ordinal)).Body).Groups[1].Value;
        using var verified = await PostAsync(provider, providerJar, "/Identity/Account/Code?handler=Verify",
            [new("Code", code), new("__RequestVerificationToken", token)]);
        using var authorized = await GetAsync(provider, providerJar, verified.Headers.Location!.OriginalString);
        using var called = await GetAsync(browser, jar, authorized.Headers.Location!.PathAndQuery);
        using var notes = await GetAsync(browser, jar, $"/{guest}/notes");
        // The original form, its token an anonymous visitor's: refused for whoever the browser is now.
        using var replayed = await TryAsync(browser, fields, string.Join("; ", jar.Select(c => $"{c.Key}={c.Value}")));

        Assert.Equal($"/{guest}/notes", called.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, notes.StatusCode);
        Assert.Contains("My first note", await notes.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // The browser is the person the address proved, never the guest it was.
        var person = await AccountAsync(address);
        Assert.NotEqual(guest, person);
        Assert.Equal($"Person:{person}", CallerOf(notes));
        Assert.Equal(HttpStatusCode.BadRequest, replayed.StatusCode);
        Assert.Equal(1L, await NotesInAsync(guest));
    }

    [Fact]
    public async Task The_funnels_own_pages_take_a_phone_and_its_code_and_sign_the_guest_in_with_its_note_never_visiting_the_providers_pages()
    {
        using var browser = Web(pipeline.PortalSecret).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://web.test/"), AllowAutoRedirect = false, HandleCookies = false,
        });
        var jar = new Dictionary<string, string>(StringComparer.Ordinal);
        using var page = await GetAsync(browser, jar, "/acme/write");
        var fields = Hidden().Matches(TryForm().Match(await page.Content.ReadAsStringAsync(Ct)).Groups[1].Value)
            .ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value));
        using var tried = await PostAsync(browser, jar, "/try", [.. fields]);
        var guest = tried.Headers.Location!.OriginalString.Split('/')[1];
        var phone = "+1555" + Random.Shared.Next(1_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        pipeline.Texts.Answers(HttpStatusCode.Accepted);

        using var start = await GetAsync(browser, jar, "/start");
        using var sent = await PostAsync(browser, jar, "/start/phone", [new("phone", phone), new("__RequestVerificationToken", await TokenAsync(start))]);
        var code = Code().Match(JsonDocument.Parse(pipeline.Texts.Sent.Last(s => s.Body.Contains(phone[1..], StringComparison.Ordinal)).Body)
            .RootElement.GetProperty("body").GetString()!).Groups[1].Value;
        using var codePage = await GetAsync(browser, jar, sent.Headers.Location!.OriginalString);
        var (token, flow) = (await FieldAsync(codePage, "__RequestVerificationToken"), await FieldAsync(codePage, "flow"));
        using var wrong = await PostAsync(browser, jar, "/start/code", [new("code", code == "000000" ? "111111" : "000000"), new("flow", flow), new("__RequestVerificationToken", token)]);
        using var signedIn = await PostAsync(browser, jar, "/start/code", [new("code", code), new("flow", flow), new("__RequestVerificationToken", token)]);
        using var notes = await GetAsync(browser, jar, $"/{guest}/notes");

        Assert.Equal(HttpStatusCode.Redirect, tried.StatusCode);
        Assert.StartsWith("/start/code?flow=", sent.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("/welcome", signedIn.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, notes.StatusCode);
        Assert.Contains("My first note", await notes.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1L, await NotesInAsync(guest));
        // The sign-in's own request, and the browser after it, are the person the phone proved, never the guest it was.
        var person = await AccountAsync(phone);
        Assert.NotEqual(guest, person);
        Assert.Equal(($"Guest:{guest}", $"Person:{person}", $"Person:{person}"), (CallerOf(tried), CallerOf(signedIn), CallerOf(notes)));
    }

    [Fact]
    public async Task A_code_sent_before_the_browsers_session_changed_signs_no_one_in_and_a_first_party_sign_out_never_visits_the_provider()
    {
        using var browser = Web(pipeline.PortalSecret).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://web.test/"), AllowAutoRedirect = false, HandleCookies = false,
        });
        var jar = new Dictionary<string, string>(StringComparer.Ordinal);
        var phone = "+1555" + Random.Shared.Next(1_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        pipeline.Texts.Answers(HttpStatusCode.Accepted);
        string LastCode() => Code().Match(JsonDocument.Parse(pipeline.Texts.Sent.Last(s => s.Body.Contains(phone[1..], StringComparison.Ordinal)).Body)
            .RootElement.GetProperty("body").GetString()!).Groups[1].Value;

        // Sent by no one; then the funnel's first answer makes the browser a guest: that code's sign-in is no longer this browser's.
        using var start = await GetAsync(browser, jar, "/start");
        using var sent = await PostAsync(browser, jar, "/start/phone", [new("phone", phone), new("__RequestVerificationToken", await TokenAsync(start))]);
        using var page = await GetAsync(browser, jar, "/acme/write");
        var fields = Hidden().Matches(TryForm().Match(await page.Content.ReadAsStringAsync(Ct)).Groups[1].Value)
            .ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value));
        using var tried = await PostAsync(browser, jar, "/try", [.. fields]);
        using var codePage = await GetAsync(browser, jar, sent.Headers.Location!.OriginalString);
        using var stale = await PostAsync(browser, jar, "/start/code",
            [new("code", LastCode()), new("flow", await FieldAsync(codePage, "flow")), new("__RequestVerificationToken", await TokenAsync(codePage))]);
        // Sent again from where the browser is now, it signs in.
        pipeline.Texts.Answers(HttpStatusCode.Accepted);
        using var again = await GetAsync(browser, jar, "/start");
        using var resent = await PostAsync(browser, jar, "/start/phone", [new("phone", phone), new("__RequestVerificationToken", await TokenAsync(again))]);
        using var codeAgain = await GetAsync(browser, jar, resent.Headers.Location!.OriginalString);
        using var signedIn = await PostAsync(browser, jar, "/start/code",
            [new("code", LastCode()), new("flow", await FieldAsync(codeAgain, "flow")), new("__RequestVerificationToken", await TokenAsync(codeAgain))]);
        using var signOutPage = await GetAsync(browser, jar, "/sign-out");
        using var signedOut = await PostAsync(browser, jar, "/sign-out", [new("__RequestVerificationToken", await TokenAsync(signOutPage))]);

        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (sent.StatusCode, tried.StatusCode));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("/welcome", signedIn.Headers.Location?.OriginalString);
        // Straight back: the person has no session in the browser at the provider to end.
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.StartsWith("/", signedOut.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_person_deleting_their_account_from_the_web_is_signed_out_with_it()
    {
        using var browser = Web(pipeline.PortalSecret).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://web.test/"), AllowAutoRedirect = false, HandleCookies = false,
        });
        var jar = new Dictionary<string, string>(StringComparer.Ordinal);
        var phone = "+1555" + Random.Shared.Next(1_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        pipeline.Texts.Answers(HttpStatusCode.Accepted);
        using var start = await GetAsync(browser, jar, "/start");
        using var sent = await PostAsync(browser, jar, "/start/phone", [new("phone", phone), new("__RequestVerificationToken", await TokenAsync(start))]);
        var code = Code().Match(JsonDocument.Parse(pipeline.Texts.Sent.Last(s => s.Body.Contains(phone[1..], StringComparison.Ordinal)).Body)
            .RootElement.GetProperty("body").GetString()!).Groups[1].Value;
        using var codePage = await GetAsync(browser, jar, sent.Headers.Location!.OriginalString);
        using var signedIn = await PostAsync(browser, jar, "/start/code",
            [new("code", code), new("flow", await FieldAsync(codePage, "flow")), new("__RequestVerificationToken", await TokenAsync(codePage))]);
        var person = await AccountAsync(phone);
        // Their account, as accounts.open opens it after a first sign-in.
        var opened = await pipeline.Host.Services.GetRequiredService<Levee.Dispatcher>().SendAsync(new Examples.Contracts.OpenAccount(person), new Examples.Composition.Person(person), Ct);
        Assert.True(opened.IsSuccess, opened.Error?.Message);
        pipeline.Payments.Answers(HttpStatusCode.NoContent);

        using var page = await GetAsync(browser, jar, "/sign-out");
        using var deleted = await PostAsync(browser, jar, "/account/delete", [new("__RequestVerificationToken", await TokenAsync(page))]);
        using var after = await GetAsync(browser, jar, "/start");

        Assert.Equal($"Person:{person}", CallerOf(signedIn));
        Assert.Equal((HttpStatusCode.Redirect, "/start"), (deleted.StatusCode, deleted.Headers.Location?.OriginalString));
        Assert.Equal((HttpStatusCode.OK, ":"), (after.StatusCode, CallerOf(after)));
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var ended = new NpgsqlCommand("select count(*) from identity.levee_account_endings where subject = $1", owner) { Parameters = { new() { Value = person } } };
        Assert.Equal(1L, await ended.ExecuteScalarAsync(Ct));
    }

    private static Task<string> TokenAsync(HttpResponseMessage page) => FieldAsync(page, "__RequestVerificationToken");

    private static async Task<string> FieldAsync(HttpResponseMessage page, string name) =>
        WebUtility.HtmlDecode(Hidden().Matches(await page.Content.ReadAsStringAsync(Ct)).First(m => m.Groups[1].Value == name).Groups[2].Value);

    /// <summary>The cookies a response set, kept as a browser keeps them; or a cookie header's, as the browser holds them.</summary>
    private static void Keep(Dictionary<string, string> jar, HttpResponseMessage response)
    {
        foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            var pair = set.Split(';')[0];
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            if (pair[(at + 1)..] is { Length: > 0 } value && !set.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
            {
                jar[pair[..at]] = value;
            }
            else
            {
                jar.Remove(pair[..at]);
            }
        }
    }

    private static void Keep(Dictionary<string, string> jar, string header)
    {
        foreach (var pair in header.Split("; ", StringSplitOptions.RemoveEmptyEntries))
        {
            jar[pair[..pair.IndexOf('=', StringComparison.Ordinal)]] = pair[(pair.IndexOf('=', StringComparison.Ordinal) + 1)..];
        }
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Dictionary<string, string> jar, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendKeptAsync(client, jar, request);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Dictionary<string, string> jar, string path, KeyValuePair<string, string>[] form)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        return await SendKeptAsync(client, jar, request);
    }

    private static async Task<HttpResponseMessage> SendKeptAsync(HttpClient client, Dictionary<string, string> jar, HttpRequestMessage request)
    {
        if (jar.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", jar.Select(c => $"{c.Key}={c.Value}")));
        }
        var response = await client.SendAsync(request, Ct);
        Keep(jar, response);
        return response;
    }

    private static async Task<HttpResponseMessage> TryAsync(HttpClient browser, IReadOnlyDictionary<string, string> fields, string antiforgery)
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, "/try") { Content = new FormUrlEncodedContent(fields) };
        post.Headers.Add("Cookie", antiforgery);
        return await browser.SendAsync(post, Ct);
    }

    /// <summary>Who the web's request was as its answer began: its caller and subject.</summary>
    private static string? CallerOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues(CallerHeader.Name, out var values) ? values.Single() : null;

    /// <summary>The account the identity store holds for a confirmed address, as sign-in finds it: an email by its normalized form, a phone as typed.</summary>
    private async Task<string> AccountAsync(string address)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var find = new NpgsqlCommand(address.Contains('@', StringComparison.Ordinal)
            ? """select "Id" from identity."AspNetUsers" where "EmailConfirmed" and "NormalizedEmail" = upper($1)"""
            : """select "Id" from identity."AspNetUsers" where "PhoneNumberConfirmed" and "PhoneNumber" = $1""", owner) { Parameters = { new() { Value = address } } };
        return (string)(await find.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Each answer of the web's names who its request was as the answer began, for a test to read.</summary>
    private sealed class CallerHeader : IStartupFilter
    {
        public const string Name = "X-Test-Caller";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, call) =>
            {
                http.Response.OnStarting(() =>
                {
                    http.Response.Headers[Name] = $"{http.User.LeveeCaller()}:{http.User.FindFirst("sub")?.Value}";
                    return Task.CompletedTask;
                });
                return call(http);
            });
            next(app);
        };
    }

    /// <summary>The notes in the guest's partition, read as the owner past row-level security.</summary>
    private async Task<long> NotesInAsync(string partition)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await Levee.EntityFrameworkCore.LeveeOwner.AcrossScopesAsync(transaction, Ct);
        await using var count = new NpgsqlCommand("""select count(*) from notes where "Tenant" = $1""", owner, transaction) { Parameters = { new() { Value = partition } } };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>The docs' web, signing in at the fixture's Host and calling it as its platform, both through its test server.</summary>
    private WebApplicationFactory<Examples.Web.Components.App> Web(string secret)
    {
        var certificate = Path.Combine(_keys.FullName, "keys.pfx");
        using (var rsa = RSA.Create(2048))
        {
            var request = new CertificateRequest("CN=examples-web-keys", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(certificate, made.Export(X509ContentType.Pkcs12, "keys"));
        }
        var host = pipeline.Host.Server;
        return _web = new WebApplicationFactory<Examples.Web.Components.App>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.UseSetting("Identity:Authority", "https://localhost:5443/").UseSetting("Identity:ClientId", "portal").UseSetting("Identity:ClientSecret", secret);
            web.UseSetting("Levee:Platform", "https://localhost:5443/");
            web.UseSetting("Keys:Directory", _keys.FullName).UseSetting("Keys:Certificate", certificate).UseSetting("Keys:Password", "keys");
            web.ConfigureTestServices(services =>
            {
                services.Configure<LeveeWebOptions>(o => o.RunVite = false);
                services.AddSingleton<IStartupFilter, CallerHeader>();
                services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.BackchannelHttpHandler = host.CreateHandler());
                services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = host.CreateHandler()));
            });
        });
    }
}
