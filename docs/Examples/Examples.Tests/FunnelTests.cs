using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// The web's funnel against the client the Tool registers for it: its form starts a guest on the web's own server, and the
/// form sent again after its answer was lost is that guest writing its note once.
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

    [GeneratedRegex("""<form method="post" action="/try">(.*?)</form>""", RegexOptions.Singleline)]
    private static partial Regex TryForm();

    [GeneratedRegex("""<input type="hidden" name="([^"]+)" value="([^"]*)" />""")]
    private static partial Regex Hidden();

    [Fact]
    public async Task The_funnels_form_starts_a_guest_under_the_tools_registration_and_sent_again_writes_its_note_once()
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        // The Tool's step for its web, alone: its whole deploy, run again on the database every test shares, would take its
        // locks under other tests' writes.
        await using (var owner = NpgsqlDataSource.Create(pipeline.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(owner, "portal", secret, new Uri("https://web.test/signin-oidc"),
                new Uri("https://web.test/signout-callback-oidc"), guests: true, Ct);
        }
        using var browser = Web(secret).CreateClient(new WebApplicationFactoryClientOptions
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
    }

    private static async Task<HttpResponseMessage> TryAsync(HttpClient browser, IReadOnlyDictionary<string, string> fields, string antiforgery)
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, "/try") { Content = new FormUrlEncodedContent(fields) };
        post.Headers.Add("Cookie", antiforgery);
        return await browser.SendAsync(post, Ct);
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
                services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.BackchannelHttpHandler = host.CreateHandler());
                services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = host.CreateHandler()));
            });
        });
    }
}
